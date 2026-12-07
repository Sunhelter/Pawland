using Pawland.Core.Capsules;
using Pawland.Core.Weather;

namespace Pawland.Core.Location;

/// <summary>
/// 独立于天气模块的自动定位服务（ADR-0007）：按系统区域格式选择起始探测方向，
/// 双向纠偏后给出统一位置模型，并对结果做 6 小时本地缓存。
/// </summary>
/// <remarks>
/// <para>区域格式为 <c>CN</c> 时优先查询中国大陆出口归属地并用内置对照表匹配区划代码，
/// 未命中或失败时回退其他地区 IP 接口；区域格式非 <c>CN</c> 时优先查询其他地区 IP 接口，
/// 若识别出出口位于中国大陆，再补查一次内置对照表以获得区县级精度。</para>
/// <para>同一时刻只允许一次探测在途：并发调用复用同一个任务，且探测本身不绑定任何调用方的
/// 取消令牌，单个调用方取消只中止它自己的等待。</para>
/// <para>结果缓存有效期为 <see cref="CacheLifetime"/>，定位时刻晚于当前时间（时钟回拨）按过期处理。</para>
/// <para><see cref="Reset"/> 会递增代际版本号，在途探测返回时据判断丢弃，避免旧结果覆盖新配置。</para>
/// </remarks>
public sealed class AutoLocationService : IAutoLocationService
{
    /// <summary>定位结果的有效期，超过后重新探测。</summary>
    public static readonly TimeSpan CacheLifetime = TimeSpan.FromHours(6);

    /// <summary>定位缓存的默认文件名，位于应用缓存目录。</summary>
    public const string DefaultCacheFileName = "autolocation.json";

    private readonly Lock _gate = new();
    private readonly ISystemLocaleProvider _locale;
    private readonly IIpCityLookup _mainlandIpLookup;
    private readonly IMainlandRegionCatalog _catalog;
    private readonly IGlobalIpLocationLookup _primaryIpLookup;
    private readonly IGlobalIpLocationLookup _fallbackIpLookup;
    private readonly JsonFileCache<LocationCacheState>? _cache;
    private readonly Func<DateTimeOffset> _clock;

    private LocationPlace? _current;
    private DateTimeOffset? _resolvedAt;
    private LocationProbeState _state = LocationProbeState.Idle;
    private PendingProbe? _pending;
    private bool _cacheLoaded;
    private int _generation;

    /// <summary>初始化自动定位服务。</summary>
    /// <param name="locale">系统区域与语言读取器。</param>
    /// <param name="mainlandIpLookup">中国大陆出口 IP 归属查询。</param>
    /// <param name="catalog">内置中国大陆区划目录。</param>
    /// <param name="primaryIpLookup">其他地区出口 IP 归属查询的主源。</param>
    /// <param name="fallbackIpLookup">主源失败时使用的热备源。</param>
    /// <param name="cache">定位缓存；不传时只使用内存中的结果。</param>
    /// <param name="clock">取当前时间的委托，便于测试缓存有效期。</param>
    /// <exception cref="ArgumentNullException">除 <paramref name="cache"/> 与 <paramref name="clock"/> 外的参数为 <see langword="null"/>。</exception>
    public AutoLocationService(
        ISystemLocaleProvider locale,
        IIpCityLookup mainlandIpLookup,
        IMainlandRegionCatalog catalog,
        IGlobalIpLocationLookup primaryIpLookup,
        IGlobalIpLocationLookup fallbackIpLookup,
        JsonFileCache<LocationCacheState>? cache = null,
        Func<DateTimeOffset>? clock = null)
    {
        ArgumentNullException.ThrowIfNull(locale);
        ArgumentNullException.ThrowIfNull(mainlandIpLookup);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(primaryIpLookup);
        ArgumentNullException.ThrowIfNull(fallbackIpLookup);

        _locale = locale;
        _mainlandIpLookup = mainlandIpLookup;
        _catalog = catalog;
        _primaryIpLookup = primaryIpLookup;
        _fallbackIpLookup = fallbackIpLookup;
        _cache = cache;
        _clock = clock ?? (() => DateTimeOffset.Now);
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
    public LocationPlace? Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    /// <inheritdoc />
    public DateTimeOffset? ResolvedAt
    {
        get
        {
            lock (_gate)
            {
                return _resolvedAt;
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
            LoadCacheLocked();

            if (!force && IsFreshLocked())
            {
                pending = Task.FromResult(_current);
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
            // 递增代际，使在途探测返回时无法回写状态与缓存。
            _generation++;
            _pending = null;
            _current = null;
            _resolvedAt = null;
            _cacheLoaded = true;
            _cache?.Delete();

            TransitionLocked(LocationProbeState.Idle);
        }
    }

    /// <summary>执行一次探测，并在代际未变化时回写状态与缓存。</summary>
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
            // 网络、超时与解析异常一律按失败处理，保留既有结果。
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
                return _current;
            }

            if (resolved is null)
            {
                TransitionLocked(LocationProbeState.Failed);
                return null;
            }

            DateTimeOffset resolvedAt = _clock();
            _current = resolved;
            _resolvedAt = resolvedAt;
            TrySaveCacheLocked(resolved, resolvedAt);
            TransitionLocked(LocationProbeState.Resolved);

            return resolved;
        }
    }

    /// <summary>按系统区域格式选择探测方向，并在识别出中国大陆出口时纠偏。</summary>
    /// <returns>取得的位置；两条路径都失败时为 <see langword="null"/>。</returns>
    private async Task<LocationPlace?> ProbeCoreAsync()
    {
        if (_locale.IsMainlandChinaRegion)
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

    /// <summary>首次访问时载入磁盘缓存；无效或过期条目直接丢弃。</summary>
    private void LoadCacheLocked()
    {
        if (_cacheLoaded)
        {
            return;
        }

        _cacheLoaded = true;

        LocationCacheState? state = _cache?.Load();
        if (state?.Place is not { } place || !place.IsValid || !IsWithinLifetime(state.ResolvedAt))
        {
            return;
        }

        _current = place;
        _resolvedAt = state.ResolvedAt;
        TransitionLocked(LocationProbeState.Resolved);
    }

    /// <summary>判断内存中的结果是否仍在有效期内。</summary>
    /// <returns>位置非空且定位时刻落在 <c>[0, 6 小时)</c> 内时为 <see langword="true"/>。</returns>
    private bool IsFreshLocked()
        => _current is not null
            && _resolvedAt is DateTimeOffset resolvedAt
            && IsWithinLifetime(resolvedAt);

    /// <summary>判断给定时刻是否仍在有效期内；时钟回拨或未来时间戳按过期处理。</summary>
    /// <param name="resolvedAt">定位完成的时刻。</param>
    /// <returns>时间差落在 <c>[0, 6 小时)</c> 内时为 <see langword="true"/>。</returns>
    private bool IsWithinLifetime(DateTimeOffset resolvedAt)
    {
        TimeSpan age = _clock() - resolvedAt;
        return age >= TimeSpan.Zero && age < CacheLifetime;
    }

    /// <summary>把定位结果写入磁盘；写盘在锁内完成，避免与重置的删除互相覆盖。</summary>
    /// <param name="place">定位结果。</param>
    /// <param name="resolvedAt">定位完成的时刻。</param>
    private void TrySaveCacheLocked(LocationPlace place, DateTimeOffset resolvedAt)
    {
        if (_cache is null)
        {
            return;
        }

        try
        {
            _cache.Save(new LocationCacheState { Place = place, ResolvedAt = resolvedAt });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 缓存仅用于重启后快速复用，写盘失败时保持内存结果即可。
        }
    }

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
