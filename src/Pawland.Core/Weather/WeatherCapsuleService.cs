using Pawland.Core.Capsules;
using Pawland.Core.Location;
using Pawland.Core.Settings;

namespace Pawland.Core.Weather;

/// <summary>
/// 天气胶囊的统一调度服务（ADR-0007）：先按配置确定当前位置，再交给第二层转换为
/// 当前数据源可用的位置，最后调用数据源、控制刷新节奏，并在失败时回退到磁盘缓存。
/// </summary>
/// <remarks>
/// <para>刷新由「是否到期」判定驱动，定时器位于宿主层（ADR-0007 使用 <c>PeriodicTimer</c> 在后台运行），
/// 本类暴露 <see cref="IsRefreshDue"/> 与 <see cref="NextRefreshAt"/>，便于单元测试推进时间。</para>
/// <para>同一时刻仅允许一次刷新在途：定时刷新与手动刷新重叠时，后续调用复用同一任务，
/// 避免重复出站请求或旧快照覆盖新快照。</para>
/// <para>失败不会覆盖缓存：连续失败按指数退避拉长下次尝试间隔，最长 60 分钟；
/// 数据源处于冷却期时直接采用其恢复时刻。</para>
/// <para>位置来源有两种装配方式：消费独立自动定位服务时，手动模式取配置中的位置、自动模式取
/// <see cref="IAutoLocationService"/> 的结果；使用旧行政层级入口时，按出口 IP 归属城市匹配
/// 行政区划目录。两种方式共用同一套刷新、退避与缓存逻辑。</para>
/// </remarks>
public sealed class WeatherCapsuleService
{
    /// <summary>失败退避的上限。</summary>
    public static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(60);

    /// <summary>自动定位结果的有效期，超过后下次刷新会重新定位。</summary>
    public static readonly TimeSpan LocationLifetime = TimeSpan.FromHours(6);

    private readonly Lock _gate = new();
    private readonly WeatherSettings _settings;
    private readonly IWeatherProvider _provider;
    private readonly JsonFileCache<WeatherSnapshot> _cache;
    private readonly IRegionCatalogService? _regionCatalog;
    private readonly WeatherLocationResolver _locationResolver;
    private readonly IIpCityLookup? _ipCityLookup;
    private readonly JsonFileCache<AutoLocationCacheState>? _autoLocationCache;
    private readonly IAutoLocationService? _autoLocationService;
    private readonly Func<DateTimeOffset> _clock;

    private PendingRefresh? _pending;
    private WeatherSnapshot? _current;
    private WeatherSnapshot? _lastValid;
    private WeatherLocation? _location;
    private LocationPlace? _currentPlace;
    private AdministrativeRegion? _autoRegion;
    private DateTimeOffset? _autoRegionAt;
    private DateTimeOffset? _lastAttemptAt;
    private bool _lastAutoLocationFailed;
    private int _consecutiveFailures;
    private int _generation;

    /// <summary>构造天气胶囊调度服务，使用旧行政层级定位入口。</summary>
    /// <param name="settings">天气配置，读取时实时取值。</param>
    /// <param name="provider">已按配置创建的数据源实现。</param>
    /// <param name="cache">快照缓存，路径由组合根决定。</param>
    /// <param name="regionCatalog">第一层的行政区划目录。</param>
    /// <param name="locationResolver">第二层的位置转换与缓存。</param>
    /// <param name="ipCityLookup">出口 IP 归属地查询，自动定位使用；为 <see langword="null"/> 时不做自动定位。</param>
    /// <param name="autoLocationCache">自动定位缓存；不传时只使用内存中的定位结果。</param>
    /// <param name="clock">取当前时间的委托，便于测试。</param>
    public WeatherCapsuleService(
        WeatherSettings settings,
        IWeatherProvider provider,
        JsonFileCache<WeatherSnapshot> cache,
        IRegionCatalogService regionCatalog,
        WeatherLocationResolver locationResolver,
        IIpCityLookup? ipCityLookup = null,
        JsonFileCache<AutoLocationCacheState>? autoLocationCache = null,
        Func<DateTimeOffset>? clock = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(regionCatalog);
        ArgumentNullException.ThrowIfNull(locationResolver);

        _settings = settings;
        _provider = provider;
        _cache = cache;
        _regionCatalog = regionCatalog;
        _locationResolver = locationResolver;
        _ipCityLookup = ipCityLookup;
        _autoLocationCache = autoLocationCache;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    /// <summary>构造天气胶囊调度服务，消费独立自动定位服务。</summary>
    /// <param name="settings">天气配置，读取时实时取值。</param>
    /// <param name="provider">已按配置创建的数据源实现。</param>
    /// <param name="cache">快照缓存，路径由组合根决定。</param>
    /// <param name="autoLocation">独立自动定位服务，自动模式下提供当前位置。</param>
    /// <param name="locationResolver">第二层的位置转换与缓存。</param>
    /// <param name="clock">取当前时间的委托，便于测试。</param>
    public WeatherCapsuleService(
        WeatherSettings settings,
        IWeatherProvider provider,
        JsonFileCache<WeatherSnapshot> cache,
        IAutoLocationService autoLocation,
        WeatherLocationResolver locationResolver,
        Func<DateTimeOffset>? clock = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(autoLocation);
        ArgumentNullException.ThrowIfNull(locationResolver);

        _settings = settings;
        _provider = provider;
        _cache = cache;
        _autoLocationService = autoLocation;
        _locationResolver = locationResolver;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    /// <summary>当前快照；从未拉取过且没有缓存时为 <see langword="null"/>。</summary>
    public WeatherSnapshot? Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    /// <summary>最近一次使用的目标位置，已按当前数据源转换完成。</summary>
    public WeatherLocation? Location
    {
        get
        {
            lock (_gate)
            {
                return _location;
            }
        }
    }

    /// <summary>最近一次确定的位置；消费独立自动定位服务且从未成功定位时为 <see langword="null"/>。</summary>
    public LocationPlace? CurrentPlace
    {
        get
        {
            lock (_gate)
            {
                return _currentPlace;
            }
        }
    }

    /// <summary>数据源是否处于熔断状态。</summary>
    public bool IsPaused => _provider.IsPaused;

    /// <summary>最近一次自动定位匹配到的区划条目；从未定位且无缓存时为 <see langword="null"/>。</summary>
    public AdministrativeRegion? AutoLocation
    {
        get
        {
            lock (_gate)
            {
                return _autoRegion;
            }
        }
    }

    /// <summary>最近一次自动定位是否未能匹配到新的有效区划，包含改用了上次有效区划的情形。</summary>
    public bool LastAutoLocationFailed
    {
        get
        {
            lock (_gate)
            {
                return _lastAutoLocationFailed;
            }
        }
    }

    /// <summary>当前配置对应的刷新间隔。</summary>
    public TimeSpan RefreshInterval => ComputeInterval();

    /// <summary>连续失败次数，成功一次后归零。</summary>
    public int ConsecutiveFailures
    {
        get
        {
            lock (_gate)
            {
                return _consecutiveFailures;
            }
        }
    }

    /// <summary>下一次允许刷新的时刻；从未尝试过时为 <see langword="null"/>。</summary>
    public DateTimeOffset? NextRefreshAt
    {
        get
        {
            lock (_gate)
            {
                return ComputeNextCore();
            }
        }
    }

    /// <summary>
    /// 用磁盘缓存预填当前快照，供启动时先展示上次数据。缓存内容一律标记为过期，
    /// 直到首次拉取成功；缓存文件缺失或损坏时什么也不做。
    /// </summary>
    /// <remarks>
    /// 注入了自动定位缓存时同步预载上次匹配到的区划，只作回退候选：是否仍在有效期内
    /// 由定位时刻决定，过期后下次刷新会重新定位。
    /// </remarks>
    public void RestoreFromCache()
    {
        WeatherSnapshot? cached = _cache.Load();
        if (cached is not null)
        {
            cached.IsStale = true;

            lock (_gate)
            {
                _current = cached;
                _lastValid = cached;
            }
        }

        RestoreAutoLocation();
    }

    /// <summary>把自动定位缓存预载为回退候选，区划不可用时忽略。</summary>
    private void RestoreAutoLocation()
    {
        if (_autoLocationCache is null)
        {
            return;
        }

        AutoLocationCacheState? state = _autoLocationCache.Load();
        AdministrativeRegion? region = state?.ToRegion();
        if (state is null || region is null)
        {
            return;
        }

        lock (_gate)
        {
            _autoRegion = region;
            _autoRegionAt = state.ResolvedAt;
        }
    }

    /// <summary>清除刷新退避与节拍状态，使下一次刷新立即到期。</summary>
    /// <param name="clearAutoLocation">
    /// 为 <see langword="true"/> 时同时丢弃内存与磁盘中的自动定位结果，供切换地区、定位方式、
    /// 数据源或凭据后重新定位。
    /// </param>
    /// <remarks>消费独立自动定位服务时，清除动作经 <see cref="IAutoLocationService.Reset"/> 执行。</remarks>
    public void ResetSchedule(bool clearAutoLocation = false)
    {
        lock (_gate)
        {
            _lastAttemptAt = null;
            _consecutiveFailures = 0;

            if (!clearAutoLocation)
            {
                return;
            }

            _autoRegion = null;
            _autoRegionAt = null;
            _lastAutoLocationFailed = false;
            _currentPlace = null;

            // 代际加一：让仍在途的定位结果在返回时识别到重置，不再回写状态。
            _generation++;
        }

        _autoLocationCache?.Delete();

        if (clearAutoLocation)
        {
            _autoLocationService?.Reset();
        }
    }

    /// <summary>判断此刻是否应发起刷新。</summary>
    /// <param name="now">当前时刻。</param>
    /// <returns>从未尝试、已过刷新间隔或已过退避时刻时为 <see langword="true"/>。</returns>
    public bool IsRefreshDue(DateTimeOffset now)
    {
        lock (_gate)
        {
            return IsRefreshDueCore(now);
        }
    }

    /// <summary>拉取一次天气。</summary>
    /// <param name="force">为 <see langword="true"/> 时忽略刷新间隔，供手动刷新使用。</param>
    /// <param name="cancellationToken">取消令牌；调用方主动取消时向外抛出，不影响仍在等待同一在途请求的其他调用方。</param>
    /// <returns>成功时返回新快照；失败时返回带 <see cref="WeatherSnapshot.IsStale"/> 与错误原因的缓存快照，永不返回 <see langword="null"/>。</returns>
    public Task<WeatherSnapshot> RefreshAsync(bool force = false, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<WeatherSnapshot>(cancellationToken);
        }

        PendingRefresh pending;
        bool isStarter;

        lock (_gate)
        {
            if (!force && _current is not null && !IsRefreshDueCore(_clock()))
            {
                return Task.FromResult(_current);
            }

            // 已有刷新在途时直接复用，避免定时与手动刷新同时出站。
            if (_pending is not null)
            {
                pending = _pending;
                pending.WaiterCount++;
                isStarter = false;
            }
            else
            {
                pending = new PendingRefresh();
                _pending = pending;
                isStarter = true;
            }
        }

        if (isStarter)
        {
            // 结果经 pending 统一分发给所有等待方，此处不阻塞等待完成。
            _ = CompleteRefreshAsync(pending);
        }

        return AwaitPendingAsync(pending, cancellationToken);
    }

    /// <summary>按调用方自身的取消令牌等待在途刷新；仅当全部等待方均退出时才取消底层共享请求。</summary>
    /// <param name="pending">共享的在途刷新状态。</param>
    /// <param name="cancellationToken">当前调用方的取消令牌。</param>
    private async Task<WeatherSnapshot> AwaitPendingAsync(
        PendingRefresh pending,
        CancellationToken cancellationToken)
    {
        try
        {
            return cancellationToken.CanBeCanceled
                ? await pending.Completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false)
                : await pending.Completion.Task.ConfigureAwait(false);
        }
        finally
        {
            bool shouldCancel = false;
            lock (_gate)
            {
                pending.WaiterCount--;
                if (pending.WaiterCount == 0 && ReferenceEquals(_pending, pending))
                {
                    _pending = null;
                    shouldCancel = true;
                }
            }

            if (shouldCancel)
            {
                try
                {
                    await pending.Cancellation.CancelAsync().ConfigureAwait(false);
                }
                catch (ObjectDisposedException)
                {
                    // 底层请求已完成并释放取消源时忽略。
                }
            }
        }
    }

    /// <summary>执行一次刷新，并将结果或异常分发至在途任务的所有等待方。</summary>
    /// <param name="pending">在途刷新的共享状态。</param>
    private async Task CompleteRefreshAsync(PendingRefresh pending)
    {
        WeatherSnapshot? snapshot = null;
        Exception? failure = null;

        try
        {
            snapshot = await RefreshCoreAsync(pending.Cancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            lock (_gate)
            {
                if (ReferenceEquals(_pending, pending))
                {
                    _pending = null;
                }
            }

            pending.Completion.TrySetCanceled(pending.Cancellation.Token);
            pending.Cancellation.Dispose();
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            failure = ex;
        }

        // 先移除在途标记再设置完成状态，确保被唤醒的等待方观测到本轮已结束。
        lock (_gate)
        {
            if (ReferenceEquals(_pending, pending))
            {
                _pending = null;
            }
        }

        if (failure is not null)
        {
            pending.Completion.TrySetException(failure);
        }
        else
        {
            pending.Completion.TrySetResult(snapshot!);
        }

        pending.Cancellation.Dispose();
    }

    /// <summary>一次在途刷新的共享状态：解耦单个调用方的取消令牌与底层共享请求。</summary>
    private sealed class PendingRefresh
    {
        public TaskCompletionSource<WeatherSnapshot> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public CancellationTokenSource Cancellation { get; } = new();

        public int WaiterCount { get; set; } = 1;
    }

    /// <summary>刷新主体：确定位置、转换位置、拉取数据、更新状态并写入缓存。</summary>
    private async Task<WeatherSnapshot> RefreshCoreAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = _clock();

        if (_autoLocationService is IAutoLocationService autoLocation)
        {
            return await RefreshByPlaceAsync(autoLocation, now, cancellationToken).ConfigureAwait(false);
        }

        AdministrativeRegion? region = await ResolveRegionAsync(cancellationToken).ConfigureAwait(false);
        if (region is null)
        {
            return HandleFailure(now, "无法确定当前地区，请在设置中选择所在地区。");
        }

        WeatherLocation? location = await _locationResolver
            .ResolveAsync(region, _provider.Kind, cancellationToken)
            .ConfigureAwait(false);

        if (location is null)
        {
            return HandleFailure(now, "无法把当前地区转换为天气数据来源可用的位置，请检查网络与凭据，或在设置中更换数据来源。");
        }

        return await FetchAndStoreAsync(location, cityName: null, generation: null, now, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// 按统一位置模型刷新：手动模式取配置中的位置，自动模式向独立定位服务索取位置，
    /// 再经第二层转换为当前数据源可用的位置。
    /// </summary>
    /// <param name="autoLocation">独立自动定位服务。</param>
    /// <param name="now">本次尝试的时刻。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>成功时返回新快照；未取得位置或转换硬失败时返回带原因的快照，且不请求天气接口。</returns>
    private async Task<WeatherSnapshot> RefreshByPlaceAsync(
        IAutoLocationService autoLocation,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        int generation;
        lock (_gate)
        {
            generation = _generation;
        }

        LocationPlace? place = _settings.LocationMode == WeatherLocationMode.Manual
            ? _settings.ToPlace()
            : await autoLocation
                .EnsureLocatedAsync(force: false, cancellationToken)
                .ConfigureAwait(false);

        if (place is null)
        {
            return HandleFailure(now, "无法确定当前位置，请在设置中选择所在地区。");
        }

        WeatherLocationResolution resolution = await _locationResolver
            .ResolveAsync(place, _provider.Kind, cancellationToken)
            .ConfigureAwait(false);

        if (resolution.Location is not WeatherLocation location)
        {
            return HandleFailure(
                now,
                resolution.ErrorMessage ?? "无法把当前位置转换为天气数据来源可用的位置，请检查网络与凭据，或在设置中更换数据来源。");
        }

        lock (_gate)
        {
            // 定位或转换期间若发生重置，本轮位置已不属于当前配置，不回写状态。
            if (generation == _generation)
            {
                _currentPlace = place;
            }
        }

        return await FetchAndStoreAsync(location, place.ShortName, generation, now, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>调用数据源并把成功快照写入内存与磁盘缓存。</summary>
    /// <param name="location">已完成位置转换的目标位置。</param>
    /// <param name="cityName">成功快照固定展示的城市名；为 <see langword="null"/> 时仅在数据源未给出城市名时回填位置名。</param>
    /// <param name="generation">发起刷新时代际版本号；为 <see langword="null"/> 时不做重置拦截。</param>
    /// <param name="now">本次尝试的时刻。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>成功时返回新快照，失败时返回带原因的过期或错误快照。</returns>
    private async Task<WeatherSnapshot> FetchAndStoreAsync(
        WeatherLocation location,
        string? cityName,
        int? generation,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        WeatherFetchResult result;
        try
        {
            result = await _provider.FetchAsync(location, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            result = WeatherFetchResult.Failure(WeatherFailureKind.Timeout, "请求天气数据超时，请检查网络后重试。");
        }

        if (!result.Succeeded || result.Snapshot is null)
        {
            return HandleFailure(now, result.ErrorMessage ?? "天气数据获取失败，请稍后重试。");
        }

        WeatherSnapshot snapshot = result.Snapshot;
        snapshot.IsStale = false;
        snapshot.ErrorMessage = null;
        snapshot.FetchedAt = now;
        snapshot.CityName = cityName
            ?? (string.IsNullOrWhiteSpace(snapshot.CityName) ? location.Name : snapshot.CityName);

        lock (_gate)
        {
            // 请求期间若发生重置，本次结果属于重置前的配置，不回写状态与缓存。
            if (generation is int expected && expected != _generation)
            {
                return snapshot;
            }

            _current = snapshot;
            _lastValid = snapshot;
            _location = location;
            _lastAttemptAt = now;
            _consecutiveFailures = 0;
        }

        TrySaveCache(snapshot);
        return snapshot;
    }

    /// <summary>
    /// 确定第一层的区划条目：手动模式下直接使用配置的结构化区划；自动模式下复用有效期内的
    /// 匹配结果，过期或未命中时执行「IP 归属查询 → 本地目录匹配」，失败时回退上次有效区划。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>可用的区划条目；手动区划不完整且自动定位无结果时为 <see langword="null"/>。</returns>
    private async Task<AdministrativeRegion?> ResolveRegionAsync(CancellationToken cancellationToken)
    {
        if (_settings.LocationMode == WeatherLocationMode.Manual
            && _settings.ToRegion() is AdministrativeRegion manual)
        {
            return manual;
        }

        DateTimeOffset now = _clock();
        AdministrativeRegion? cached;
        DateTimeOffset? cachedAt;
        int generation;
        lock (_gate)
        {
            cached = _autoRegion;
            cachedAt = _autoRegionAt;
            generation = _generation;
        }

        if (cached is not null && cachedAt is DateTimeOffset resolvedAt)
        {
            TimeSpan age = now - resolvedAt;

            // 定位时刻晚于当前时间说明系统时钟回拨或缓存被改写，按过期处理，避免长期跳过重新定位。
            if (age >= TimeSpan.Zero && age < LocationLifetime)
            {
                return cached;
            }
        }

        if (_ipCityLookup is null || _regionCatalog is null)
        {
            lock (_gate)
            {
                _lastAutoLocationFailed = true;
            }

            return cached;
        }

        IpCityResult? ipCity = await _ipCityLookup.LookupAsync(cancellationToken).ConfigureAwait(false);

        AdministrativeRegion? matched = null;
        if (ipCity is not null && !string.IsNullOrWhiteSpace(ipCity.City))
        {
            // 目录拉取失败时使用既有本地缓存，匹配结果仍可能有效。
            await _regionCatalog.GetRegionsAsync(cancellationToken).ConfigureAwait(false);
            matched = _regionCatalog.MatchCity(ipCity.City, ipCity.Region);
        }

        bool resetDuringLocate;
        lock (_gate)
        {
            // 定位途中若发生重置（清除自动定位结果），本轮结果已不属于当前配置，不回写状态。
            resetDuringLocate = generation != _generation;

            if (!resetDuringLocate)
            {
                if (matched is not null)
                {
                    DateTimeOffset matchedAt = _clock();
                    _autoRegion = matched;
                    _autoRegionAt = matchedAt;

                    // 写盘在锁内完成：排序在重置（清除缓存文件）之前或之后，避免在途写盘把刚删除的缓存重新写回。
                    if (ipCity is not null)
                    {
                        TrySaveAutoLocation(matched, ipCity, matchedAt);
                    }
                }

                _lastAutoLocationFailed = matched is null;
            }
        }

        if (matched is not null)
        {
            return matched;
        }

        // 重置可能已清除既有缓存，此时不返回缓存中的区划。
        return resetDuringLocate ? null : cached;
    }

    /// <summary>把本次匹配结果写入自动定位缓存，写盘失败只影响下次启动能否立即复用。</summary>
    /// <param name="region">匹配到的区划条目。</param>
    /// <param name="ipCity">本次 IP 归属查询结果。</param>
    /// <param name="resolvedAt">本次定位完成的时刻。</param>
    private void TrySaveAutoLocation(AdministrativeRegion region, IpCityResult ipCity, DateTimeOffset resolvedAt)
    {
        if (_autoLocationCache is null)
        {
            return;
        }

        var state = new AutoLocationCacheState
        {
            Ip = ipCity.Ip,
            RegionCode = region.Code,
            Province = region.Province,
            City = region.City,
            District = region.District,
            ResolvedAt = resolvedAt,
        };

        try
        {
            _autoLocationCache.Save(state);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 缓存仅用于重启后快速回退，写盘失败时保持内存结果即可。
        }
    }

    /// <summary>记录一次失败并返回可展示的快照：存在有效数据时标注过期，否则返回仅含错误原因的空快照。</summary>
    /// <param name="now">本次尝试的时刻。</param>
    /// <param name="message">可展示的失败原因。</param>
    /// <returns>带失败原因的快照。</returns>
    private WeatherSnapshot HandleFailure(DateTimeOffset now, string message)
    {
        lock (_gate)
        {
            _lastAttemptAt = now;
            _consecutiveFailures++;

            // 仅回退有效数据，避免将上一轮失败占位视作可用缓存。
            WeatherSnapshot? valid = _lastValid ?? _cache.Load();
            if (valid is not null)
            {
                _lastValid = valid;

                WeatherSnapshot stale = valid.Clone();
                stale.IsStale = true;
                stale.ErrorMessage = message;
                _current = stale;
                return stale;
            }

            var empty = new WeatherSnapshot
            {
                Provider = _provider.Kind,
                CityName = _location?.Name ?? ResolveFallbackCityName(),
                FetchedAt = now,
                ErrorMessage = message,
            };

            _current = empty;
            return empty;
        }
    }

    /// <summary>在没有任何成功快照时给出可展示的城市名，优先取已确定的位置。</summary>
    /// <returns>简短展示名；未选定任何位置时为空串。</returns>
    private string ResolveFallbackCityName()
        => _currentPlace?.ShortName
            ?? _settings.ToPlace()?.ShortName
            ?? _settings.ToRegion()?.ShortName
            ?? string.Empty;

    /// <summary>写缓存，磁盘错误仅影响下次启动的缓存回退，不影响本次刷新结果。</summary>
    /// <param name="snapshot">最新获取成功的快照。</param>
    private void TrySaveCache(WeatherSnapshot snapshot)
    {
        try
        {
            _cache.Save(snapshot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 缓存写入失败时忽略，后续刷新仍会重试。
        }
    }

    /// <summary>不加锁的到期判定，供已持锁的调用方使用。</summary>
    private bool IsRefreshDueCore(DateTimeOffset now)
    {
        if (_lastAttemptAt is null)
        {
            return true;
        }

        DateTimeOffset? next = ComputeNextCore();
        return next is null || now >= next;
    }

    /// <summary>不加锁计算下次刷新时刻。</summary>
    private DateTimeOffset? ComputeNextCore()
    {
        if (_lastAttemptAt is not DateTimeOffset last)
        {
            return null;
        }

        DateTimeOffset next = BackoffCalculator.ComputeNextAttempt(last, ComputeInterval(), _consecutiveFailures, MaxBackoff);

        if (_provider.PausedUntil is DateTimeOffset pausedUntil && pausedUntil > next)
        {
            next = pausedUntil;
        }

        return next;
    }

    /// <summary>按配置计算刷新间隔，并将越界值裁剪到合法区间。</summary>
    private TimeSpan ComputeInterval() => TimeSpan.FromMinutes(Math.Clamp(
        _settings.RefreshIntervalMinutes,
        WeatherSettings.MinRefreshIntervalMinutes,
        WeatherSettings.MaxRefreshIntervalMinutes));
}
