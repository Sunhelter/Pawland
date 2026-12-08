using System.Collections.Concurrent;
using Pawland.Core.Capsules;
using Pawland.Core.Location;
using Pawland.Core.Weather;

namespace Pawland.Tests;

/// <summary>
/// 自动定位服务的测试（ADR-0007）：按当前城市所在地区选择探测方向、双向纠偏、有效期复用、
/// 单飞去重、调用方取消隔离与重置，全部离线运行。
/// </summary>
public sealed class AutoLocationServiceTests
{
    private static readonly IpCityResult Hangzhou = new("203.0.113.10", "杭州", "浙江");

    private readonly FakeClock _clock = new();
    private readonly StubLocaleProvider _locale = new();
    private readonly StubIpCityLookup _mainlandLookup = new();
    private readonly MainlandRegionCatalog _catalog = new();
    private readonly StubGlobalIpLocationLookup _primary = new();
    private readonly StubGlobalIpLocationLookup _fallback = new();

    public AutoLocationServiceTests()
    {
        _mainlandLookup.Result = Hangzhou;
        _primary.Result = TokyoPlace();
    }

    [Fact]
    public void NewService_IsIdleWithoutCity()
    {
        CurrentPlaceService places = CreatePlaces();
        AutoLocationService service = CreateService(places);

        Assert.Equal(LocationProbeState.Idle, service.State);
        Assert.Null(places.Current);
        Assert.Equal(PlaceOrigin.None, places.Origin);
    }

    [Fact]
    public async Task EnsureLocated_WhenNoCityAndRegionIsMainland_MatchesBuiltInCatalog()
    {
        AutoLocationService service = CreateService(CreatePlaces());

        LocationPlace place = Assert.IsType<LocationPlace>(await service.EnsureLocatedAsync(cancellationToken: TestRuntime.Token));

        Assert.Equal("330102", place.RegionCode);
        Assert.Equal("浙江省 杭州市 上城区", place.FullName);
        Assert.Equal("上城区", place.ShortName);
        Assert.True(place.IsMainlandChina);
        Assert.Equal(LocationPlace.MainlandTimeZone, place.TimeZone);
        Assert.Equal(LocationProbeState.Resolved, service.State);
        Assert.Equal(0, _primary.CallCount);
        Assert.Equal(0, _fallback.CallCount);
    }

    [Fact]
    public async Task EnsureLocated_WhenNoCityAndRegionIsNotMainland_SkipsMainlandLookup()
    {
        _locale.RegionFormat = "US";
        AutoLocationService service = CreateService(CreatePlaces());

        LocationPlace place = Assert.IsType<LocationPlace>(await service.EnsureLocatedAsync(cancellationToken: TestRuntime.Token));

        Assert.Equal("东京", place.ShortName);
        Assert.Equal(0, _mainlandLookup.CallCount);
        Assert.Equal(1, _primary.CallCount);
    }

    [Fact]
    public async Task EnsureLocated_WhenCityIsMainland_ProbesMainlandFirstEvenIfRegionIsNotCN()
    {
        // 城市已经是杭州：即使系统区域格式是香港，也应当先查中国大陆出口归属地。
        _locale.RegionFormat = "HK";
        CurrentPlaceService places = CreatePlaces(WestLakePlace(), PlaceOrigin.Manual);
        AutoLocationService service = CreateService(places);
        _mainlandLookup.Result = new IpCityResult("203.0.113.20", "杭州", "浙江");

        LocationPlace place = Assert.IsType<LocationPlace>(await service.EnsureLocatedAsync(cancellationToken: TestRuntime.Token));

        Assert.Equal("330102", place.RegionCode);
        Assert.Equal(1, _mainlandLookup.CallCount);
        Assert.Equal(0, _primary.CallCount);
    }

    [Fact]
    public async Task EnsureLocated_WhenCityIsOtherRegion_ProbesOtherRegionFirstEvenIfRegionIsCN()
    {
        // 城市已经是东京：即使系统区域格式是中国大陆，也应当先查其他地区接口。
        CurrentPlaceService places = CreatePlaces(TokyoPlace(), PlaceOrigin.Manual);
        AutoLocationService service = CreateService(places);

        LocationPlace place = Assert.IsType<LocationPlace>(await service.EnsureLocatedAsync(cancellationToken: TestRuntime.Token));

        Assert.Equal("东京", place.ShortName);
        Assert.Equal(0, _mainlandLookup.CallCount);
        Assert.Equal(1, _primary.CallCount);
    }

    [Fact]
    public async Task EnsureLocated_WhenMainlandCityIsOutsideCatalog_FallsBackToOtherRegion()
    {
        _mainlandLookup.Result = new IpCityResult("203.0.113.11", "东京", "东京");
        AutoLocationService service = CreateService(CreatePlaces());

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
        AutoLocationService service = CreateService(CreatePlaces());

        LocationPlace place = Assert.IsType<LocationPlace>(await service.EnsureLocatedAsync(cancellationToken: TestRuntime.Token));

        Assert.Equal("柏林", place.ShortName);
        Assert.Equal(1, _primary.CallCount);
        Assert.Equal(1, _fallback.CallCount);
    }

    [Fact]
    public async Task EnsureLocated_WhenPrimaryIdentifiesMainland_RefinesWithCatalog()
    {
        _locale.RegionFormat = "US";
        _primary.Result = MainlandCoordinatePlace();
        AutoLocationService service = CreateService(CreatePlaces());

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
        AutoLocationService service = CreateService(CreatePlaces());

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
        AutoLocationService service = CreateService(CreatePlaces());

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
        AutoLocationService service = CreateService(CreatePlaces());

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
        AutoLocationService service = CreateService(CreatePlaces());

        LocationPlace place = Assert.IsType<LocationPlace>(await service.EnsureLocatedAsync(cancellationToken: TestRuntime.Token));

        Assert.True(place.IsMainlandChina);
        Assert.Empty(place.RegionCode);
        Assert.Equal("浙江省 杭州市", place.FullName);
        Assert.Equal(LocationProbeState.Resolved, service.State);
    }

    [Fact]
    public async Task EnsureLocated_WhenAllSourcesFail_ReportsFailedAndKeepsCity()
    {
        CurrentPlaceService places = CreatePlaces(WestLakePlace(), PlaceOrigin.Manual);
        AutoLocationService service = CreateService(places);
        _mainlandLookup.Result = null;
        _primary.Result = null;
        _fallback.Result = null;

        LocationPlace? place = await service.EnsureLocatedAsync(force: true, cancellationToken: TestRuntime.Token);

        Assert.Null(place);
        Assert.Equal(LocationProbeState.Failed, service.State);

        // 探测失败不影响已确定的城市：设置页与天气继续用它，直到下次探测成功。
        Assert.Equal("西湖区", Assert.IsType<LocationPlace>(places.Current).ShortName);
        Assert.Equal(PlaceOrigin.Manual, places.Origin);
    }

    [Fact]
    public async Task EnsureLocated_RaisesLocatingThenResolvedAndWritesCity()
    {
        CurrentPlaceService places = CreatePlaces();
        AutoLocationService service = CreateService(places);
        var states = new ConcurrentQueue<LocationProbeState>();
        service.StateChanged += (_, _) => states.Enqueue(service.State);

        LocationPlace place = Assert.IsType<LocationPlace>(await service.EnsureLocatedAsync(cancellationToken: TestRuntime.Token));

        Assert.Equal(new[] { LocationProbeState.Locating, LocationProbeState.Resolved }, states.ToArray());
        Assert.Equal(place.LocationKey, Assert.IsType<LocationPlace>(places.Current).LocationKey);
        Assert.Equal(PlaceOrigin.Auto, places.Origin);
        Assert.Equal(_clock.Now, places.ResolvedAt);
    }

    [Fact]
    public async Task EnsureLocated_WhenAllSourcesFail_RaisesLocatingThenFailed()
    {
        _mainlandLookup.Result = null;
        _primary.Result = null;
        _fallback.Result = null;
        AutoLocationService service = CreateService(CreatePlaces());
        var states = new ConcurrentQueue<LocationProbeState>();
        service.StateChanged += (_, _) => states.Enqueue(service.State);

        await service.EnsureLocatedAsync(cancellationToken: TestRuntime.Token);

        Assert.Equal(new[] { LocationProbeState.Locating, LocationProbeState.Failed }, states.ToArray());
    }

    [Fact]
    public async Task EnsureLocated_WhenAutoResultIsFresh_ReusesCityWithoutProbing()
    {
        CurrentPlaceService places = CreatePlaces(WestLakePlace(), PlaceOrigin.Auto);
        AutoLocationService service = CreateService(places);

        LocationPlace place = Assert.IsType<LocationPlace>(await service.EnsureLocatedAsync(cancellationToken: TestRuntime.Token));

        Assert.Equal("西湖区", place.ShortName);
        Assert.Equal(0, _mainlandLookup.CallCount);
        Assert.Equal(0, _primary.CallCount);

        // 复用结果时状态同样是已定位。
        Assert.Equal(LocationProbeState.Resolved, service.State);
    }

    [Fact]
    public void NewService_WithFreshAutoResult_StartsResolved()
    {
        // 有未过期结果时状态直接是已定位。
        AutoLocationService service = CreateService(CreatePlaces(WestLakePlace(), PlaceOrigin.Auto));

        Assert.Equal(LocationProbeState.Resolved, service.State);
    }

    [Fact]
    public void NewService_WithExpiredAutoResult_StartsIdle()
    {
        CurrentPlaceService places = CreatePlaces(WestLakePlace(), PlaceOrigin.Auto, _clock.Now.AddHours(-7));
        AutoLocationService service = CreateService(places);

        Assert.Equal(LocationProbeState.Idle, service.State);
    }

    [Fact]
    public async Task EnsureLocated_WritesCityBeforeRaisingResolved()
    {
        CurrentPlaceService places = CreatePlaces();
        AutoLocationService service = CreateService(places);
        LocationPlace? seen = null;
        service.StateChanged += (_, _) =>
        {
            if (service.State == LocationProbeState.Resolved)
            {
                seen = places.Current;
            }
        };

        await service.EnsureLocatedAsync(cancellationToken: TestRuntime.Token);

        // 事件里读到的必须已经是新城市。
        Assert.Equal("330102", Assert.IsType<LocationPlace>(seen).RegionCode);
    }

    [Fact]
    public async Task EnsureLocated_WhenAutoResultIsExpired_ReprobesInSameDirection()
    {
        // 上次定位结果是大陆城市：即使系统区域格式是香港，过期重测仍走中国大陆出口归属地。
        _locale.RegionFormat = "HK";
        CurrentPlaceService places = CreatePlaces(WestLakePlace(), PlaceOrigin.Auto, _clock.Now.AddHours(-7));
        AutoLocationService service = CreateService(places);

        LocationPlace place = Assert.IsType<LocationPlace>(await service.EnsureLocatedAsync(cancellationToken: TestRuntime.Token));

        Assert.Equal("330102", place.RegionCode);
        Assert.Equal(1, _mainlandLookup.CallCount);
        Assert.Equal(0, _primary.CallCount);
        Assert.Equal(_clock.Now, places.ResolvedAt);
    }

    [Fact]
    public async Task EnsureLocated_WhenCityWasChosenManually_AlwaysProbes()
    {
        // 手动选择的城市不属于自动定位结果：切回自动定位时需要按它所在地区探测一次。
        CurrentPlaceService places = CreatePlaces(WestLakePlace(), PlaceOrigin.Manual);
        AutoLocationService service = CreateService(places);

        await service.EnsureLocatedAsync(cancellationToken: TestRuntime.Token);

        Assert.Equal(1, _mainlandLookup.CallCount);
        Assert.Equal(PlaceOrigin.Auto, places.Origin);
    }

    [Fact]
    public async Task EnsureLocated_WithForce_ReprobesEvenWhenFresh()
    {
        CurrentPlaceService places = CreatePlaces(WestLakePlace(), PlaceOrigin.Auto);
        AutoLocationService service = CreateService(places);

        await service.EnsureLocatedAsync(force: true, cancellationToken: TestRuntime.Token);

        Assert.Equal(1, _mainlandLookup.CallCount);
    }

    [Fact]
    public async Task EnsureLocated_ConcurrentCalls_ShareSingleProbe()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _mainlandLookup.Result = null;
        _primary.Gate = gate;
        AutoLocationService service = CreateService(CreatePlaces());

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
        AutoLocationService service = CreateService(CreatePlaces());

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
    public async Task Reset_WhileProbing_DiscardsResultAndKeepsCity()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _mainlandLookup.Result = null;
        _primary.Gate = gate;
        CurrentPlaceService places = CreatePlaces(WestLakePlace(), PlaceOrigin.Manual);
        AutoLocationService service = CreateService(places);

        Task<LocationPlace?> pending = service.EnsureLocatedAsync(cancellationToken: TestRuntime.Token);
        service.Reset();
        gate.SetResult();
        LocationPlace? result = await pending;

        // 重置后的在途结果不再回写：调用方拿到的是保留下来的城市，而不是本轮探测到的东京。
        Assert.Equal("西湖区", Assert.IsType<LocationPlace>(result).ShortName);
        Assert.Equal(LocationProbeState.Idle, service.State);

        // 城市保留，重新探测仍以它为方向依据。
        Assert.Equal("西湖区", Assert.IsType<LocationPlace>(places.Current).ShortName);
        Assert.Equal(PlaceOrigin.Manual, places.Origin);
    }

    [Fact]
    public async Task Reset_InvalidatesAutoResultButKeepsItForDirection()
    {
        CurrentPlaceService places = CreatePlaces(WestLakePlace(), PlaceOrigin.Auto);
        AutoLocationService service = CreateService(places);

        service.Reset();

        Assert.Equal(LocationProbeState.Idle, service.State);
        Assert.True(places.IsStale);
        Assert.Equal("西湖区", Assert.IsType<LocationPlace>(places.Current).ShortName);
        Assert.Equal(PlaceOrigin.Auto, places.Origin);
    }

    [Fact]
    public async Task EnsureLocated_AfterReset_RunsNewProbeInSameDirection()
    {
        CurrentPlaceService places = CreatePlaces(WestLakePlace(), PlaceOrigin.Auto);
        AutoLocationService service = CreateService(places);
        service.Reset();
        _mainlandLookup.Result = new IpCityResult("203.0.113.13", "东莞", "广东");

        LocationPlace place = Assert.IsType<LocationPlace>(await service.EnsureLocatedAsync(cancellationToken: TestRuntime.Token));

        // 重置后仍按大陆方向探测，不会退回系统区域格式。
        Assert.Equal("441900", place.RegionCode);
        Assert.Equal(1, _mainlandLookup.CallCount);
        Assert.Equal(0, _primary.CallCount);
    }

    /// <summary>构造被测服务。</summary>
    /// <param name="places">当前城市真源。</param>
    /// <returns>自动定位服务，使用可推进时钟。</returns>
    private AutoLocationService CreateService(CurrentPlaceService places)
        => new(places, _locale, _mainlandLookup, _catalog, _primary, _fallback);

    /// <summary>构造当前城市真源。</summary>
    /// <param name="place">初始城市；不传时表示尚未确定。</param>
    /// <param name="origin">初始来源。</param>
    /// <param name="resolvedAt">初始确定时刻；不传时取当前时刻。</param>
    /// <returns>使用可推进时钟的城市真源。</returns>
    private CurrentPlaceService CreatePlaces(
        LocationPlace? place = null,
        PlaceOrigin origin = PlaceOrigin.None,
        DateTimeOffset? resolvedAt = null)
        => new(place, origin, resolvedAt ?? (place is null ? null : _clock.Now), clock: _clock.Read);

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
