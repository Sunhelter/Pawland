using Pawland.Core.Capsules;
using Pawland.Core.Weather;

namespace Pawland.Core.Location;

/// <summary>
/// 自动定位服务（ADR-0007）：按当前城市所在地区选择探测方向，双向纠偏后把结果写回
/// <see cref="ICurrentPlaceService"/>，城市本身不在本类另存一份。
/// </summary>
/// <remarks>
/// <para>方向判定以当前城市为准：已确定中国大陆的城市时先查 <c>ipv4.itdog.cn</c> 并用内置对照表匹配区划代码，
/// 未命中或失败时回退其他地区 IP 接口；当前城市属于其他地区时先查 <c>ipwho.is</c>，若识别出出口位于中国大陆，
/// 再补查一次内置对照表以获得区县级精度。只有在还没有任何城市时（首次安装）才用系统区域格式决定起点。</para>
/// <para>同一时刻只允许一次探测在途：并发调用复用同一个任务，且探测本身不绑定任何调用方的
/// 取消令牌，单个调用方取消只中止它自己的等待。</para>
/// <para>结果的有效期由 <see cref="ICurrentPlaceService.IsStale"/> 判定，只有自动定位确定的城市会过期。</para>
/// <para><see cref="Reset"/> 会递增代际版本号，在途探测返回时据判断丢弃，避免旧结果覆盖新城市。</para>
/// </remarks>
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

    /// <summary>初始化自动定位服务。</summary>
    /// <param name="currentPlace">当前城市真源，既提供探测方向也接收探测结果。</param>
    /// <param name="locale">系统区域与语言读取器，只在尚无城市时决定首次探测方向。</param>
    /// <param name="mainlandIpLookup">中国大陆出口 IP 归属查询。</param>
    /// <param name="catalog">内置中国大陆区划目录。</param>
    /// <param name="primaryIpLookup">其他地区出口 IP 归属查询的主源。</param>
    /// <param name="fallbackIpLookup">主源失败时使用的热备源。</param>
    /// <exception cref="ArgumentNullException">任一参数为 <see langword="null"/>。</exception>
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

        // 配置里已有未过期的自动定位结果时直接进入已定位状态。
        _state = CanReuseCurrentLocked() ? LocationProbeState.Resolved : LocationProbeState.Idle;
    }

    /// <inheritdoc />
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

    /// <inheritdoc />
    public event EventHandler? StateChanged;

    /// <inheritdoc />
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
                // 复用结果时同样进入已定位状态。
                TransitionLocked(LocationProbeState.Resolved);
                pending = Task.FromResult(_currentPlace.Current);
            }
            else if (_pending is { } existing)
            {
                pending = existing.Probe;
            }
            else
            {
                // 先迁移状态再启动探测：探测任务让出执行后才可能回写，事件顺序因此不会倒置。
                TransitionLocked(LocationProbeState.Locating);
                pending = StartProbeLocked(_generation);
            }
        }

        return await AwaitAsync(pending, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public void Reset()
    {
        lock (_gate)
        {
            // 递增代际，使在途探测返回时无法回写城市。
            _generation++;
            _pending = null;
            TransitionLocked(LocationProbeState.Idle);
        }

        // 城市保留，只让自动定位结果失效。
        _currentPlace.InvalidateAutoLocation();
    }

    /// <summary>执行一次探测，并在代际未变化时回写当前城市。</summary>
    /// <param name="generation">发起探测时的代际版本号。</param>
    /// <returns>本次取得的位置；探测失败或结果因重置被丢弃时为 <see langword="null"/>。</returns>
    private async Task<LocationPlace?> ProbeAsync(int generation)
    {
        // 先让出执行：若探测在调用方赋值 _pending 之前同步完成，回写时就清不掉在途标记，
        // 之后每次调用都会复用一个已完成的任务而不再重新探测。
        await Task.Yield();

        LocationPlace? resolved;
        try
        {
            resolved = await ProbeCoreAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 网络、超时与解析异常一律按失败处理，保留既有城市。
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
                // 探测期间发生过重置，本轮结果已不属于当前状态，不回写。
                return _currentPlace.Current;
            }

            if (resolved is null)
            {
                TransitionLocked(LocationProbeState.Failed);
                return null;
            }
        }

        // 先写回城市再通知「已定位」，订阅方在事件里读到的就是新城市。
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

    /// <summary>按当前城市所在地区选择探测方向，并在识别出中国大陆出口时纠偏。</summary>
    /// <returns>取得的位置；两条路径都失败时为 <see langword="null"/>。</returns>
    private async Task<LocationPlace?> ProbeCoreAsync()
    {
        if (PrefersMainland())
        {
            LocationPlace? mainland = await LookupMainlandAsync().ConfigureAwait(false);
            if (mainland is not null)
            {
                return mainland;
            }

            return await LookupOtherRegionAsync().ConfigureAwait(false);
        }

        LocationPlace? other = await LookupOtherRegionAsync().ConfigureAwait(false);
        if (other is not null && other.IsMainlandChina)
        {
            // 其他地区接口已确认出口属于中国大陆，补查一次内置对照表以取得区县级精度；
            // 补查失败时保留该位置本身。
            LocationPlace? refined = await LookupMainlandAsync().ConfigureAwait(false);
            if (refined is not null)
            {
                return refined;
            }
        }

        return other;
    }

    /// <summary>判断本次探测是否应先查中国大陆出口归属地。</summary>
    /// <returns>当前城市属于中国大陆时为 <see langword="true"/>；尚无城市时由系统区域格式决定。</returns>
    private bool PrefersMainland()
    {
        if (_currentPlace.Current is { } place)
        {
            return place.IsMainlandChina;
        }

        // 首次安装还没有任何城市，只有这一处会参考系统区域格式。
        return _locale.IsMainlandChinaRegion;
    }

    /// <summary>查询中国大陆出口归属地并匹配内置对照表。</summary>
    /// <returns>带区划代码的位置；未匹配、查询失败或依赖抛异常时为 <see langword="null"/>。</returns>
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
            // 单源异常按未命中处理，调用方仍能进入下一级回退。
            return null;
        }
    }

    /// <summary>查询其他地区出口归属地，主源失败时使用热备源。</summary>
    /// <returns>取得的位置；两个来源都失败时为 <see langword="null"/>。</returns>
    private async Task<LocationPlace?> LookupOtherRegionAsync()
    {
        LocationPlace? place = await TryLookupOtherRegionAsync(_primaryIpLookup).ConfigureAwait(false);
        return place ?? await TryLookupOtherRegionAsync(_fallbackIpLookup).ConfigureAwait(false);
    }

    /// <summary>调用单个其他地区归属查询，异常按未命中处理。</summary>
    /// <param name="lookup">归属查询实现。</param>
    /// <returns>取得的位置；失败或抛异常时为 <see langword="null"/>。</returns>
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

    /// <summary>等待共享探测任务，仅按当前调用方的令牌取消等待。</summary>
    /// <param name="pending">共享的探测任务。</param>
    /// <param name="cancellationToken">当前调用方的取消令牌。</param>
    /// <returns>位置。</returns>
    private static async Task<LocationPlace?> AwaitAsync(Task<LocationPlace?> pending, CancellationToken cancellationToken)
        => cancellationToken.CanBeCanceled
            ? await pending.WaitAsync(cancellationToken).ConfigureAwait(false)
            : await pending.ConfigureAwait(false);

    /// <summary>创建并记录一次探测任务。</summary>
    /// <param name="generation">当前代际版本号。</param>
    /// <returns>探测任务。</returns>
    private Task<LocationPlace?> StartProbeLocked(int generation)
    {
        var probe = new PendingProbe(generation, ProbeAsync(generation));
        _pending = probe;
        return probe.Probe;
    }

    /// <summary>判断是否可以直接复用当前城市，而不必重新探测。</summary>
    /// <returns>当前城市由自动定位确定且仍在有效期内时为 <see langword="true"/>。</returns>
    /// <remarks>手动选择的城市不属于自动定位结果，切回自动定位时仍需按它所在地区探测一次。</remarks>
    private bool CanReuseCurrentLocked()
        => _currentPlace.Current is not null
            && _currentPlace.Origin == PlaceOrigin.Auto
            && !_currentPlace.IsStale;

    /// <summary>迁移状态并在锁内同步通知订阅方。</summary>
    /// <param name="state">新状态。</param>
    /// <remarks>
    /// 通知与迁移在同一把锁内完成，订阅方读到的状态与本次通知一致，也不会出现后一次通知
    /// 先于前一次到达的情形。订阅方只应更新界面或转发到 UI 线程，不得在回调里同步等待本服务的调用。
    /// </remarks>
    private void TransitionLocked(LocationProbeState state)
    {
        if (_state == state)
        {
            return;
        }

        _state = state;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>在途探测任务与其代际版本号。</summary>
    /// <param name="Generation">发起探测时的代际版本号。</param>
    /// <param name="Probe">探测任务。</param>
    private sealed record PendingProbe(int Generation, Task<LocationPlace?> Probe);
}
