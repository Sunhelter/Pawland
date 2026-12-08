using Pawland.Core.Capsules;
using Pawland.Core.Location;
using Pawland.Core.Settings;

namespace Pawland.Core.Weather;

/// <summary>
/// 天气胶囊统一调度服务（ADR-0007）：从 <see cref="ICurrentPlaceService"/> 读取城市，
/// 经 <see cref="WeatherLocationResolver"/> 转换位置并按节拍与退避策略拉取天气，失败时回退缓存。
/// </summary>
public sealed class WeatherCapsuleService
{
    public static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(60);

    private readonly Lock _gate = new();
    private readonly WeatherSettings _settings;
    private readonly IWeatherProvider _provider;
    private readonly JsonFileCache<WeatherSnapshot> _cache;
    private readonly WeatherLocationResolver _locationResolver;
    private readonly ICurrentPlaceService _currentPlace;
    private readonly Func<DateTimeOffset> _clock;

    private PendingRefresh? _pending;
    private WeatherSnapshot? _current;
    private WeatherSnapshot? _lastValid;
    private WeatherLocation? _location;
    private DateTimeOffset? _lastAttemptAt;
    private int _consecutiveFailures;

    public WeatherCapsuleService(
        WeatherSettings settings,
        IWeatherProvider provider,
        JsonFileCache<WeatherSnapshot> cache,
        ICurrentPlaceService currentPlace,
        WeatherLocationResolver locationResolver,
        Func<DateTimeOffset>? clock = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(currentPlace);
        ArgumentNullException.ThrowIfNull(locationResolver);

        _settings = settings;
        _provider = provider;
        _cache = cache;
        _currentPlace = currentPlace;
        _locationResolver = locationResolver;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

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

    public LocationPlace? CurrentPlace => _currentPlace.Current;
    public bool IsPaused => _provider.IsPaused;
    public TimeSpan RefreshInterval => ComputeInterval();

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

    /// <summary>从磁盘缓存预填当前快照并标记为过期，直至首次拉取成功。</summary>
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

    public void ResetSchedule()
    {
        lock (_gate)
        {
            _lastAttemptAt = null;
            _consecutiveFailures = 0;
        }
    }

    public bool IsRefreshDue(DateTimeOffset now)
    {
        lock (_gate)
        {
            return IsRefreshDueCore(now);
        }
    }

    /// <summary>拉取天气；同城在途请求单飞复用，单个调用方取消不影响其他等待方。</summary>
    public Task<WeatherSnapshot> RefreshAsync(bool force = false, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<WeatherSnapshot>(cancellationToken);
        }

        PendingRefresh pending;
        bool isStarter;
        string placeKey = _currentPlace.Current?.LocationKey ?? string.Empty;

        lock (_gate)
        {
            if (!force && _current is not null && !IsRefreshDueCore(_clock()))
            {
                return Task.FromResult(_current);
            }

            // 仅复用同一座城市的在途刷新，避免城市切换后并入旧城市请求。
            if (_pending is { } existing
                && string.Equals(existing.PlaceKey, placeKey, StringComparison.Ordinal))
            {
                pending = existing;
                pending.WaiterCount++;
                isStarter = false;
            }
            else
            {
                pending = new PendingRefresh { PlaceKey = placeKey };
                _pending = pending;
                isStarter = true;
            }
        }

        if (isStarter)
        {
            _ = CompleteRefreshAsync(pending);
        }

        return AwaitPendingAsync(pending, cancellationToken);
    }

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
            ClearPendingIfCurrent(pending);
            pending.Completion.TrySetCanceled(pending.Cancellation.Token);
            pending.Cancellation.Dispose();
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            failure = ex;
        }

        // 先清除在途标记再完成任务，确保被唤醒的等待方观测到本轮已结束。
        ClearPendingIfCurrent(pending);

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

    private void ClearPendingIfCurrent(PendingRefresh pending)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_pending, pending))
            {
                _pending = null;
            }
        }
    }

    private sealed class PendingRefresh
    {
        public TaskCompletionSource<WeatherSnapshot> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public CancellationTokenSource Cancellation { get; } = new();
        public int WaiterCount { get; set; } = 1;
        public string PlaceKey { get; init; } = string.Empty;
    }

    private async Task<WeatherSnapshot> RefreshCoreAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = _clock();
        LocationPlace? place = _currentPlace.Current;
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

        return await FetchAndStoreAsync(location, place.ShortName, place.LocationKey, now, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<WeatherSnapshot> FetchAndStoreAsync(
        WeatherLocation location,
        string cityName,
        string placeKey,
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
        snapshot.CityName = cityName;

        lock (_gate)
        {
            // 请求期间城市已变化时，不把旧城市结果写回快照、节拍与缓存。
            if (!string.Equals(_currentPlace.Current?.LocationKey, placeKey, StringComparison.Ordinal))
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

    private WeatherSnapshot HandleFailure(DateTimeOffset now, string message)
    {
        lock (_gate)
        {
            _lastAttemptAt = now;
            _consecutiveFailures++;

            // 仅回退有效快照，避免将失败占位当作可用缓存。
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
                CityName = _location?.Name ?? _currentPlace.Current?.ShortName ?? string.Empty,
                FetchedAt = now,
                ErrorMessage = message,
            };

            _current = empty;
            return empty;
        }
    }

    private void TrySaveCache(WeatherSnapshot snapshot)
    {
        try
        {
            _cache.Save(snapshot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 缓存写盘失败仅影响下次冷启动预填，后续刷新仍会重试。
        }
    }

    private bool IsRefreshDueCore(DateTimeOffset now)
    {
        if (_lastAttemptAt is null)
        {
            return true;
        }

        DateTimeOffset? next = ComputeNextCore();
        return next is null || now >= next;
    }

    private DateTimeOffset? ComputeNextCore()
    {
        if (_lastAttemptAt is not DateTimeOffset last)
        {
            return null;
        }

        DateTimeOffset next = BackoffCalculator.ComputeNextAttempt(last, ComputeInterval(), _consecutiveFailures, MaxBackoff);

        return _provider.PausedUntil is DateTimeOffset pausedUntil && pausedUntil > next
            ? pausedUntil
            : next;
    }

    private TimeSpan ComputeInterval() => TimeSpan.FromMinutes(Math.Clamp(
        _settings.RefreshIntervalMinutes,
        WeatherSettings.MinRefreshIntervalMinutes,
        WeatherSettings.MaxRefreshIntervalMinutes));
}
