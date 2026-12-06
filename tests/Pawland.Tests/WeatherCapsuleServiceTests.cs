using Pawland.Core.Capsules;
using Pawland.Core.Settings;
using Pawland.Core.Weather;

namespace Pawland.Tests;

/// <summary>
/// 天气调度服务的测试：刷新节奏、成功写缓存、失败降级与退避（ADR-0007）。
/// </summary>
public sealed class WeatherCapsuleServiceTests : IDisposable
{
    private readonly string _directory;
    private readonly string _cachePath;
    private readonly string _autoLocationCachePath;
    private readonly FakeClock _clock = new();
    private readonly StubWeatherProvider _provider = new();
    private readonly WeatherSettings _settings = new() { RefreshIntervalMinutes = 30 };

    public WeatherCapsuleServiceTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "PawlandTests", Guid.NewGuid().ToString("N"));
        _cachePath = Path.Combine(_directory, "weather.json");
        _autoLocationCachePath = Path.Combine(_directory, "autolocation.json");
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 临时目录清理失败不影响测试结论。
        }
    }

    [Fact]
    public async Task Refresh_Success_StampsTimeAndWritesCache()
    {
        WeatherCapsuleService service = CreateService();
        _provider.Result = WeatherFetchResult.Success(Snapshot());

        WeatherSnapshot snapshot = await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        Assert.False(snapshot.IsStale);
        Assert.Null(snapshot.ErrorMessage);
        Assert.Equal(_clock.Now, snapshot.FetchedAt);
        Assert.Equal(1, _provider.CallCount);
        Assert.Equal(_clock.Now.AddMinutes(30), service.NextRefreshAt);

        WeatherSnapshot? cached = CreateCache().Load();
        Assert.NotNull(cached);
        Assert.Equal("深圳", cached.CityName);
        Assert.False(cached.IsStale);
        Assert.Equal(_clock.Now, cached.FetchedAt);
    }

    [Fact]
    public async Task Refresh_WhenNotDue_ReturnsCurrentWithoutCallingProvider()
    {
        WeatherCapsuleService service = CreateService();
        _provider.Result = WeatherFetchResult.Success(Snapshot());
        await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        WeatherSnapshot second = await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        Assert.Equal(1, _provider.CallCount);
        Assert.Equal("深圳", second.CityName);

        await service.RefreshAsync(force: true, cancellationToken: TestRuntime.Token);
        Assert.Equal(2, _provider.CallCount);
    }

    [Fact]
    public async Task IsRefreshDue_BecomesTrueOnlyAfterInterval()
    {
        WeatherCapsuleService service = CreateService();
        _provider.Result = WeatherFetchResult.Success(Snapshot());
        await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        _clock.Advance(TimeSpan.FromMinutes(29));
        Assert.False(service.IsRefreshDue(_clock.Now));

        _clock.Advance(TimeSpan.FromMinutes(2));
        Assert.True(service.IsRefreshDue(_clock.Now));
    }

    [Fact]
    public async Task Refresh_AfterFailure_ReturnsStaleCacheKeepingOriginalTimestamp()
    {
        WeatherCapsuleService service = CreateService();
        _provider.Result = WeatherFetchResult.Success(Snapshot());
        DateTimeOffset firstFetch = _clock.Now;
        await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        _clock.Advance(TimeSpan.FromMinutes(31));
        _provider.Result = WeatherFetchResult.Failure(WeatherFailureKind.Network, "无法连接天气服务，请检查网络后重试。");

        WeatherSnapshot stale = await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        Assert.True(stale.IsStale);
        Assert.Equal(firstFetch, stale.FetchedAt);
        Assert.Equal(19.4, stale.TemperatureCelsius!.Value, 6);
        Assert.Contains("无法连接", stale.ErrorMessage!, StringComparison.Ordinal);

        // 缓存原件（含原始时间戳）不能被失败结果覆盖。
        WeatherSnapshot? cached = CreateCache().Load();
        Assert.NotNull(cached);
        Assert.False(cached.IsStale);
        Assert.Equal(firstFetch, cached.FetchedAt);
        Assert.Null(cached.ErrorMessage);
    }

    [Fact]
    public async Task Refresh_WhenFailureWithoutCache_ReturnsErrorSnapshot()
    {
        WeatherCapsuleService service = CreateService();
        _provider.Result = WeatherFetchResult.Failure(WeatherFailureKind.Timeout, "请求天气数据超时。");

        WeatherSnapshot snapshot = await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        Assert.Null(snapshot.TemperatureCelsius);
        Assert.Equal(WeatherCondition.Unknown, snapshot.Condition);
        Assert.Equal("请求天气数据超时。", snapshot.ErrorMessage);
        Assert.False(File.Exists(_cachePath));
    }

    [Fact]
    public async Task Refresh_WhenFailuresRepeat_BacksOffToCap()
    {
        WeatherCapsuleService service = CreateService();
        _provider.Result = WeatherFetchResult.Failure(WeatherFailureKind.Network, "网络不可用。");

        await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        // 首次失败：30 分钟间隔翻倍到 60 分钟。
        DateTimeOffset firstRetry = _clock.Now.AddMinutes(60);
        Assert.Equal(firstRetry, service.NextRefreshAt);
        Assert.Equal(1, service.ConsecutiveFailures);

        _clock.Now = firstRetry;
        await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        // 再失败仍被 60 分钟上限截断，不会无限拉长。
        Assert.Equal(firstRetry.AddMinutes(60), service.NextRefreshAt);
        Assert.Equal(2, service.ConsecutiveFailures);
    }

    [Fact]
    public async Task Refresh_WhenProviderIsPaused_WaitsUntilResume()
    {
        WeatherCapsuleService service = CreateService();
        _provider.Result = WeatherFetchResult.Failure(WeatherFailureKind.Unauthorized, "凭据被拒。");
        await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        DateTimeOffset resumeAt = _clock.Now.AddHours(3);
        _provider.IsPaused = true;
        _provider.PausedUntil = resumeAt;

        Assert.True(service.IsPaused);
        Assert.Equal(resumeAt, service.NextRefreshAt);
    }

    [Fact]
    public async Task Refresh_WithManualLocation_UsesConfiguredCoordinates()
    {
        _settings.LocationMode = WeatherLocationMode.Manual;
        _settings.CityName = "上海";
        _settings.Latitude = 31.2304;
        _settings.Longitude = 121.4737;
        _settings.TimeZone = "Asia/Shanghai";
        WeatherCapsuleService service = CreateService();
        _provider.Result = WeatherFetchResult.Success(Snapshot("上海"));

        await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        WeatherLocation location = Assert.IsType<WeatherLocation>(service.Location);
        Assert.Equal("上海", location.Name);
        Assert.Equal(31.2304, location.Latitude, 6);
        Assert.Equal(121.4737, location.Longitude, 6);
        Assert.Equal("Asia/Shanghai", location.TimeZone);
    }

    [Fact]
    public async Task Refresh_WithAutoLocation_UsesGeocoding()
    {
        var geocoding = new StubGeocodingService { Location = new WeatherLocation("深圳", 22.5455, 114.0683) };
        WeatherCapsuleService service = CreateService(geocoding);
        _provider.Result = WeatherFetchResult.Success(Snapshot());

        await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        Assert.Equal(1, geocoding.CallCount);
        Assert.Equal("深圳", _provider.LastLocation!.Name);
    }

    [Fact]
    public async Task Refresh_WhenLocationUnknown_ReturnsErrorWithoutCallingProvider()
    {
        WeatherCapsuleService service = CreateService(new StubGeocodingService { Location = null });

        WeatherSnapshot snapshot = await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        Assert.Contains("城市", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.Equal(0, _provider.CallCount);
        Assert.Equal(1, service.ConsecutiveFailures);
    }

    [Fact]
    public async Task RefreshAsync_ConcurrentCalls_ShareOneRequest()
    {
        WeatherCapsuleService service = CreateService();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _provider.Gate = gate;
        _provider.Result = WeatherFetchResult.Success(Snapshot());

        Task<WeatherSnapshot> timer = service.RefreshAsync(cancellationToken: TestRuntime.Token);
        Task<WeatherSnapshot> manual = service.RefreshAsync(force: true, cancellationToken: TestRuntime.Token);

        gate.SetResult();
        WeatherSnapshot[] results = await Task.WhenAll(timer, manual);

        // 定时刷新与手动刷新重叠时只发一次请求，两个调用拿到同一个结果。
        Assert.Equal(1, _provider.CallCount);
        Assert.Same(results[0], results[1]);
    }

    [Fact]
    public async Task RefreshAsync_WhenLatecomerCancels_OnlyLatecomerThrowsAndStarterSucceeds()
    {
        WeatherCapsuleService service = CreateService();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _provider.Gate = gate;
        _provider.Result = WeatherFetchResult.Success(Snapshot());

        using var latecomerCts = new CancellationTokenSource();
        Task<WeatherSnapshot> starter = service.RefreshAsync(cancellationToken: TestRuntime.Token);
        Task<WeatherSnapshot> latecomer = service.RefreshAsync(force: true, cancellationToken: latecomerCts.Token);

        latecomerCts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => latecomer);

        gate.SetResult();
        WeatherSnapshot result = await starter;

        Assert.Equal(1, _provider.CallCount);
        Assert.Equal("深圳", result.CityName);
    }

    [Fact]
    public async Task RefreshAsync_WhenStarterCancels_SharedRequestContinuesForLatecomer()
    {
        WeatherCapsuleService service = CreateService();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _provider.Gate = gate;
        _provider.Result = WeatherFetchResult.Success(Snapshot());

        using var starterCts = new CancellationTokenSource();
        Task<WeatherSnapshot> starter = service.RefreshAsync(cancellationToken: starterCts.Token);
        Task<WeatherSnapshot> latecomer = service.RefreshAsync(force: true, cancellationToken: TestRuntime.Token);

        starterCts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => starter);

        gate.SetResult();
        WeatherSnapshot result = await latecomer;

        Assert.Equal(1, _provider.CallCount);
        Assert.Equal("深圳", result.CityName);
    }

    [Fact]
    public async Task RefreshAsync_WhenAllWaitersCancel_CancelsUnderlyingRequestAndAllowsRetry()
    {
        WeatherCapsuleService service = CreateService();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceledSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _provider.Gate = gate;
        _provider.CanceledSignal = canceledSignal;
        _provider.Result = WeatherFetchResult.Success(Snapshot());

        using var firstCts = new CancellationTokenSource();
        using var secondCts = new CancellationTokenSource();
        Task<WeatherSnapshot> first = service.RefreshAsync(cancellationToken: firstCts.Token);
        Task<WeatherSnapshot> second = service.RefreshAsync(force: true, cancellationToken: secondCts.Token);

        firstCts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.False(canceledSignal.Task.IsCompleted);

        secondCts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
        await canceledSignal.Task.WaitAsync(TimeSpan.FromSeconds(5), TestRuntime.Token);

        // 全部等待方取消后在途标记应已清理，后续刷新可重新发起请求。
        _provider.Gate = null;
        WeatherSnapshot retried = await service.RefreshAsync(cancellationToken: TestRuntime.Token);
        Assert.Equal(2, _provider.CallCount);
        Assert.Equal("深圳", retried.CityName);
    }

    [Fact]
    public async Task RefreshAsync_WithPreCanceledToken_ThrowsWithoutCallingProvider()
    {
        WeatherCapsuleService service = CreateService();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.RefreshAsync(cancellationToken: cts.Token));
        Assert.Equal(0, _provider.CallCount);
    }

    [Fact]
    public async Task Refresh_WhenFailuresRepeatWithoutCache_DoesNotMarkPlaceholderAsStale()
    {
        WeatherCapsuleService service = CreateService();
        _provider.Result = WeatherFetchResult.Failure(WeatherFailureKind.Network, "网络不可用。");

        WeatherSnapshot first = await service.RefreshAsync(cancellationToken: TestRuntime.Token);
        Assert.False(first.IsStale);

        _clock.Advance(TimeSpan.FromHours(2));
        WeatherSnapshot second = await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        // 从没成功拉取过就不存在「过期缓存」，第二轮失败不能把错误占位标成 IsStale。
        Assert.False(second.IsStale);
        Assert.Null(second.TemperatureCelsius);
        Assert.Equal("网络不可用。", second.ErrorMessage);
    }

    [Fact]
    public async Task Refresh_WithAutoLocation_ReusesLocationWithinLifetime()
    {
        var geocoding = new StubGeocodingService { Location = new WeatherLocation("深圳", 22.5455, 114.0683) };
        WeatherCapsuleService service = CreateService(geocoding);
        _provider.Result = WeatherFetchResult.Success(Snapshot());

        await service.RefreshAsync(cancellationToken: TestRuntime.Token);
        _clock.Advance(TimeSpan.FromMinutes(31));
        await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        // 有效期内复用定位结果，不必每次刷新都打 IP 定位接口。
        Assert.Equal(1, geocoding.CallCount);

        _clock.Advance(WeatherCapsuleService.LocationLifetime);
        await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        Assert.Equal(2, geocoding.CallCount);
    }

    [Fact]
    public async Task Refresh_WhenAutoLocationFails_FallsBackToManualCoordinates()
    {
        _settings.CityName = "上海";
        _settings.Latitude = 31.2304;
        _settings.Longitude = 121.4737;
        WeatherCapsuleService service = CreateService(new StubGeocodingService { Location = null });
        _provider.Result = WeatherFetchResult.Success(Snapshot("上海"));

        await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        WeatherLocation location = Assert.IsType<WeatherLocation>(service.Location);
        Assert.Equal("上海", location.Name);
        Assert.Equal(31.2304, location.Latitude, 6);
    }

    [Fact]
    public void RestoreFromCache_MarksSnapshotStaleAndKeepsRefreshDue()
    {
        CreateCache().Save(new WeatherSnapshot
        {
            CityName = "深圳",
            TemperatureCelsius = 18.0,
            FetchedAt = _clock.Now.AddHours(-2),
        });
        WeatherCapsuleService service = CreateService();

        service.RestoreFromCache();

        WeatherSnapshot current = Assert.IsType<WeatherSnapshot>(service.Current);
        Assert.True(current.IsStale);
        Assert.Equal(_clock.Now.AddHours(-2), current.FetchedAt);
        Assert.True(service.IsRefreshDue(_clock.Now));
        Assert.Null(service.NextRefreshAt);
    }

    [Fact]
    public void RestoreFromCache_WhenCacheCorrupt_LeavesCurrentEmpty()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(_cachePath, "{ broken");
        WeatherCapsuleService service = CreateService();

        service.RestoreFromCache();

        Assert.Null(service.Current);
    }

    [Fact]
    public void RestoreFromCache_LoadsAutoLocationAsFallbackCandidate()
    {
        CreateAutoLocationCache().Save(new AutoLocationCacheState
        {
            City = "杭州",
            Region = "浙江",
            LocationName = "杭州",
            Latitude = 30.27410,
            Longitude = 120.15510,
            TimeZone = "Asia/Shanghai",
            ResolvedAt = _clock.Now.AddHours(-1),
        });
        WeatherCapsuleService service = CreateService(new StubGeocodingService { Location = null });

        service.RestoreFromCache();

        WeatherLocation autoLocation = Assert.IsType<WeatherLocation>(service.AutoLocation);
        Assert.Equal("杭州", autoLocation.Name);
        Assert.Equal(30.27410, autoLocation.Latitude, 6);
        Assert.Equal("Asia/Shanghai", autoLocation.TimeZone);
        Assert.False(service.LastAutoLocationFailed);
    }

    [Fact]
    public async Task Refresh_WhenAutoLocationFails_FallsBackToCachedAutoLocation()
    {
        // 定位时刻早于有效期，本次刷新会重新定位；定位失败后回退到这份缓存坐标。
        CreateAutoLocationCache().Save(new AutoLocationCacheState
        {
            City = "杭州",
            Region = "浙江",
            LocationName = "杭州",
            Latitude = 30.27410,
            Longitude = 120.15510,
            TimeZone = "Asia/Shanghai",
            ResolvedAt = _clock.Now.AddHours(-7),
        });
        WeatherCapsuleService service = CreateService(new StubGeocodingService { Location = null });
        _provider.Result = WeatherFetchResult.Success(Snapshot("杭州"));

        service.RestoreFromCache();
        await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        WeatherLocation location = Assert.IsType<WeatherLocation>(_provider.LastLocation);
        Assert.Equal("杭州", location.Name);
        Assert.Equal(30.27410, location.Latitude, 6);
        Assert.Equal(120.15510, location.Longitude, 6);
        Assert.True(service.LastAutoLocationFailed);
    }

    [Fact]
    public async Task Refresh_WhenAutoLocationTimestampIsInFuture_Relocates()
    {
        // 定位时刻晚于当前时间说明系统时钟回拨或缓存被改写，必须重新定位而不是长期复用。
        CreateAutoLocationCache().Save(new AutoLocationCacheState
        {
            City = "杭州",
            Region = "浙江",
            LocationName = "杭州",
            Latitude = 30.27410,
            Longitude = 120.15510,
            TimeZone = "Asia/Shanghai",
            ResolvedAt = _clock.Now.AddHours(1),
        });
        var geocoding = new StubGeocodingService { Location = new WeatherLocation("深圳", 22.5455, 114.0683) };
        WeatherCapsuleService service = CreateService(geocoding);
        _provider.Result = WeatherFetchResult.Success(Snapshot());

        service.RestoreFromCache();
        await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        Assert.Equal(1, geocoding.CallCount);
        Assert.Equal("深圳", _provider.LastLocation!.Name);
    }

    [Fact]
    public async Task Refresh_WhenResetDuringLocate_DoesNotWriteBackAutoLocation()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var geocoding = new StubGeocodingService
        {
            Location = new WeatherLocation("杭州", 30.27410, 120.15510),
            Gate = gate,
        };
        WeatherCapsuleService service = CreateService(geocoding);
        _provider.Result = WeatherFetchResult.Success(Snapshot("杭州"));

        Task<WeatherSnapshot> refresh = service.RefreshAsync(cancellationToken: TestRuntime.Token);
        Assert.Equal(1, geocoding.CallCount);

        service.ResetSchedule(clearAutoLocation: true);
        gate.SetResult();
        await refresh;

        // 重置发生在定位途中：本轮结果不回写自动定位状态，下一次刷新会重新定位。
        Assert.Null(service.AutoLocation);
        Assert.False(service.LastAutoLocationFailed);
    }

    [Fact]
    public async Task Refresh_WhenLocationUnknown_MarksAutoLocationFailed()
    {
        WeatherCapsuleService service = CreateService(new StubGeocodingService { Location = null });

        await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        Assert.True(service.LastAutoLocationFailed);
        Assert.Null(service.AutoLocation);
        Assert.Equal(0, _provider.CallCount);
    }

    [Fact]
    public async Task Refresh_WhenAutoLocationSucceeds_ClearsFailureFlag()
    {
        var geocoding = new StubGeocodingService { Location = null };
        WeatherCapsuleService service = CreateService(geocoding);
        _provider.Result = WeatherFetchResult.Success(Snapshot());
        await service.RefreshAsync(cancellationToken: TestRuntime.Token);
        Assert.True(service.LastAutoLocationFailed);

        geocoding.Location = new WeatherLocation("深圳", 22.5455, 114.0683);
        _clock.Advance(TimeSpan.FromMinutes(61));
        await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        Assert.False(service.LastAutoLocationFailed);
        Assert.Equal("深圳", Assert.IsType<WeatherLocation>(service.AutoLocation).Name);
    }

    [Fact]
    public async Task ResetSchedule_MakesNextRefreshDueImmediately()
    {
        WeatherCapsuleService service = CreateService();
        _provider.Result = WeatherFetchResult.Success(Snapshot());
        await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        Assert.False(service.IsRefreshDue(_clock.Now));
        Assert.NotNull(service.NextRefreshAt);

        service.ResetSchedule();

        Assert.True(service.IsRefreshDue(_clock.Now));
        Assert.Null(service.NextRefreshAt);
    }

    [Fact]
    public void ResetSchedule_WithClearAutoLocation_DropsCachedLocation()
    {
        CreateAutoLocationCache().Save(new AutoLocationCacheState
        {
            City = "杭州",
            Region = "浙江",
            LocationName = "杭州",
            Latitude = 30.27410,
            Longitude = 120.15510,
            TimeZone = "Asia/Shanghai",
            ResolvedAt = _clock.Now.AddHours(-1),
        });
        WeatherCapsuleService service = CreateService(new StubGeocodingService { Location = null });
        service.RestoreFromCache();
        Assert.NotNull(service.AutoLocation);

        service.ResetSchedule(clearAutoLocation: true);

        Assert.Null(service.AutoLocation);
        Assert.False(service.LastAutoLocationFailed);
        Assert.False(File.Exists(_autoLocationCachePath));
    }

    [Fact]
    public void ResetSchedule_WithoutClearingAutoLocation_KeepsCachedLocation()
    {
        CreateAutoLocationCache().Save(new AutoLocationCacheState
        {
            City = "杭州",
            Region = "浙江",
            LocationName = "杭州",
            Latitude = 30.27410,
            Longitude = 120.15510,
            TimeZone = "Asia/Shanghai",
            ResolvedAt = _clock.Now.AddHours(-1),
        });
        WeatherCapsuleService service = CreateService(new StubGeocodingService { Location = null });
        service.RestoreFromCache();

        service.ResetSchedule();

        Assert.NotNull(service.AutoLocation);
        Assert.True(File.Exists(_autoLocationCachePath));
    }

    [Fact]
    public void Constructor_RejectsMissingDependencies()
    {
        Assert.Throws<ArgumentNullException>(() => new WeatherCapsuleService(null!, _provider, CreateCache()));
        Assert.Throws<ArgumentNullException>(() => new WeatherCapsuleService(_settings, null!, CreateCache()));
        Assert.Throws<ArgumentNullException>(() => new WeatherCapsuleService(_settings, _provider, null!));
    }

    /// <summary>构造一个带默认值的成功快照，时间戳由服务负责改写。</summary>
    private static WeatherSnapshot Snapshot(string city = "深圳") => new()
    {
        Provider = WeatherProviderKind.OpenMeteo,
        CityName = city,
        TemperatureCelsius = 19.4,
        Condition = WeatherCondition.Cloudy,
        ConditionText = "阴",
        TodayHighCelsius = 23.1,
        TodayLowCelsius = 16.2,
    };

    private JsonFileCache<WeatherSnapshot> CreateCache()
        => new(_cachePath, CapsulesJsonContext.Default.WeatherSnapshot);

    private JsonFileCache<AutoLocationCacheState> CreateAutoLocationCache()
        => new(_autoLocationCachePath, CapsulesJsonContext.Default.AutoLocationCacheState);

    /// <summary>构造服务；未指定定位服务时给一个能定位到深圳的桩，让默认的自动定位分支可用。</summary>
    private WeatherCapsuleService CreateService(IGeocodingService? geocoding = null)
        => new(
            _settings,
            _provider,
            CreateCache(),
            geocoding ?? new StubGeocodingService { Location = new WeatherLocation("深圳", 22.5455, 114.0683) },
            CreateAutoLocationCache(),
            _clock.Read);
}
