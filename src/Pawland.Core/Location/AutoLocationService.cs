using Pawland.Core.Weather;

namespace Pawland.Core.Location;

/// <summary>自动定位服务契约（ADR-0007）：城市本身由 <see cref="ICurrentPlaceService"/> 持有。</summary>
public interface IAutoLocationService
{
    LocationProbeState State { get; }
    event EventHandler? StateChanged;

    /// <summary>确保当前城市可用；调用方取消只中止当前等待，不中断共享探测。</summary>
    Task<LocationPlace?> EnsureLocatedAsync(bool force = false, CancellationToken cancellationToken = default);

    /// <summary>使自动定位结果失效并阻止在途探测结果回写。</summary>
    void Reset();
}

/// <summary>
/// 自动定位服务（ADR-0007）：按当前城市或系统区域选择起始探测路径，
/// 双向纠偏并将结果写回 <see cref="ICurrentPlaceService"/>；支持单飞去重与代际防覆盖。
/// </summary>
public sealed class AutoLocationService : IAutoLocationService
{
    private readonly Lock _gate = new();
    private readonly ICurrentPlaceService _currentPlace;
    private readonly ISystemLocaleProvider _locale;
    private readonly IIpCityLookup _mainlandIpLookup;
    private readonly IMainlandRegionCatalog _catalog;
    private readonly IGlobalIpLocationLookup _primaryIpLookup;
    private readonly IGlobalIpLocationLookup _fallbackIpLookup;

    private LocationProbeState _state = LocationProbeState.Idle;
    private PendingProbe? _pending;
    private int _generation;

    public AutoLocationService(
        ICurrentPlaceService currentPlace,
        ISystemLocaleProvider locale,
        IIpCityLookup mainlandIpLookup,
        IMainlandRegionCatalog catalog,
        IGlobalIpLocationLookup primaryIpLookup,
        IGlobalIpLocationLookup fallbackIpLookup)
    {
        ArgumentNullException.ThrowIfNull(currentPlace);
        ArgumentNullException.ThrowIfNull(locale);
        ArgumentNullException.ThrowIfNull(mainlandIpLookup);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(primaryIpLookup);
        ArgumentNullException.ThrowIfNull(fallbackIpLookup);

        _currentPlace = currentPlace;
        _locale = locale;
        _mainlandIpLookup = mainlandIpLookup;
        _catalog = catalog;
        _primaryIpLookup = primaryIpLookup;
        _fallbackIpLookup = fallbackIpLookup;

        _state = CanReuseCurrentLocked() ? LocationProbeState.Resolved : LocationProbeState.Idle;
    }

    public LocationProbeState State
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    public event EventHandler? StateChanged;

    public async Task<LocationPlace?> EnsureLocatedAsync(
        bool force = false,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        Task<LocationPlace?> pending;

        lock (_gate)
        {
            if (!force && CanReuseCurrentLocked())
            {
                TransitionLocked(LocationProbeState.Resolved);
                pending = Task.FromResult(_currentPlace.Current);
            }
            else if (_pending is { } existing)
            {
                pending = existing.Probe;
            }
            else
            {
                // 先迁移状态再启动探测：探测让出执行后才可能回写，保证事件时序一致。
                TransitionLocked(LocationProbeState.Locating);
                pending = StartProbeLocked(_generation);
            }
        }

        return await AwaitAsync(pending, cancellationToken).ConfigureAwait(false);
    }

    public void Reset()
    {
        lock (_gate)
        {
            // 递增代际，使在途探测返回时无法回写城市。
            _generation++;
            _pending = null;
            TransitionLocked(LocationProbeState.Idle);
        }

        _currentPlace.InvalidateAutoLocation();
    }

    private async Task<LocationPlace?> ProbeAsync(int generation)
    {
        // 让出执行，防止同步完成时在 _pending 赋值前清除在途标记导致后续卡在已完成任务上。
        await Task.Yield();

        LocationPlace? resolved;
        try
        {
            resolved = await ProbeCoreAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            resolved = null;
        }

        lock (_gate)
        {
            if (_pending is { } pending && pending.Generation == generation)
            {
                _pending = null;
            }

            if (generation != _generation)
            {
                return _currentPlace.Current;
            }

            if (resolved is null)
            {
                TransitionLocked(LocationProbeState.Failed);
                return null;
            }
        }

        // 先写回城市再发布「已定位」，确保订阅方读取到最新位置。
        _currentPlace.ApplyAutoLocation(resolved);

        lock (_gate)
        {
            if (generation == _generation)
            {
                TransitionLocked(LocationProbeState.Resolved);
            }
        }

        return resolved;
    }

    private async Task<LocationPlace?> ProbeCoreAsync()
    {
        if (PrefersMainland())
        {
            LocationPlace? mainland = await LookupMainlandAsync().ConfigureAwait(false);
            return mainland ?? await LookupOtherRegionAsync().ConfigureAwait(false);
        }

        LocationPlace? other = await LookupOtherRegionAsync().ConfigureAwait(false);
        if (other is not null && other.IsMainlandChina)
        {
            // 其他地区接口确认出口在中国大陆时补查内置对照表以取得区县级精度，失败保留原结果。
            LocationPlace? refined = await LookupMainlandAsync().ConfigureAwait(false);
            if (refined is not null)
            {
                return refined;
            }
        }

        return other;
    }

    private bool PrefersMainland()
        => _currentPlace.Current is { } place
            ? place.IsMainlandChina
            : _locale.IsMainlandChinaRegion;

    private async Task<LocationPlace?> LookupMainlandAsync()
    {
        try
        {
            IpCityResult? ipCity = await _mainlandIpLookup
                .LookupAsync(CancellationToken.None)
                .ConfigureAwait(false);

            if (ipCity is null || string.IsNullOrWhiteSpace(ipCity.City))
            {
                return null;
            }

            MainlandRegion? region = _catalog.MatchCity(ipCity.City, ipCity.Region);
            return region?.ToPlace();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 单源异常按未命中处理，保证可继续走回退路径。
            return null;
        }
    }

    private async Task<LocationPlace?> LookupOtherRegionAsync()
    {
        LocationPlace? place = await TryLookupOtherRegionAsync(_primaryIpLookup).ConfigureAwait(false);
        return place ?? await TryLookupOtherRegionAsync(_fallbackIpLookup).ConfigureAwait(false);
    }

    private static async Task<LocationPlace?> TryLookupOtherRegionAsync(IGlobalIpLocationLookup lookup)
    {
        try
        {
            return await lookup.LookupAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    private static async Task<LocationPlace?> AwaitAsync(Task<LocationPlace?> pending, CancellationToken cancellationToken)
        => cancellationToken.CanBeCanceled
            ? await pending.WaitAsync(cancellationToken).ConfigureAwait(false)
            : await pending.ConfigureAwait(false);

    private Task<LocationPlace?> StartProbeLocked(int generation)
    {
        var probe = new PendingProbe(generation, ProbeAsync(generation));
        _pending = probe;
        return probe.Probe;
    }

    private bool CanReuseCurrentLocked()
        => _currentPlace.Current is not null
            && _currentPlace.Origin == PlaceOrigin.Auto
            && !_currentPlace.IsStale;

    private void TransitionLocked(LocationProbeState state)
    {
        if (_state == state)
        {
            return;
        }

        // 状态变更与通知在同一把锁内完成，避免事件到达顺序倒置。
        _state = state;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private sealed record PendingProbe(int Generation, Task<LocationPlace?> Probe);
}
