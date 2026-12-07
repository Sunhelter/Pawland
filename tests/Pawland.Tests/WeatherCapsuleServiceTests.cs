using Pawland.Core.Capsules;
using Pawland.Core.Location;
using Pawland.Core.Settings;
using Pawland.Core.Weather;

namespace Pawland.Tests;

/// <summary>
/// 天气调度服务的测试：刷新节奏、两层位置解析、成功写缓存、失败降级与退避（ADR-0007）。
/// </summary>
public sealed class WeatherCapsuleServiceTests : IDisposable
{
    private static readonly AdministrativeRegion WestLake =
        Assert.IsType<AdministrativeRegion>(AdministrativeRegion.TryCreate("330106", "浙江省", "杭州市", "西湖区"));

    private readonly string _directory;
    private readonly string _cachePath;
    private readonly string _autoLocationCachePath;
    private readonly FakeClock _clock = new();
    private readonly StubWeatherProvider _provider = new();
    private readonly StubRegionCatalog _catalog = new();
    private readonly StubWeatherLocationResolver _resolver = new();
    private readonly StubIpCityLookup _ipCity = new();
    private readonly StubAutoLocationService _autoLocation = new();
    private readonly WeatherSettings _settings = new() { RefreshIntervalMinutes = 30 };

    public WeatherCapsuleServiceTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "PawlandTests", Guid.NewGuid().ToString("N"));
        _cachePath = Path.Combine(_directory, "weather.json");
        _autoLocationCachePath = Path.Combine(_directory, "autolocation.json");

        _catalog.MatchResult = WestLake;
        _ipCity.Result = new IpCityResult("203.0.113.10", "杭州", "浙江");
        _resolver.Location = CreateLocation(WestLake);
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
        Assert.Equal("西湖区", cached.CityName);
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
        Assert.Equal("西湖区", second.CityName);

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
    public async Task Refresh_WithManualRegion_UsesConfiguredRegionWithoutIpLookup()
    {
        _settings.LocationMode = WeatherLocationMode.Manual;
        _settings.RegionCode = "310104";
        _settings.Province = "上海市";
        _settings.District = "徐汇区";
        WeatherCapsuleService service = CreateService();
        _provider.Result = WeatherFetchResult.Success(Snapshot("西湖区"));

        await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        AdministrativeRegion region = Assert.IsType<AdministrativeRegion>(_resolver.LastRegion);
        Assert.Equal("310104", region.Code);
        Assert.Equal(0, _ipCity.CallCount);
        Assert.Equal(0, _catalog.LoadCount);

        WeatherLocation location = Assert.IsType<WeatherLocation>(service.Location);
        Assert.Equal("西湖区", location.Name);
    }

    [Fact]
    public async Task Refresh_WithAutoLocation_MatchesIpCityAgainstCatalog()
    {
        WeatherCapsuleService service = CreateService();
        _provider.Result = WeatherFetchResult.Success(Snapshot());

        await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        Assert.Equal(1, _ipCity.CallCount);
        Assert.Equal("杭州", _catalog.LastMatchCity);
        Assert.Equal("330106", Assert.IsType<AdministrativeRegion>(service.AutoLocation).Code);
        Assert.Equal("330106", Assert.IsType<AdministrativeRegion>(_resolver.LastRegion).Code);
        Assert.False(service.LastAutoLocationFailed);
    }

    [Fact]
    public async Task Refresh_WhenAutoLocationSucceeds_PersistsRegionForRestart()
    {
        WeatherCapsuleService service = CreateService();
        _provider.Result = WeatherFetchResult.Success(Snapshot());

        await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        AutoLocationCacheState saved = Assert.IsType<AutoLocationCacheState>(CreateAutoLocationCache().Load());
        Assert.Equal("330106", saved.RegionCode);
        Assert.Equal("浙江省", saved.Province);
        Assert.Equal("杭州市", saved.City);
        Assert.Equal("西湖区", saved.District);
        Assert.Equal("203.0.113.10", saved.Ip);
        Assert.Equal(_clock.Now, saved.ResolvedAt);

        // 重启后先由缓存预填区划，即使 IP 查询尚未完成也能按上次地区刷新。
        WeatherCapsuleService restarted = CreateService();
        restarted.RestoreFromCache();

        Assert.Equal("330106", Assert.IsType<AdministrativeRegion>(restarted.AutoLocation).Code);
    }

    [Fact]
    public async Task Refresh_WhenResetDuringLocate_DoesNotPersistRegion()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ipCity.Gate = gate;
        WeatherCapsuleService service = CreateService();
        _provider.Result = WeatherFetchResult.Success(Snapshot());

        Task<WeatherSnapshot> refresh = service.RefreshAsync(cancellationToken: TestRuntime.Token);
        service.ResetSchedule(clearAutoLocation: true);
        gate.SetResult();
        await refresh;

        Assert.False(File.Exists(_autoLocationCachePath));
    }

    [Fact]
    public async Task Refresh_FillsSnapshotCityNameWithShortName()
    {
        WeatherCapsuleService service = CreateService();
        _provider.Result = WeatherFetchResult.Success(Snapshot(string.Empty));

        WeatherSnapshot snapshot = await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        // 灵动岛与悬停提示只展示第一层的末级简短展示名。
        Assert.Equal("西湖区", snapshot.CityName);
    }

    [Fact]
    public async Task Refresh_WhenLocationUnknown_ReturnsErrorWithoutCallingProvider()
    {
        _catalog.MatchResult = null;
        WeatherCapsuleService service = CreateService();

        WeatherSnapshot snapshot = await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        Assert.Contains("地区", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.Equal(0, _provider.CallCount);
        Assert.Equal(0, _resolver.CallCount);
        Assert.Equal(1, service.ConsecutiveFailures);
    }

    [Fact]
    public async Task Refresh_WhenConversionFails_ReturnsErrorWithoutCallingProvider()
    {
        _resolver.Location = null;
        WeatherCapsuleService service = CreateService();

        WeatherSnapshot snapshot = await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        Assert.Contains("位置", snapshot.ErrorMessage!, StringComparison.Ordinal);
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
        Assert.Equal("西湖区", result.CityName);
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
        Assert.Equal("西湖区", result.CityName);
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
        Assert.Equal("西湖区", retried.CityName);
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
    public async Task Refresh_WithAutoLocation_ReusesRegionWithinLifetime()
    {
        WeatherCapsuleService service = CreateService();
        _provider.Result = WeatherFetchResult.Success(Snapshot());

        await service.RefreshAsync(cancellationToken: TestRuntime.Token);
        _clock.Advance(TimeSpan.FromMinutes(31));
        await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        // 有效期内复用匹配结果，不必每次刷新都打 IP 定位接口。
        Assert.Equal(1, _ipCity.CallCount);

        _clock.Advance(WeatherCapsuleService.LocationLifetime);
        await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        Assert.Equal(2, _ipCity.CallCount);
    }

    [Fact]
    public void RestoreFromCache_MarksSnapshotStaleAndKeepsRefreshDue()
    {
        CreateCache().Save(new WeatherSnapshot
        {
            CityName = "西湖区",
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
        CreateAutoLocationCache().Save(CreateAutoLocationState(WestLake, _clock.Now.AddHours(-1)));
        WeatherCapsuleService service = CreateService();

        service.RestoreFromCache();

        AdministrativeRegion region = Assert.IsType<AdministrativeRegion>(service.AutoLocation);
        Assert.Equal("330106", region.Code);
        Assert.Equal("浙江省 杭州市 西湖区", region.FullName);
        Assert.False(service.LastAutoLocationFailed);
    }

    [Fact]
    public async Task Refresh_WhenAutoLocationFails_FallsBackToCachedRegion()
    {
        // 定位时刻早于有效期，本次刷新会重新定位；匹配失败后回退到这份缓存区划。
        CreateAutoLocationCache().Save(CreateAutoLocationState(WestLake, _clock.Now.AddHours(-7)));
        _catalog.MatchResult = null;
        WeatherCapsuleService service = CreateService();
        _provider.Result = WeatherFetchResult.Success(Snapshot());

        service.RestoreFromCache();
        await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        AdministrativeRegion region = Assert.IsType<AdministrativeRegion>(_resolver.LastRegion);
        Assert.Equal("330106", region.Code);
        Assert.True(service.LastAutoLocationFailed);
    }

    [Fact]
    public async Task Refresh_WhenAutoLocationTimestampIsInFuture_Relocates()
    {
        // 定位时刻晚于当前时间说明系统时钟回拨或缓存被改写，必须重新定位而不是长期复用。
        CreateAutoLocationCache().Save(CreateAutoLocationState(WestLake, _clock.Now.AddHours(1)));
        WeatherCapsuleService service = CreateService();
        _provider.Result = WeatherFetchResult.Success(Snapshot());

        service.RestoreFromCache();
        await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        Assert.Equal(1, _ipCity.CallCount);
    }

    [Fact]
    public async Task Refresh_WhenResetDuringLocate_DoesNotWriteBackAutoLocation()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ipCity.Gate = gate;
        WeatherCapsuleService service = CreateService();
        _provider.Result = WeatherFetchResult.Success(Snapshot());

        Task<WeatherSnapshot> refresh = service.RefreshAsync(cancellationToken: TestRuntime.Token);
        Assert.Equal(1, _ipCity.CallCount);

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
        _catalog.MatchResult = null;
        WeatherCapsuleService service = CreateService();

        await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        Assert.True(service.LastAutoLocationFailed);
        Assert.Null(service.AutoLocation);
        Assert.Equal(0, _provider.CallCount);
    }

    [Fact]
    public async Task Refresh_WhenAutoLocationSucceeds_ClearsFailureFlag()
    {
        _catalog.MatchResult = null;
        WeatherCapsuleService service = CreateService();
        _provider.Result = WeatherFetchResult.Success(Snapshot());
        await service.RefreshAsync(cancellationToken: TestRuntime.Token);
        Assert.True(service.LastAutoLocationFailed);

        _catalog.MatchResult = WestLake;
        _clock.Advance(TimeSpan.FromMinutes(61));
        await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        Assert.False(service.LastAutoLocationFailed);
        Assert.Equal("西湖区", Assert.IsType<AdministrativeRegion>(service.AutoLocation).ShortName);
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
    public void ResetSchedule_WithClearAutoLocation_DropsCachedRegion()
    {
        CreateAutoLocationCache().Save(CreateAutoLocationState(WestLake, _clock.Now.AddHours(-1)));
        WeatherCapsuleService service = CreateService();
        service.RestoreFromCache();
        Assert.NotNull(service.AutoLocation);

        service.ResetSchedule(clearAutoLocation: true);

        Assert.Null(service.AutoLocation);
        Assert.False(service.LastAutoLocationFailed);
        Assert.False(File.Exists(_autoLocationCachePath));
    }

    [Fact]
    public void ResetSchedule_WithoutClearingAutoLocation_KeepsCachedRegion()
    {
        CreateAutoLocationCache().Save(CreateAutoLocationState(WestLake, _clock.Now.AddHours(-1)));
        WeatherCapsuleService service = CreateService();
        service.RestoreFromCache();

        service.ResetSchedule();

        Assert.NotNull(service.AutoLocation);
        Assert.True(File.Exists(_autoLocationCachePath));
    }

    [Fact]
    public async Task Refresh_WithManualPlace_UsesConfiguredCoordinatesWithoutAutoLocation()
    {
        LocationPlace place = WestLakePlace();
        _settings.LocationMode = WeatherLocationMode.Manual;
        _settings.ApplyManualPlace(place);
        _resolver.PlaceResult = WeatherLocationResolution.Resolved(CreatePlaceLocation(place));
        WeatherCapsuleService service = CreatePlaceService();
        _provider.Result = WeatherFetchResult.Success(Snapshot("临时名称"));

        WeatherSnapshot snapshot = await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        // 灵动岛与悬停提示只展示统一位置模型的末级简短展示名。
        Assert.Equal("西湖区", snapshot.CityName);
        Assert.Equal(0, _autoLocation.EnsureCallCount);

        WeatherLocation location = Assert.IsType<WeatherLocation>(_provider.LastLocation);
        Assert.Equal(place.Latitude, location.Latitude, 6);
        Assert.Equal(place.Longitude, location.Longitude, 6);
        Assert.Equal(place.LocationKey, Assert.IsType<LocationPlace>(service.CurrentPlace).LocationKey);
    }

    [Fact]
    public async Task Refresh_WithManualPlaceInOtherRegion_UsesPlaceTimeZone()
    {
        LocationPlace place = OtherRegionPlace();
        _settings.LocationMode = WeatherLocationMode.Manual;
        _settings.ApplyManualPlace(place);
        _resolver.PlaceResult = WeatherLocationResolution.Resolved(CreatePlaceLocation(place));
        WeatherCapsuleService service = CreatePlaceService();
        _provider.Result = WeatherFetchResult.Success(Snapshot(string.Empty));

        WeatherSnapshot snapshot = await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        Assert.Equal("东京", snapshot.CityName);
        Assert.False(Assert.IsType<LocationPlace>(service.CurrentPlace).IsMainlandChina);
        Assert.Equal("Asia/Tokyo", Assert.IsType<WeatherLocation>(_provider.LastLocation).TimeZone);
    }

    [Fact]
    public async Task Refresh_WithAutoLocation_ConsumesAutoLocationService()
    {
        LocationPlace place = WestLakePlace();
        _autoLocation.Result = place;
        _resolver.PlaceResult = WeatherLocationResolution.Resolved(CreatePlaceLocation(place));
        WeatherCapsuleService service = CreatePlaceService();
        _provider.Result = WeatherFetchResult.Success(Snapshot());

        await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        // 自动模式不再走出口 IP 归属查询与行政区划目录，位置只来自独立定位服务。
        Assert.Equal(1, _autoLocation.EnsureCallCount);
        Assert.False(_autoLocation.LastForce);
        Assert.Equal(0, _ipCity.CallCount);
        Assert.Equal(0, _catalog.LoadCount);
        Assert.Equal(place.LocationKey, Assert.IsType<LocationPlace>(service.CurrentPlace).LocationKey);
    }

    [Fact]
    public async Task ResetSchedule_WithClearAutoLocation_ResetsAutoLocationService()
    {
        LocationPlace place = WestLakePlace();
        _autoLocation.Result = place;
        _resolver.PlaceResult = WeatherLocationResolution.Resolved(CreatePlaceLocation(place));
        WeatherCapsuleService service = CreatePlaceService();
        _provider.Result = WeatherFetchResult.Success(Snapshot());
        await service.RefreshAsync(cancellationToken: TestRuntime.Token);
        Assert.NotNull(service.CurrentPlace);

        service.ResetSchedule();
        Assert.Equal(0, _autoLocation.ResetCount);
        Assert.NotNull(service.CurrentPlace);

        service.ResetSchedule(clearAutoLocation: true);

        Assert.Equal(1, _autoLocation.ResetCount);
        Assert.Null(service.CurrentPlace);
        Assert.True(service.IsRefreshDue(_clock.Now));
    }

    [Fact]
    public async Task Refresh_WhenReverseLookupHasNoMatch_StillFetchesWeather()
    {
        _provider.Kind = WeatherProviderKind.QWeather;
        _resolver.Kind = WeatherProviderKind.QWeather;
        LocationPlace place = OtherRegionPlace();
        _settings.LocationMode = WeatherLocationMode.Manual;
        _settings.ApplyManualPlace(place);
        _resolver.PlaceResult = WeatherLocationResolution.CoordinateFallback(CreatePlaceLocation(place));
        WeatherCapsuleService service = CreatePlaceService();
        _provider.Result = WeatherFetchResult.Success(Snapshot());

        WeatherSnapshot snapshot = await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        // 反查无匹配只是缺少数据源专用位置参数，天气请求照常进行。
        Assert.False(snapshot.IsStale);
        Assert.Equal(1, _resolver.CallCount);
        Assert.Equal(1, _provider.CallCount);
        Assert.Equal("东京", snapshot.CityName);
    }

    [Fact]
    public async Task Refresh_WhenReverseLookupFails_ReportsReasonWithoutWeatherRequest()
    {
        _provider.Kind = WeatherProviderKind.QWeather;
        _resolver.Kind = WeatherProviderKind.QWeather;
        _settings.LocationMode = WeatherLocationMode.Manual;
        _settings.ApplyManualPlace(WestLakePlace());
        _resolver.PlaceResult = WeatherLocationResolution.Failed(
            "和风天气访问被拒绝，请检查 API Key 是否有效且与专属 Host 匹配。");
        WeatherCapsuleService service = CreatePlaceService();

        WeatherSnapshot snapshot = await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        Assert.Contains("访问被拒绝", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.Equal(0, _provider.CallCount);
        Assert.Equal(1, service.ConsecutiveFailures);
    }

    [Fact]
    public async Task Refresh_WhenReverseLookupFails_FallsBackToCachedSnapshot()
    {
        DateTimeOffset cachedAt = _clock.Now.AddHours(-2);
        CreateCache().Save(new WeatherSnapshot
        {
            Provider = WeatherProviderKind.QWeather,
            CityName = "西湖区",
            TemperatureCelsius = 18.0,
            FetchedAt = cachedAt,
        });
        _provider.Kind = WeatherProviderKind.QWeather;
        _resolver.Kind = WeatherProviderKind.QWeather;
        _settings.LocationMode = WeatherLocationMode.Manual;
        _settings.ApplyManualPlace(WestLakePlace());
        _resolver.PlaceResult = WeatherLocationResolution.Failed(
            "和风天气本月请求次数已达上限，已停止自动刷新；可下月恢复，或改用 Open-Meteo。");
        WeatherCapsuleService service = CreatePlaceService();
        service.RestoreFromCache();

        WeatherSnapshot snapshot = await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        // 硬失败直接降级到上次成功快照，不请求天气接口，也不改动缓存时间戳。
        Assert.True(snapshot.IsStale);
        Assert.Equal(cachedAt, snapshot.FetchedAt);
        Assert.Equal(18.0, snapshot.TemperatureCelsius!.Value, 6);
        Assert.Contains("上限", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.Equal(0, _provider.CallCount);
    }

    [Fact]
    public async Task Refresh_WhenAutoLocationUnavailable_ReturnsErrorWithoutProvider()
    {
        _autoLocation.Result = null;
        WeatherCapsuleService service = CreatePlaceService();

        WeatherSnapshot snapshot = await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        Assert.Contains("位置", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.Equal(0, _provider.CallCount);
        Assert.Equal(0, _resolver.CallCount);
    }

    [Fact]
    public async Task Refresh_WhenResetDuringReverseLookup_DoesNotWriteBackState()
    {
        _provider.Kind = WeatherProviderKind.QWeather;
        _resolver.Kind = WeatherProviderKind.QWeather;
        LocationPlace place = WestLakePlace();
        _settings.LocationMode = WeatherLocationMode.Manual;
        _settings.ApplyManualPlace(place);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _resolver.Gate = gate;
        _resolver.PlaceResult = WeatherLocationResolution.Resolved(CreatePlaceLocation(place));
        WeatherCapsuleService service = CreatePlaceService();
        _provider.Result = WeatherFetchResult.Success(Snapshot());

        Task<WeatherSnapshot> refresh = service.RefreshAsync(cancellationToken: TestRuntime.Token);
        service.ResetSchedule(clearAutoLocation: true);
        gate.SetResult();
        WeatherSnapshot snapshot = await refresh;

        // 重置发生在位置转换途中：本轮结果可用，但不得回写位置、快照与磁盘缓存。
        Assert.False(snapshot.IsStale);
        Assert.Null(service.CurrentPlace);
        Assert.Null(service.Current);
        Assert.False(File.Exists(_cachePath));
    }

    [Fact]
    public async Task Refresh_WhenResetDuringWeatherRequest_DoesNotWriteBackState()
    {
        LocationPlace place = WestLakePlace();
        _settings.LocationMode = WeatherLocationMode.Manual;
        _settings.ApplyManualPlace(place);
        _resolver.PlaceResult = WeatherLocationResolution.Resolved(CreatePlaceLocation(place));
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _provider.Gate = gate;
        _provider.Result = WeatherFetchResult.Success(Snapshot());
        WeatherCapsuleService service = CreatePlaceService();

        Task<WeatherSnapshot> refresh = service.RefreshAsync(cancellationToken: TestRuntime.Token);
        service.ResetSchedule(clearAutoLocation: true);
        gate.SetResult();
        await refresh;

        Assert.Null(service.CurrentPlace);
        Assert.Null(service.Current);
        Assert.False(File.Exists(_cachePath));
    }

    [Fact]
    public async Task Refresh_WhenWeatherRequestFails_UsesPlaceShortNameInErrorSnapshot()
    {
        LocationPlace place = WestLakePlace();
        _settings.LocationMode = WeatherLocationMode.Manual;
        _settings.ApplyManualPlace(place);
        _resolver.PlaceResult = WeatherLocationResolution.Resolved(CreatePlaceLocation(place));
        WeatherCapsuleService service = CreatePlaceService();
        _provider.Result = WeatherFetchResult.Failure(WeatherFailureKind.Network, "网络不可用。");

        WeatherSnapshot snapshot = await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        Assert.Equal("网络不可用。", snapshot.ErrorMessage);
        Assert.Equal("西湖区", snapshot.CityName);
    }

    [Fact]
    public void Constructor_RejectsMissingDependencies()
    {
        JsonFileCache<WeatherSnapshot> cache = CreateCache();
        WeatherLocationResolver resolver = CreateLocationResolver();

        Assert.Throws<ArgumentNullException>(
            () => new WeatherCapsuleService(null!, _provider, cache, (IRegionCatalogService)null!, resolver));
        Assert.Throws<ArgumentNullException>(
            () => new WeatherCapsuleService(_settings, null!, cache, _catalog, resolver));
        Assert.Throws<ArgumentNullException>(
            () => new WeatherCapsuleService(_settings, _provider, null!, _catalog, resolver));
        Assert.Throws<ArgumentNullException>(
            () => new WeatherCapsuleService(_settings, _provider, cache, (IRegionCatalogService)null!, resolver));
        Assert.Throws<ArgumentNullException>(
            () => new WeatherCapsuleService(_settings, _provider, cache, _catalog, null!));
    }

    [Fact]
    public void Constructor_WithPlaceResolver_RejectsMissingDependencies()
    {
        JsonFileCache<WeatherSnapshot> cache = CreateCache();
        WeatherLocationResolver resolver = CreateLocationResolver();

        Assert.Throws<ArgumentNullException>(
            () => new WeatherCapsuleService(null!, _provider, cache, (IAutoLocationService)null!, resolver));
        Assert.Throws<ArgumentNullException>(
            () => new WeatherCapsuleService(_settings, null!, cache, (IAutoLocationService)null!, resolver));
        Assert.Throws<ArgumentNullException>(
            () => new WeatherCapsuleService(_settings, _provider, null!, (IAutoLocationService)null!, resolver));
        Assert.Throws<ArgumentNullException>(
            () => new WeatherCapsuleService(_settings, _provider, cache, _autoLocation, null!));
    }

    /// <summary>构造一个带默认值的成功快照，时间戳由服务负责改写。</summary>
    private static WeatherSnapshot Snapshot(string city = "西湖区") => new()
    {
        Provider = WeatherProviderKind.OpenMeteo,
        CityName = city,
        TemperatureCelsius = 19.4,
        Condition = WeatherCondition.Cloudy,
        ConditionText = "阴",
        TodayHighCelsius = 23.1,
        TodayLowCelsius = 16.2,
    };

    /// <summary>构造西湖区的统一位置。</summary>
    private static LocationPlace WestLakePlace()
        => Assert.IsType<LocationPlace>(
            LocationPlace.TryCreateForMainland("330106", "浙江省 杭州市 西湖区", "西湖区", 30.25961, 120.13031));

    /// <summary>构造一套「其他地区」的统一位置。</summary>
    private static LocationPlace OtherRegionPlace()
        => Assert.IsType<LocationPlace>(
            LocationPlace.TryCreateForOtherRegion("日本 东京都 东京", "东京", 35.6895, 139.6917, "Asia/Tokyo"));

    /// <summary>为指定位置生成转换结果。</summary>
    private static WeatherLocation CreatePlaceLocation(LocationPlace place)
        => new(place.ShortName, place.Latitude, place.Longitude, place.TimeZone, WeatherProviderKind.OpenMeteo, place.ShortName);

    /// <summary>为指定区划生成转换结果。</summary>
    private static WeatherLocation CreateLocation(AdministrativeRegion region)
        => new(region.ShortName, 30.25961, 120.13031, "Asia/Shanghai", WeatherProviderKind.OpenMeteo, region.Province);

    /// <summary>构造一份自动定位缓存内容。</summary>
    private static AutoLocationCacheState CreateAutoLocationState(AdministrativeRegion region, DateTimeOffset resolvedAt)
        => new()
        {
            Ip = "203.0.113.10",
            RegionCode = region.Code,
            Province = region.Province,
            City = region.City,
            District = region.District,
            ResolvedAt = resolvedAt,
        };

    private JsonFileCache<WeatherSnapshot> CreateCache()
        => new(_cachePath, CapsulesJsonContext.Default.WeatherSnapshot);

    private JsonFileCache<AutoLocationCacheState> CreateAutoLocationCache()
        => new(_autoLocationCachePath, CapsulesJsonContext.Default.AutoLocationCacheState);

    /// <summary>构造第二层转换器，只使用内存缓存。</summary>
    private WeatherLocationResolver CreateLocationResolver()
        => new([_resolver], clock: _clock.Read);

    /// <summary>构造服务，装配两层定位所需的全部桩。</summary>
    private WeatherCapsuleService CreateService()
        => new(
            _settings,
            _provider,
            CreateCache(),
            _catalog,
            CreateLocationResolver(),
            _ipCity,
            CreateAutoLocationCache(),
            _clock.Read);

    /// <summary>构造消费独立自动定位服务的天气服务。</summary>
    private WeatherCapsuleService CreatePlaceService()
        => new(
            _settings,
            _provider,
            CreateCache(),
            _autoLocation,
            CreateLocationResolver(),
            _clock.Read);
}
