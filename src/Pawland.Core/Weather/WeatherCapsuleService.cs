using Pawland.Core.Capsules;
using Pawland.Core.Settings;

namespace Pawland.Core.Weather;

/// <summary>
/// 天气胶囊的统一调度服务（ADR-0007）：按配置解析位置、调用所选数据源、控制刷新节奏，
/// 并在失败时用磁盘缓存兜底。
/// </summary>
/// <remarks>
/// <para>刷新由「是否到期」判定驱动，定时器留在宿主层（ADR-0007 要求用 <c>PeriodicTimer</c> 在后台跑），
/// 这里只暴露 <see cref="IsRefreshDue"/> 与 <see cref="NextRefreshAt"/>，便于单元测试直接推进时间。</para>
/// <para>失败不会覆盖缓存：连续失败按指数退避拉长下次尝试间隔，最长 60 分钟；
/// 数据源自身熔断时直接采用它的恢复时刻，避免在冷却期内做无意义的往返。</para>
/// </remarks>
public sealed class WeatherCapsuleService
{
    /// <summary>失败退避的上限。</summary>
    public static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(60);

    private readonly Lock _gate = new();
    private readonly WeatherSettings _settings;
    private readonly IWeatherProvider _provider;
    private readonly JsonFileCache<WeatherSnapshot> _cache;
    private readonly IGeocodingService? _geocoding;
    private readonly Func<DateTimeOffset> _clock;

    private WeatherSnapshot? _current;
    private WeatherLocation? _location;
    private DateTimeOffset? _lastAttemptAt;
    private int _consecutiveFailures;

    /// <param name="settings">天气配置，读取时实时取值，设置界面改完立即生效。</param>
    /// <param name="provider">已按配置创建的数据源实现。</param>
    /// <param name="cache">快照缓存，路径由组合根决定。</param>
    /// <param name="geocoding">自动定位服务；不需要自动定位时可传 <see langword="null"/>。</param>
    /// <param name="clock">取当前时间的委托，便于测试。</param>
    public WeatherCapsuleService(
        WeatherSettings settings,
        IWeatherProvider provider,
        JsonFileCache<WeatherSnapshot> cache,
        IGeocodingService? geocoding = null,
        Func<DateTimeOffset>? clock = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(cache);

        _settings = settings;
        _provider = provider;
        _cache = cache;
        _geocoding = geocoding;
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

    /// <summary>最近一次成功解析出的位置。</summary>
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

    /// <summary>数据源是否处于熔断状态。</summary>
    public bool IsPaused => _provider.IsPaused;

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
    public void RestoreFromCache()
    {
        WeatherSnapshot? cached = _cache.Load();
        if (cached is null)
        {
            return;
        }

        cached.IsStale = true;

        lock (_gate)
        {
            _current = cached;
        }
    }

    /// <summary>判断此刻是否应该发起刷新。</summary>
    /// <param name="now">当前时刻。</param>
    /// <returns>从未尝试过、已过刷新间隔或已过退避时刻时为 <see langword="true"/>。</returns>
    public bool IsRefreshDue(DateTimeOffset now)
    {
        lock (_gate)
        {
            return IsRefreshDueCore(now);
        }
    }

    /// <summary>拉取一次天气。</summary>
    /// <param name="force">为 <see langword="true"/> 时忽略刷新间隔，供手动刷新使用。</param>
    /// <param name="cancellationToken">取消令牌；调用方主动取消时会向外抛出。</param>
    /// <returns>成功时是新快照；失败时是带 <see cref="WeatherSnapshot.IsStale"/> 与错误原因的旧快照，永不返回 <see langword="null"/>。</returns>
    public async Task<WeatherSnapshot> RefreshAsync(bool force = false, CancellationToken cancellationToken = default)
    {
        DateTimeOffset now = _clock();

        lock (_gate)
        {
            if (!force && _current is not null && !IsRefreshDueCore(now))
            {
                return _current;
            }
        }

        WeatherLocation? location = await ResolveLocationAsync(cancellationToken).ConfigureAwait(false);
        if (location is null)
        {
            return HandleFailure(now, "无法确定当前城市，请在设置中手动选择城市。");
        }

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
            return HandleFailure(now, result.ErrorMessage ?? "天气数据拉取失败，请稍后重试。");
        }

        WeatherSnapshot snapshot = result.Snapshot;
        snapshot.IsStale = false;
        snapshot.ErrorMessage = null;
        snapshot.FetchedAt = now;
        if (string.IsNullOrWhiteSpace(snapshot.CityName))
        {
            snapshot.CityName = location.Name;
        }

        lock (_gate)
        {
            _current = snapshot;
            _location = location;
            _lastAttemptAt = now;
            _consecutiveFailures = 0;
        }

        TrySaveCache(snapshot);
        return snapshot;
    }

    /// <summary>按配置解析目标位置：手动坐标优先，其次 IP 自动定位。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    private async Task<WeatherLocation?> ResolveLocationAsync(CancellationToken cancellationToken)
    {
        if (_settings.LocationMode == WeatherLocationMode.Manual
            && _settings.Latitude is double latitude
            && _settings.Longitude is double longitude
            && WeatherLocation.IsValidCoordinate(latitude, longitude))
        {
            return new WeatherLocation(_settings.CityName, latitude, longitude, _settings.TimeZone);
        }

        if (_geocoding is not null)
        {
            WeatherLocation? located = await _geocoding.LocateAsync(cancellationToken).ConfigureAwait(false);
            if (located is not null)
            {
                return located;
            }
        }

        return null;
    }

    /// <summary>记录一次失败并返回可展示的快照：有旧数据就标注过期，没有就给出只含错误原因的空快照。</summary>
    /// <param name="now">本次尝试时刻。</param>
    /// <param name="message">中文失败原因。</param>
    private WeatherSnapshot HandleFailure(DateTimeOffset now, string message)
    {
        lock (_gate)
        {
            _lastAttemptAt = now;
            _consecutiveFailures++;

            WeatherSnapshot? fallback = _current ?? _cache.Load();
            if (fallback is not null)
            {
                // 复制一份再标注，保证磁盘上的缓存原件（含原始时间戳）不被改动。
                fallback = fallback.Clone();
                fallback.IsStale = true;
                fallback.ErrorMessage = message;
                _current = fallback;
                return fallback;
            }

            var empty = new WeatherSnapshot
            {
                Provider = _provider.Kind,
                CityName = _settings.CityName,
                FetchedAt = now,
                ErrorMessage = message,
            };

            _current = empty;
            return empty;
        }
    }

    /// <summary>写缓存，磁盘错误只影响下次启动的兜底，不影响本次刷新结果。</summary>
    /// <param name="snapshot">刚拉取成功的快照。</param>
    private void TrySaveCache(WeatherSnapshot snapshot)
    {
        try
        {
            _cache.Save(snapshot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 缓存写不进去时继续运行，下次刷新仍会尝试。
        }
    }

    /// <summary>不加锁的到期判定，供已持锁的调用方使用。</summary>
    /// <param name="now">当前时刻。</param>
    private bool IsRefreshDueCore(DateTimeOffset now)
    {
        if (_lastAttemptAt is null)
        {
            return true;
        }

        DateTimeOffset? next = ComputeNextCore();
        return next is null || now >= next;
    }

    /// <summary>不加锁地计算下次刷新时刻。</summary>
    private DateTimeOffset? ComputeNextCore()
    {
        if (_lastAttemptAt is not DateTimeOffset last)
        {
            return null;
        }

        TimeSpan interval = ComputeInterval();
        DateTimeOffset next = last + interval;

        if (_consecutiveFailures > 0)
        {
            // 指数退避，最多翻 64 倍但被 MaxBackoff 截断，避免断网时高频重试。
            double factor = Math.Pow(2.0, Math.Min(_consecutiveFailures, 6));
            TimeSpan backoff = TimeSpan.FromTicks((long)Math.Min(interval.Ticks * factor, MaxBackoff.Ticks));
            DateTimeOffset retry = last + backoff;
            if (retry > next)
            {
                next = retry;
            }
        }

        if (_provider.PausedUntil is DateTimeOffset pausedUntil && pausedUntil > next)
        {
            next = pausedUntil;
        }

        return next;
    }

    /// <summary>按配置计算刷新间隔，并把越界值裁剪到合法区间。</summary>
    private TimeSpan ComputeInterval() => TimeSpan.FromMinutes(Math.Clamp(
        _settings.RefreshIntervalMinutes,
        WeatherSettings.MinRefreshIntervalMinutes,
        WeatherSettings.MaxRefreshIntervalMinutes));
}
