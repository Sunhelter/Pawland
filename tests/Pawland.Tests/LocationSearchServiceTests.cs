using Pawland.Core.Location;

namespace Pawland.Tests;

/// <summary>
/// 手动地点检索的分流测试（ADR-0007）：内置中国大陆目录命中时不发起外网请求，
/// 本地无命中时才查询其他地区接口，并支持取消。
/// </summary>
public sealed class LocationSearchServiceTests
{
    private readonly MainlandRegionCatalog _catalog = new();
    private readonly StubGlobalPlaceSearch _global = new();

    [Fact]
    public async Task Search_WhenMainlandMatches_DoesNotCallOtherRegionService()
    {
        LocationSearchService service = CreateService();

        IReadOnlyList<LocationPlace> places = await service.SearchAsync("西湖区", 8, TestRuntime.Token);

        Assert.NotEmpty(places);
        Assert.Equal("330106", places[0].RegionCode);
        Assert.True(places[0].IsMainlandChina);
        Assert.Equal(0, _global.CallCount);
    }

    [Fact]
    public async Task Search_ByPinyin_AlsoStaysLocal()
    {
        LocationSearchService service = CreateService();

        IReadOnlyList<LocationPlace> places = await service.SearchAsync("xihu", 8, TestRuntime.Token);

        Assert.Contains(places, place => place.RegionCode == "330106");
        Assert.Equal(0, _global.CallCount);
    }

    [Fact]
    public async Task Search_WhenNoLocalMatch_FallsBackToOtherRegionService()
    {
        _global.Results.AddRange([OtherPlace("东京都 东京", "东京"), OtherPlace("大阪", "大阪")]);
        LocationSearchService service = CreateService();

        IReadOnlyList<LocationPlace> places = await service.SearchAsync("东京", 8, TestRuntime.Token);

        Assert.Equal(2, places.Count);
        Assert.Equal(1, _global.CallCount);
        Assert.Equal("东京", _global.LastQuery);
        Assert.All(places, place => Assert.False(place.IsMainlandChina));
    }

    [Fact]
    public async Task Search_WithBlankQuery_ReturnsEmptyWithoutRequests()
    {
        LocationSearchService service = CreateService();

        Assert.Empty(await service.SearchAsync("   ", 8, TestRuntime.Token));
        Assert.Empty(await service.SearchAsync("西湖区", 0, TestRuntime.Token));
        Assert.Equal(0, _global.CallCount);
    }

    [Fact]
    public async Task Search_WhenCancelled_Throws()
    {
        LocationSearchService service = CreateService();
        using var source = new CancellationTokenSource();
        await source.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.SearchAsync("西湖区", 8, source.Token));
    }

    [Fact]
    public async Task Search_MapsMainlandRegionToPlaceWithShortName()
    {
        LocationSearchService service = CreateService();

        IReadOnlyList<LocationPlace> places = await service.SearchAsync("东莞", 8, TestRuntime.Token);

        LocationPlace place = places[0];
        Assert.Equal("广东省 东莞市", place.FullName);
        Assert.Equal("东莞市", place.ShortName);
        Assert.Equal("441900", place.LocationKey);
    }

    /// <summary>构造被测服务。</summary>
    /// <returns>手动地点检索服务。</returns>
    private LocationSearchService CreateService() => new(_catalog, _global);

    /// <summary>构造一个其他地区的占位位置。</summary>
    /// <param name="fullName">完整展示名。</param>
    /// <param name="shortName">简短展示名。</param>
    /// <returns>位置。</returns>
    private static LocationPlace OtherPlace(string fullName, string shortName)
        => Assert.IsType<LocationPlace>(
            LocationPlace.TryCreateForOtherRegion(fullName, shortName, 35.6895, 139.69171, "Asia/Tokyo"));
}
