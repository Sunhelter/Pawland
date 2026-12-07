using System.Collections.Concurrent;
using Pawland.Core.Capsules;
using Pawland.Core.Location;
using Pawland.Core.Weather;

namespace Pawland.Tests;

/// <summary>
/// 自动定位服务的测试（ADR-0007）：状态流转、双向纠偏、6 小时缓存、单飞去重、
/// 调用方取消隔离与重置代际拦截，全部离线运行。
/// </summary>
public sealed class AutoLocationServiceTests : IDisposable
{
    private static readonly IpCityResult Hangzhou = new("203.0.113.10", "杭州", "浙江");

    private readonly string _directory;
    private readonly string _cachePath;
    private readonly FakeClock _clock = new();
    private readonly StubLocaleProvider _locale = new();
    private readonly StubIpCityLookup _mainlandLookup = new();
    private readonly MainlandRegionCatalog _catalog = new();
    private readonly StubGlobalIpLocationLookup _primary = new();
    private readonly StubGlobalIpLocationLookup _fallback = new();

    public AutoLocationServiceTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "PawlandTests", Guid.NewGuid().ToString("N"));
        _cachePath = Path.Combine(_directory, "autolocation.json");

        _mainlandLookup.Result = Hangzhou;
        _primary.Result = TokyoPlace();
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
    public void NewService_IsIdleWithoutPlace()
    {
        AutoLocationService service = CreateService();

        Assert.Equal(LocationProbeState.Idle, service.State);
        Assert.Null(service.Current);
        Assert.Null(service.ResolvedAt);
    }

    [Fact]
    public async Task EnsureLocated_WhenRegionIsMainland_MatchesBuiltInCatalog()
    {
        AutoLocationService service = CreateService();

        LocationPlace place = Assert.IsType<LocationPlace>(await service.EnsureLocatedAsync(cancellationToken: TestRuntime.Token));

        Assert.Equal("330102", place.RegionCode);
        Assert.Equal("浙江省 杭州市 上城区", place.FullName);
        Assert.Equal("上城区", place.ShortName);
        Assert.True(place.IsMainlandChina);
        Assert.Equal(LocationPlace.MainlandTimeZone, place.TimeZone);
        Assert.Equal(LocationProbeState.Resolved, service.State);
        Assert.Equal(_clock.Now, service.ResolvedAt);
        Assert.Equal(0, _primary.CallCount);
        Assert.Equal(0, _fallback.CallCount);
    }

    [Fact]
    public async Task EnsureLocated_WhenMainlandCityIsOutsideCatalog_FallsBackToOtherRegion()
    {
        _mainlandLookup.Result = new IpCityResult("203.0.113.11", "东京", "东京");
        AutoLocationService service = CreateService();

        LocationPlace place = Assert.IsType<LocationPlace>(await service.EnsureLocatedAsync(cancellationToken: TestRuntime.Token));

        Assert.Equal("东京", place.ShortName);
        Assert.False(place.IsMainlandChina);
        Assert.Equal(1, _mainlandLookup.CallCount);
        Assert.Equal(1, _primary.CallCount);
    }

    [Fact]
    public async Task EnsureLocated_WhenMainlandLookupFails_UsesPrimaryThenFallback()
    {
        _mainlandLookup.Result = null;
        _primary.Result = null;
        _fallback.Result = BerlinPlace();
        AutoLocationService service = CreateService();

        LocationPlace place = Assert.IsType<LocationPlace>(await service.EnsureLocatedAsync(cancellationToken: TestRuntime.Token));

        Assert.Equal("柏林", place.ShortName);
        Assert.Equal(1, _primary.CallCount);
        Assert.Equal(1, _fallback.CallCount);
    }

    [Fact]
    public async Task EnsureLocated_WhenRegionIsNotMainland_SkipsMainlandLookup()
    {
        _locale.RegionFormat = "US";
        AutoLocationService service = CreateService();

        LocationPlace place = Assert.IsType<LocationPlace>(await service.EnsureLocatedAsync(cancellationToken: TestRuntime.Token));

        Assert.Equal("东京", place.ShortName);
        Assert.Equal(0, _mainlandLookup.CallCount);
        Assert.Equal(1, _primary.CallCount);
    }

    [Fact]
    public async Task EnsureLocated_WhenPrimaryIdentifiesMainland_RefinesWithCatalog()
    {
        _locale.RegionFormat = "US";
        _primary.Result = MainlandCoordinatePlace();
        AutoLocationService service = CreateService();

        LocationPlace place = Assert.IsType<LocationPlace>(await service.EnsureLocatedAsync(cancellationToken: TestRuntime.Token));

        Assert.True(place.IsMainlandChina);
        Assert.Equal("330102", place.RegionCode);
        Assert.Equal("浙江省 杭州市 上城区", place.FullName);
        Assert.Equal(1, _mainlandLookup.CallCount);
    }

    [Fact]
    public async Task EnsureLocated_WhenRefineFails_KeepsPrimaryPlace()
    {
        _locale.RegionFormat = "US";
        _primary.Result = MainlandCoordinatePlace();
        _mainlandLookup.Result = null;
        AutoLocationService service = CreateService();

        LocationPlace place = Assert.IsType<LocationPlace>(await service.EnsureLocatedAsync(cancellationToken: TestRuntime.Token));

        Assert.True(place.IsMainlandChina);
        Assert.Empty(place.RegionCode);
        Assert.Equal("浙江省 杭州市", place.FullName);
        Assert.Equal(LocationPlace.CreateCoordinateKey(120.16142, 30.29365), place.LocationKey);
    }

    [Fact]
    public async Task EnsureLocated_WhenMainlandLookupThrows_FallsBackToOtherRegion()
    {
        _mainlandLookup.Exception = new HttpRequestException("模拟解析失败。");
        AutoLocationService service = CreateService();

        LocationPlace place = Assert.IsType<LocationPlace>(await service.EnsureLocatedAsync(cancellationToken: TestRuntime.Token));

        Assert.Equal("东京", place.ShortName);
        Assert.Equal(LocationProbeState.Resolved, service.State);
        Assert.Equal(1, _primary.CallCount);
    }

    [Fact]
    public async Task EnsureLocated_WhenPrimaryThrows_UsesFallback()
    {
        _mainlandLookup.Result = null;
        _primary.Exception = new HttpRequestException("模拟解析失败。");
        _fallback.Result = BerlinPlace();
        AutoLocationService service = CreateService();

        LocationPlace place = Assert.IsType<LocationPlace>(await service.EnsureLocatedAsync(cancellationToken: TestRuntime.Token));

        Assert.Equal("柏林", place.ShortName);
        Assert.Equal(1, _fallback.CallCount);
    }

    [Fact]
    public async Task EnsureLocated_WhenRefineThrows_KeepsPrimaryPlace()
    {
        _locale.RegionFormat = "US";
        _primary.Result = MainlandCoordinatePlace();
        _mainlandLookup.Exception = new InvalidOperationException("模拟字典读取失败。");
        AutoLocationService service = CreateService();

        LocationPlace place = Assert.IsType<LocationPlace>(await service.EnsureLocatedAsync(cancellationToken: TestRuntime.Token));

        Assert.True(place.IsMainlandChina);
        Assert.Empty(place.RegionCode);
        Assert.Equal("浙江省 杭州市", place.FullName);
        Assert.Equal(LocationProbeState.Resolved, service.State);
    }

    [Fact]
    public async Task EnsureLocated_WhenAllSourcesFail_ReportsFailed()
    {
        _mainlandLookup.Result = null;
        _primary.Result = null;
        _fallback.Result = null;
        AutoLocationService service = CreateService();

        LocationPlace? place = await service.EnsureLocatedAsync(cancellationToken: TestRuntime.Token);

        Assert.Null(place);
        Assert.Null(service.Current);
        Assert.Equal(LocationProbeState.Failed, service.State);
    }

    [Fact]
    public async Task EnsureLocated_RaisesLocatingThenResolved()
    {
        AutoLocationService service = CreateService();
        var states = new ConcurrentQueue<LocationProbeState>();
        service.StateChanged += (_, _) => states.Enqueue(service.State);

        await service.EnsureLocatedAsync(cancellationToken: TestRuntime.Token);

        Assert.Equal(new[] { LocationProbeState.Locating, LocationProbeState.Resolved }, states.ToArray());
    }
    [Fact]
    public async Task EnsureLocated_WhenAllSourcesFail_RaisesLocatingThenFailed()
    {
        _mainlandLookup.Result = null;
        _primary.Result = null;
        _fallback.Result = null;
        AutoLocationService service = CreateService();
        var states = new ConcurrentQueue<LocationProbeState>();
        service.StateChanged += (_, _) => states.Enqueue(service.State);

        await service.EnsureLocatedAsync(cancellationToken: TestRuntime.Token);

        Assert.Equal(new[] { LocationProbeState.Locating, LocationProbeState.Failed }, states.ToArray());
    }

    [Fact]
    public async Task EnsureLocated_WhenCacheIsFresh_ReusesResultWithoutProbing()
    {
        AutoLocationService first = CreateService();
        await first.EnsureLocatedAsync(cancellationToken: TestRuntime.Token);
        Assert.True(File.Exists(_cachePath));

        _clock.Advance(TimeSpan.FromHours(1));
        int mainlandCallsBefore = _mainlandLookup.CallCount;
        int primaryCallsBefore = _primary.CallCount;

        AutoLocationService restarted = CreateService();
        LocationPlace place = Assert.IsType<LocationPlace>(await restarted.EnsureLocatedAsync(cancellationToken: TestRuntime.Token));

        Assert.Equal("330102", place.RegionCode);
        Assert.Equal(LocationProbeState.Resolved, restarted.State);
        Assert.Equal(_clock.Now.AddHours(-1), restarted.ResolvedAt);
        Assert.Equal(mainlandCallsBefore, _mainlandLookup.CallCount);
        Assert.Equal(primaryCallsBefore, _primary.CallCount);
    }

    [Fact]
    public async Task EnsureLocated_WhenCacheIsExpired_Reprobes()
    {
        AutoLocationService first = CreateService();
        await first.EnsureLocatedAsync(cancellationToken: TestRuntime.Token);

        _clock.Advance(TimeSpan.FromHours(7));
        _mainlandLookup.Result = new IpCityResult("203.0.113.12", "东莞", "广东");

        AutoLocationService restarted = CreateService();
        LocationPlace place = Assert.IsType<LocationPlace>(await restarted.EnsureLocatedAsync(cancellationToken: TestRuntime.Token));

        Assert.Equal("441900", place.RegionCode);
        Assert.Equal(_clock.Now, restarted.ResolvedAt);
        Assert.Equal(2, _mainlandLookup.CallCount);
    }

    [Fact]
    public async Task EnsureLocated_WhenCachedTimestampIsInFuture_TreatsAsExpired()
    {
        CreateCache().Save(new LocationCacheState { Place = WestLakePlace(), ResolvedAt = _clock.Now.AddHours(1) });

        AutoLocationService service = CreateService();
        await service.EnsureLocatedAsync(cancellationToken: TestRuntime.Token);

        Assert.Equal(_clock.Now, service.ResolvedAt);
        Assert.Equal(1, _mainlandLookup.CallCount);
    }

    [Fact]
    public async Task EnsureLocated_WithForce_ReprobesEvenWhenFresh()
    {
        AutoLocationService service = CreateService();
        await service.EnsureLocatedAsync(cancellationToken: TestRuntime.Token);

        await service.EnsureLocatedAsync(force: true, cancellationToken: TestRuntime.Token);

        Assert.Equal(2, _mainlandLookup.CallCount);
    }

    [Fact]
    public async Task EnsureLocated_ConcurrentCalls_ShareSingleProbe()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _mainlandLookup.Result = null;
        _primary.Gate = gate;
        AutoLocationService service = CreateService();

        Task<LocationPlace?> first = service.EnsureLocatedAsync(cancellationToken: TestRuntime.Token);
        Task<LocationPlace?> second = service.EnsureLocatedAsync(cancellationToken: TestRuntime.Token);
        gate.SetResult();

        LocationPlace? left = await first;
        LocationPlace? right = await second;

        Assert.Same(left, right);
        Assert.NotNull(left);
        Assert.Equal(1, _mainlandLookup.CallCount);
        Assert.Equal(1, _primary.CallCount);
    }

    [Fact]
    public async Task EnsureLocated_WhenOneCallerCancels_OtherStillResolves()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _mainlandLookup.Result = null;
        _primary.Gate = gate;
        AutoLocationService service = CreateService();

        using var source = new CancellationTokenSource();
        Task<LocationPlace?> cancelled = service.EnsureLocatedAsync(cancellationToken: source.Token);
        Task<LocationPlace?> surviving = service.EnsureLocatedAsync(cancellationToken: TestRuntime.Token);

        await source.CancelAsync();
        gate.SetResult();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        LocationPlace? place = await surviving;

        Assert.NotNull(place);
        Assert.Equal("东京", place.ShortName);
        Assert.Equal(LocationProbeState.Resolved, service.State);
    }

    [Fact]
    public async Task Reset_WhileProbing_DiscardsResultAndCache()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _mainlandLookup.Result = null;
        _primary.Gate = gate;
        AutoLocationService service = CreateService();

        Task<LocationPlace?> pending = service.EnsureLocatedAsync(cancellationToken: TestRuntime.Token);
        service.Reset();
        gate.SetResult();

        Assert.Null(await pending);
        Assert.Null(service.Current);
        Assert.Null(service.ResolvedAt);
        Assert.Equal(LocationProbeState.Idle, service.State);
        Assert.False(File.Exists(_cachePath));
    }

    [Fact]
    public async Task Reset_ClearsResolvedPlaceAndCacheFile()
    {
        AutoLocationService service = CreateService();
        await service.EnsureLocatedAsync(cancellationToken: TestRuntime.Token);
        Assert.True(File.Exists(_cachePath));

        service.Reset();

        Assert.Equal(LocationProbeState.Idle, service.State);
        Assert.Null(service.Current);
        Assert.False(File.Exists(_cachePath));
    }

    [Fact]
    public async Task EnsureLocated_AfterReset_RunsNewProbe()
    {
        AutoLocationService service = CreateService();
        await service.EnsureLocatedAsync(cancellationToken: TestRuntime.Token);

        service.Reset();
        _mainlandLookup.Result = new IpCityResult("203.0.113.13", "东莞", "广东");
        LocationPlace place = Assert.IsType<LocationPlace>(await service.EnsureLocatedAsync(cancellationToken: TestRuntime.Token));

        Assert.Equal("441900", place.RegionCode);
        Assert.Equal(2, _mainlandLookup.CallCount);
    }

    /// <summary>构造被测服务。</summary>
    /// <returns>自动定位服务，固定使用临时目录中的缓存与可推进时钟。</returns>
    private AutoLocationService CreateService()
        => new(_locale, _mainlandLookup, _catalog, _primary, _fallback, CreateCache(), _clock.Read);

    /// <summary>构造定位缓存。</summary>
    /// <returns>临时目录中的缓存。</returns>
    private JsonFileCache<LocationCacheState> CreateCache()
        => new(_cachePath, LocationJsonContext.Default.LocationCacheState);

    /// <summary>构造浙江省杭州市西湖区的内置位置。</summary>
    /// <returns>位置。</returns>
    private static LocationPlace WestLakePlace()
        => Assert.IsType<LocationPlace>(
            LocationPlace.TryCreateForMainland("330106", "浙江省 杭州市 西湖区", "西湖区", 30.26153, 120.12563));

    /// <summary>构造「其他地区」的东京位置。</summary>
    /// <returns>位置。</returns>
    private static LocationPlace TokyoPlace()
        => Assert.IsType<LocationPlace>(
            LocationPlace.TryCreateForOtherRegion("日本 东京都 东京", "东京", 35.6895, 139.69171, "Asia/Tokyo"));

    /// <summary>构造「其他地区」的柏林位置。</summary>
    /// <returns>位置。</returns>
    private static LocationPlace BerlinPlace()
        => Assert.IsType<LocationPlace>(
            LocationPlace.TryCreateForOtherRegion("德国 柏林州 柏林", "柏林", 52.52, 13.405, "Europe/Berlin"));

    /// <summary>构造已确认属于中国大陆但没有区划代码的位置，模拟其他地区接口的识别结果。</summary>
    /// <returns>位置。</returns>
    private static LocationPlace MainlandCoordinatePlace()
        => Assert.IsType<LocationPlace>(
            LocationPlace.TryCreateForUnresolvedMainland("浙江省 杭州市", "杭州市", 30.29365, 120.16142));
}
