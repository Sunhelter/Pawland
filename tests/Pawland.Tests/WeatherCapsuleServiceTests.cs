using Pawland.Core.Capsules;
using Pawland.Core.Location;
using Pawland.Core.Settings;
using Pawland.Core.Weather;

namespace Pawland.Tests;

/// <summary>
/// 天气调度服务的测试：刷新节奏、位置解析、成功写缓存、失败降级与退避（ADR-0007）。
/// </summary>
public sealed class WeatherCapsuleServiceTests : IDisposable
{
    private readonly string _directory;
    private readonly string _cachePath;
    private readonly FakeClock _clock = new();
    private readonly StubWeatherProvider _provider = new();
    private readonly StubWeatherLocationResolver _resolver = new();
    private readonly CurrentPlaceService _places;
    private readonly WeatherSettings _settings = new() { RefreshIntervalMinutes = 30 };

    public WeatherCapsuleServiceTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "PawlandTests", Guid.NewGuid().ToString("N"));
        _cachePath = Path.Combine(_directory, "weather.json");

        LocationPlace place = WestLakePlace();

        // 当前城市默认由自动定位确定为西湖区，测试按需替换或清空。
        _places = new CurrentPlaceService(place, PlaceOrigin.Auto, _clock.Now, clock: _clock.Read);
        _resolver.PlaceResult = WeatherLocationResolution.Resolved(CreatePlaceLocation(place));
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
    public async Task Refresh_FillsSnapshotCityNameWithShortName()
    {
        WeatherCapsuleService service = CreateService();
        _provider.Result = WeatherFetchResult.Success(Snapshot(string.Empty));

        WeatherSnapshot snapshot = await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        // 灵动岛与悬停提示只展示位置的末级简短展示名。
        Assert.Equal("西湖区", snapshot.CityName);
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
    public void RestoreFromCache_PreservesFreshFlagAndKeepsRefreshDue()
    {
        DateTimeOffset cachedAt = _clock.Now.AddMinutes(-5);
        CreateCache().Save(new WeatherSnapshot
        {
            CityName = "西湖区",
            TemperatureCelsius = 18.0,
            FetchedAt = cachedAt,
            IsStale = true,
            ErrorMessage = "旧错误",
        });
        WeatherCapsuleService service = CreateService();

        service.RestoreFromCache();

        WeatherSnapshot current = Assert.IsType<WeatherSnapshot>(service.Current);
        Assert.False(current.IsStale);
        Assert.Null(current.ErrorMessage);
        Assert.Equal(cachedAt, current.FetchedAt);
        Assert.False(current.IsExpiredAt(_clock.Now));
        Assert.True(current.IsExpiredAt(_clock.Now.AddHours(2).AddSeconds(1)));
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
    public async Task Refresh_UsesCurrentCityCoordinates()
    {
        LocationPlace place = WestLakePlace();
        var places = new CurrentPlaceService(place, PlaceOrigin.Manual, _clock.Now, clock: _clock.Read);
        WeatherCapsuleService service = CreateService(places);
        _provider.Result = WeatherFetchResult.Success(Snapshot("临时名称"));

        WeatherSnapshot snapshot = await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        // 灵动岛与悬停提示只展示统一位置模型的末级简短展示名。
        Assert.Equal("西湖区", snapshot.CityName);

        WeatherLocation location = Assert.IsType<WeatherLocation>(_provider.LastLocation);
        Assert.Equal(place.Latitude, location.Latitude, 6);
        Assert.Equal(place.Longitude, location.Longitude, 6);
        Assert.Equal(place.LocationKey, Assert.IsType<LocationPlace>(service.CurrentPlace).LocationKey);
    }

    [Fact]
    public async Task Refresh_WithCityInOtherRegion_UsesPlaceTimeZone()
    {
        LocationPlace place = OtherRegionPlace();
        var places = new CurrentPlaceService(place, PlaceOrigin.Manual, _clock.Now, clock: _clock.Read);
        _resolver.PlaceResult = WeatherLocationResolution.Resolved(CreatePlaceLocation(place));
        WeatherCapsuleService service = CreateService(places);
        _provider.Result = WeatherFetchResult.Success(Snapshot(string.Empty));

        WeatherSnapshot snapshot = await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        Assert.Equal("东京", snapshot.CityName);
        Assert.False(Assert.IsType<LocationPlace>(service.CurrentPlace).IsMainlandChina);
        Assert.Equal("Asia/Tokyo", Assert.IsType<WeatherLocation>(_provider.LastLocation).TimeZone);
    }

    [Fact]
    public async Task Refresh_AfterCityReplacedByManualSelection_UsesNewCity()
    {
        LocationPlace tokyo = OtherRegionPlace();
        WeatherCapsuleService service = CreateService();
        _provider.Result = WeatherFetchResult.Success(Snapshot());
        await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        // 自动探测确定的城市被手动选择覆盖后，刷新直接使用新的城市，无需再走定位。
        _places.ApplyManual(tokyo);
        _resolver.PlaceResult = WeatherLocationResolution.Resolved(CreatePlaceLocation(tokyo));
        _provider.Result = WeatherFetchResult.Success(Snapshot("东京"));

        WeatherSnapshot snapshot = await service.RefreshAsync(force: true, cancellationToken: TestRuntime.Token);

        Assert.Equal("东京", snapshot.CityName);
        Assert.Equal(tokyo.LocationKey, Assert.IsType<LocationPlace>(service.CurrentPlace).LocationKey);
        Assert.Equal(PlaceOrigin.Manual, _places.Origin);
    }

    [Fact]
    public async Task Refresh_WhenReverseLookupHasNoMatch_StillFetchesWeather()
    {
        _provider.Kind = WeatherProviderKind.QWeather;
        _resolver.Kind = WeatherProviderKind.QWeather;
        LocationPlace place = OtherRegionPlace();
        _places.ApplyManual(place);
        _resolver.PlaceResult = WeatherLocationResolution.CoordinateFallback(CreatePlaceLocation(place));
        WeatherCapsuleService service = CreateService();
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
        _resolver.PlaceResult = WeatherLocationResolution.Failed(
            "和风天气访问被拒绝，请检查 API Key 是否有效且与专属 Host 匹配。");
        WeatherCapsuleService service = CreateService();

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
        _resolver.PlaceResult = WeatherLocationResolution.Failed(
            "和风天气本月请求次数已达上限，已停止自动刷新；可下月恢复，或改用 Open-Meteo。");
        WeatherCapsuleService service = CreateService();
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
    public async Task Refresh_WhenNoCityDetermined_ReturnsErrorWithoutProvider()
    {
        var places = new CurrentPlaceService(null, PlaceOrigin.None, null, clock: _clock.Read);
        WeatherCapsuleService service = CreateService(places);

        WeatherSnapshot snapshot = await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        Assert.Contains("位置", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.Equal(0, _provider.CallCount);
        Assert.Equal(0, _resolver.CallCount);
    }

    [Fact]
    public async Task Refresh_WhenCityChangesDuringReverseLookup_StoresLatestSnapshot()
    {
        _provider.Kind = WeatherProviderKind.QWeather;
        _resolver.Kind = WeatherProviderKind.QWeather;
        LocationPlace tokyo = OtherRegionPlace();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _resolver.Gate = gate;
        WeatherCapsuleService service = CreateService();
        _provider.Result = WeatherFetchResult.Success(Snapshot());

        Task<WeatherSnapshot> refresh = service.RefreshAsync(cancellationToken: TestRuntime.Token);

        // 转换途中用户换了城市：本轮结果属于旧城市，照常返回但不再回写快照。
        _places.ApplyManual(tokyo);
        gate.SetResult();
        WeatherSnapshot snapshot = await refresh;

        Assert.False(snapshot.IsStale);
        Assert.Equal(tokyo.LocationKey, Assert.IsType<LocationPlace>(service.CurrentPlace).LocationKey);
        Assert.Null(service.Current);
    }

    [Fact]
    public async Task Refresh_WhenCityChangesDuringRequest_RunsSeparateRequestAndDropsOldResult()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _resolver.ResolveFromInput = true;
        _provider.Gate = gate;
        _provider.ResultFactory = location => WeatherFetchResult.Success(Snapshot(location.Name));
        WeatherCapsuleService service = CreateService();

        // 第一轮按西湖区发出请求，尚未返回。
        Task<WeatherSnapshot> first = service.RefreshAsync(cancellationToken: TestRuntime.Token);

        // 请求在途时换城市：新一轮单独发起，不并入旧城市的在途任务。
        LocationPlace tokyo = OtherRegionPlace();
        _places.ApplyManual(tokyo);
        Task<WeatherSnapshot> second = service.RefreshAsync(force: true, cancellationToken: TestRuntime.Token);

        gate.SetResult();
        await first;
        WeatherSnapshot snapshot = await second;

        Assert.Equal(2, _provider.CallCount);
        Assert.Equal("东京", snapshot.CityName);

        // 旧城市的结果不回写：当前快照必须属于新城市。
        Assert.Equal("东京", Assert.IsType<WeatherSnapshot>(service.Current).CityName);
        Assert.Equal(tokyo.LocationKey, Assert.IsType<LocationPlace>(service.CurrentPlace).LocationKey);
    }

    [Fact]
    public async Task Refresh_WhenWeatherRequestFails_UsesPlaceShortNameInErrorSnapshot()
    {
        WeatherCapsuleService service = CreateService();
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
            () => new WeatherCapsuleService(null!, _provider, cache, _places, resolver));
        Assert.Throws<ArgumentNullException>(
            () => new WeatherCapsuleService(_settings, null!, cache, _places, resolver));
        Assert.Throws<ArgumentNullException>(
            () => new WeatherCapsuleService(_settings, _provider, null!, _places, resolver));
        Assert.Throws<ArgumentNullException>(
            () => new WeatherCapsuleService(_settings, _provider, cache, (ICurrentPlaceService)null!, resolver));
        Assert.Throws<ArgumentNullException>(
            () => new WeatherCapsuleService(_settings, _provider, cache, _places, null!));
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

    private JsonFileCache<WeatherSnapshot> CreateCache()
        => new(_cachePath, CapsulesJsonContext.Default.WeatherSnapshot);

    /// <summary>构造第二层转换器，只使用内存缓存。</summary>
    private WeatherLocationResolver CreateLocationResolver()
        => new([_resolver], clock: _clock.Read);

    /// <summary>构造天气服务，装配当前城市、位置转换与数据源桩。</summary>
    /// <param name="places">本次使用的当前城市真源；不传时使用测试夹具中的西湖区。</param>
    private WeatherCapsuleService CreateService(ICurrentPlaceService? places = null)
        => new(
            _settings,
            _provider,
            CreateCache(),
            places ?? _places,
            CreateLocationResolver(),
            _clock.Read);
}
