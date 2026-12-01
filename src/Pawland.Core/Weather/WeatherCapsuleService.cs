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
/// <para>同一时刻只允许一次刷新在途：定时刷新与手动刷新重叠时，后到的调用复用同一个任务，
/// 既不会重复出站请求、浪费数据源配额，也不会出现早发起晚返回的旧快照盖掉新快照。</para>
/// <para>失败不会覆盖缓存：连续失败按指数退避拉长下次尝试间隔，最长 60 分钟；
/// 数据源自身熔断时直接采用它的恢复时刻，避免在冷却期内做无意义的往返。</para>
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
    private readonly IGeocodingService? _geocoding;
    private readonly Func<DateTimeOffset> _clock;

    private PendingRefresh? _pending;
    private WeatherSnapshot? _current;
    private WeatherSnapshot? _lastValid;
    private WeatherLocation? _location;
    private WeatherLocation? _autoLocation;
    private DateTimeOffset? _autoLocationAt;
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

    /// <summary>最近一次使用的目标位置。</summary>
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
            _lastValid = cached;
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
    /// <param name="cancellationToken">取消令牌；调用方主动取消时会向外抛出，不误伤仍在等待同一在途请求的其他调用方。</param>
    /// <returns>成功时是新快照；失败时是带 <see cref="WeatherSnapshot.IsStale"/> 与错误原因的旧快照，永不返回 <see langword="null"/>。</returns>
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

            // 已有刷新在途时复用它：定时刷新与手动刷新重叠不会打出两次请求。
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
            // 结果统一经 pending 交给所有等待方，这里不必等待它完成。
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
                    shouldCancel = true;
                }
            }

            if (shouldCancel)
            {
                try
                {
                    pending.Cancellation.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // 底层请求恰好已完成并释放了取消源，忽略即可。
                }
            }
        }
    }

    /// <summary>执行一次刷新，并把结果（或异常、取消）交给在途任务的所有等待方。</summary>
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

        // 先摘掉在途标记再完成，等待方被唤醒时看到的就是「本轮已结束」。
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

    /// <summary>刷新主体：解析位置、拉取数据、更新状态、写缓存。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    private async Task<WeatherSnapshot> RefreshCoreAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = _clock();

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
            _lastValid = snapshot;
            _location = location;
            _lastAttemptAt = now;
            _consecutiveFailures = 0;
        }

        TrySaveCache(snapshot);
        return snapshot;
    }

    /// <summary>
    /// 按配置解析目标位置：手动模式下坐标有效就直接用；自动模式先复用有效期内的定位结果，
    /// 需要重新定位而定位失败时，依次回退到上次定位与已配置的手动坐标。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    private async Task<WeatherLocation?> ResolveLocationAsync(CancellationToken cancellationToken)
    {
        WeatherLocation? manual = TryCreateManualLocation();
        if (_settings.LocationMode == WeatherLocationMode.Manual && manual is not null)
        {
            return manual;
        }

        DateTimeOffset now = _clock();
        WeatherLocation? cached;
        DateTimeOffset? cachedAt;
        lock (_gate)
        {
            cached = _autoLocation;
            cachedAt = _autoLocationAt;
        }

        if (cached is not null && cachedAt is DateTimeOffset resolvedAt && now - resolvedAt < LocationLifetime)
        {
            return cached;
        }

        if (_geocoding is not null)
        {
            WeatherLocation? located = await _geocoding.LocateAsync(cancellationToken).ConfigureAwait(false);
            if (located is not null)
            {
                lock (_gate)
                {
                    _autoLocation = located;
                    _autoLocationAt = _clock();
                }

                return located;
            }
        }

        return cached ?? manual;
    }

    /// <summary>把配置里的手动城市转成位置对象，坐标不可用时返回 <see langword="null"/>。</summary>
    private WeatherLocation? TryCreateManualLocation()
        => _settings.Latitude is double latitude
            && _settings.Longitude is double longitude
            && WeatherLocation.IsValidCoordinate(latitude, longitude)
            ? new WeatherLocation(_settings.CityName, latitude, longitude, _settings.TimeZone)
            : null;

    /// <summary>记录一次失败并返回可展示的快照：有有效数据就标注过期，没有就给出只含错误原因的空快照。</summary>
    /// <param name="now">本次尝试时刻。</param>
    /// <param name="message">中文失败原因。</param>
    private WeatherSnapshot HandleFailure(DateTimeOffset now, string message)
    {
        lock (_gate)
        {
            _lastAttemptAt = now;
            _consecutiveFailures++;

            // 只回退真正的有效数据：上一轮失败留下的错误占位不能被当成「过期缓存」。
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
