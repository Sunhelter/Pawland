using Pawland.Core.Capsules;

namespace Pawland.Tests;

/// <summary>
/// 展开卡片双页可用性与切换测试
/// </summary>
public sealed class FlyoutPagerTests
{
    [Fact]
    public void Resolve_BothPagesEnabled_KeepsPreferredPage()
    {
        Assert.Equal(FlyoutPage.Quota, FlyoutPager.Resolve(true, true, FlyoutPage.Quota));
        Assert.Equal(FlyoutPage.Weather, FlyoutPager.Resolve(true, true, FlyoutPage.Weather));
    }

    [Fact]
    public void Resolve_BothPagesEnabled_DefaultsToWeatherWithoutPreference()
    {
        Assert.Equal(FlyoutPage.Weather, FlyoutPager.Resolve(true, true, null));
    }

    [Fact]
    public void Resolve_WeatherOnly_FallsBackFromQuota()
    {
        Assert.Equal(FlyoutPage.Weather, FlyoutPager.Resolve(true, false, FlyoutPage.Quota));
        Assert.Equal(FlyoutPage.Weather, FlyoutPager.Resolve(true, false, null));
    }

    [Fact]
    public void Resolve_QuotaOnly_FallsBackFromWeather()
    {
        Assert.Equal(FlyoutPage.Quota, FlyoutPager.Resolve(false, true, FlyoutPage.Weather));
        Assert.Equal(FlyoutPage.Quota, FlyoutPager.Resolve(false, true, null));
    }

    [Fact]
    public void Resolve_BothDisabled_HasNoPage()
    {
        Assert.Null(FlyoutPager.Resolve(false, false, FlyoutPage.Weather));
        Assert.Null(FlyoutPager.Resolve(false, false, FlyoutPage.Quota));
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    public void ShowsPager_RequiresBothPages(bool weatherEnabled, bool quotaEnabled, bool expected)
        => Assert.Equal(expected, FlyoutPager.ShowsPager(weatherEnabled, quotaEnabled));

    [Theory]
    [InlineData(true, true, 2)]
    [InlineData(true, false, 1)]
    [InlineData(false, true, 1)]
    [InlineData(false, false, 0)]
    public void Count_TracksVisiblePages(bool weatherEnabled, bool quotaEnabled, int expected)
        => Assert.Equal(expected, FlyoutPager.Count(weatherEnabled, quotaEnabled));

    [Fact]
    public void Step_WithBothPages_WrapsBetweenThem()
    {
        Assert.Equal(FlyoutPage.Quota, FlyoutPager.Step(FlyoutPage.Weather, 1, true, true));
        Assert.Equal(FlyoutPage.Weather, FlyoutPager.Step(FlyoutPage.Quota, 1, true, true));
        Assert.Equal(FlyoutPage.Quota, FlyoutPager.Step(FlyoutPage.Weather, -1, true, true));
    }

    [Fact]
    public void Step_WithSinglePage_StaysOnVisiblePage()
    {
        Assert.Equal(FlyoutPage.Weather, FlyoutPager.Step(FlyoutPage.Weather, 1, true, false));
        Assert.Equal(FlyoutPage.Quota, FlyoutPager.Step(FlyoutPage.Quota, -1, false, true));
        Assert.Null(FlyoutPager.Step(FlyoutPage.Weather, 1, false, false));
    }

    [Fact]
    public void FormatPageNumber_OnlyShownWhenBothPagesExist()
    {
        Assert.Equal("1 / 2", FlyoutPager.FormatPageNumber(FlyoutPage.Weather, true, true));
        Assert.Equal("2 / 2", FlyoutPager.FormatPageNumber(FlyoutPage.Quota, true, true));
        Assert.Equal(string.Empty, FlyoutPager.FormatPageNumber(FlyoutPage.Weather, true, false));
        Assert.Equal(string.Empty, FlyoutPager.FormatPageNumber(FlyoutPage.Quota, false, true));
    }
}
