using Pawland.Core.Location;

namespace Pawland.Tests;

/// <summary>
/// 当前城市真源的测试（ADR-0007）：城市只有一份，自动定位与手动选择都写入同一处，
/// 只有自动确定的结果会过期，变化经写盘回调交回宿主。
/// </summary>
public sealed class CurrentPlaceServiceTests
{
    private readonly FakeClock _clock = new();

    [Fact]
    public void NewService_WithoutPlace_IsNoneAndNotStale()
    {
        var service = new CurrentPlaceService(null, PlaceOrigin.None, null, clock: _clock.Read);

        Assert.Null(service.Current);
        Assert.Equal(PlaceOrigin.None, service.Origin);
        Assert.Null(service.ResolvedAt);
        Assert.False(service.IsStale);
    }

    [Fact]
    public void ApplyManual_SetsOriginAndNotifiesOnce()
    {
        LocationPlace place = WestLakePlace();
        var service = new CurrentPlaceService(null, PlaceOrigin.None, null, clock: _clock.Read);
        int changes = 0;
        service.Changed += (_, _) => changes++;

        service.ApplyManual(place);

        Assert.Equal(place.LocationKey, Assert.IsType<LocationPlace>(service.Current).LocationKey);
        Assert.Equal(PlaceOrigin.Manual, service.Origin);
        Assert.Equal(_clock.Now, service.ResolvedAt);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void ApplyAutoLocation_RecordsResolvedAt()
    {
        DateTimeOffset resolvedAt = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
        var service = new CurrentPlaceService(null, PlaceOrigin.None, null, clock: () => resolvedAt);

        service.ApplyAutoLocation(WestLakePlace());

        Assert.Equal(PlaceOrigin.Auto, service.Origin);
        Assert.Equal(resolvedAt, service.ResolvedAt);
        Assert.False(service.IsStale);
    }

    [Fact]
    public void IsStale_ForAutoResult_OlderThanLifetime()
    {
        var service = new CurrentPlaceService(WestLakePlace(), PlaceOrigin.Auto, _clock.Now, clock: _clock.Read);

        _clock.Advance(CurrentPlaceService.AutoLocationLifetime - TimeSpan.FromMinutes(1));
        Assert.False(service.IsStale);

        _clock.Advance(TimeSpan.FromMinutes(2));
        Assert.True(service.IsStale);
    }

    [Fact]
    public void IsStale_ForManualPlace_NeverExpires()
    {
        var service = new CurrentPlaceService(WestLakePlace(), PlaceOrigin.Manual, _clock.Now, clock: _clock.Read);

        _clock.Advance(TimeSpan.FromDays(30));

        Assert.False(service.IsStale);
    }

    [Fact]
    public void IsStale_WhenTimestampIsInFuture_TreatsAsStale()
    {
        var service = new CurrentPlaceService(
            WestLakePlace(),
            PlaceOrigin.Auto,
            _clock.Now.AddHours(1),
            clock: _clock.Read);

        // 时钟回拨留下的未来时间戳不可信，按过期处理。
        Assert.True(service.IsStale);
    }

    [Fact]
    public void ApplyAutoLocation_ReplacesManualCityWithoutSecondCopy()
    {
        LocationPlace manual = WestLakePlace();
        LocationPlace auto = TokyoPlace();
        var service = new CurrentPlaceService(manual, PlaceOrigin.Manual, _clock.Now, clock: _clock.Read);

        service.ApplyAutoLocation(auto);

        // 城市只有一份：后确定者直接覆盖前一者，不会回滚到旧的手动选择。
        Assert.Equal(auto.LocationKey, Assert.IsType<LocationPlace>(service.Current).LocationKey);
        Assert.Equal(PlaceOrigin.Auto, service.Origin);
    }

    [Fact]
    public void InvalidateAutoLocation_KeepsCityButClearsTimestamp()
    {
        var service = new CurrentPlaceService(WestLakePlace(), PlaceOrigin.Auto, _clock.Now, clock: _clock.Read);

        service.InvalidateAutoLocation();

        Assert.Equal("西湖区", Assert.IsType<LocationPlace>(service.Current).ShortName);
        Assert.Null(service.ResolvedAt);
        Assert.True(service.IsStale);
    }

    [Fact]
    public void InvalidateAutoLocation_WhenManualCity_DoesNothing()
    {
        var service = new CurrentPlaceService(WestLakePlace(), PlaceOrigin.Manual, _clock.Now, clock: _clock.Read);
        int changes = 0;
        service.Changed += (_, _) => changes++;

        service.InvalidateAutoLocation();

        Assert.Equal(_clock.Now, service.ResolvedAt);
        Assert.False(service.IsStale);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void Apply_PersistsPlaceOriginAndTimestamp()
    {
        var persisted = new List<(LocationPlace Place, PlaceOrigin Origin, DateTimeOffset? ResolvedAt)>();
        var service = new CurrentPlaceService(
            null,
            PlaceOrigin.None,
            null,
            (place, origin, resolvedAt) => persisted.Add((place, origin, resolvedAt)),
            _clock.Read);
        LocationPlace place = WestLakePlace();

        service.ApplyManual(place);
        service.ApplyAutoLocation(place);
        service.InvalidateAutoLocation();

        Assert.Equal(3, persisted.Count);
        Assert.Equal(PlaceOrigin.Manual, persisted[0].Origin);
        Assert.Equal(PlaceOrigin.Auto, persisted[1].Origin);
        Assert.Equal(_clock.Now, persisted[1].ResolvedAt);
        Assert.Null(persisted[2].ResolvedAt);
    }

    /// <summary>构造浙江省杭州市西湖区的内置位置。</summary>
    /// <returns>位置。</returns>
    private static LocationPlace WestLakePlace()
        => Assert.IsType<LocationPlace>(
            LocationPlace.TryCreateForMainland("330106", "浙江省 杭州市 西湖区", "西湖区", 30.25961, 120.13031));

    /// <summary>构造「其他地区」的东京位置。</summary>
    /// <returns>位置。</returns>
    private static LocationPlace TokyoPlace()
        => Assert.IsType<LocationPlace>(
            LocationPlace.TryCreateForOtherRegion("日本 东京都 东京", "东京", 35.6895, 139.6917, "Asia/Tokyo"));
}
