using Pawland.Core.Forms;

namespace Pawland.Tests;

/// <summary>收起态胶囊槽位与宽度档位的测试（ADR-0006、ADR-0007）。</summary>
public sealed class CapsuleLayoutTests
{
    [Fact]
    public void SlotsFor_AlwaysKeepsClockAndFollowsDisplayOrder()
    {
        Assert.Equal([CapsuleSlot.Clock], CapsuleLayout.SlotsFor(weatherEnabled: false, quotaEnabled: false));
        Assert.Equal([CapsuleSlot.Clock, CapsuleSlot.Weather], CapsuleLayout.SlotsFor(weatherEnabled: true, quotaEnabled: false));
        Assert.Equal([CapsuleSlot.Clock, CapsuleSlot.AiQuota], CapsuleLayout.SlotsFor(weatherEnabled: false, quotaEnabled: true));
        Assert.Equal(
            [CapsuleSlot.Clock, CapsuleSlot.Weather, CapsuleSlot.AiQuota],
            CapsuleLayout.SlotsFor(weatherEnabled: true, quotaEnabled: true));
    }

    [Fact]
    public void HasSlot_ReportsVisibilityPerToggle()
    {
        Assert.True(CapsuleLayout.HasSlot(false, false, CapsuleSlot.Clock));
        Assert.False(CapsuleLayout.HasSlot(false, false, CapsuleSlot.Weather));
        Assert.False(CapsuleLayout.HasSlot(false, false, CapsuleSlot.AiQuota));
        Assert.True(CapsuleLayout.HasSlot(true, false, CapsuleSlot.Weather));
        Assert.False(CapsuleLayout.HasSlot(true, false, CapsuleSlot.AiQuota));
        Assert.True(CapsuleLayout.HasSlot(false, true, CapsuleSlot.AiQuota));
    }

    [Fact]
    public void WidthFor_ReturnsPresetTierForEachCombination()
    {
        Assert.Equal(CapsuleLayout.ClockOnlyWidth, CapsuleLayout.WidthFor(weatherEnabled: false, quotaEnabled: false));
        Assert.Equal(CapsuleLayout.WeatherWidth, CapsuleLayout.WidthFor(weatherEnabled: true, quotaEnabled: false));
        Assert.Equal(CapsuleLayout.QuotaWidth, CapsuleLayout.WidthFor(weatherEnabled: false, quotaEnabled: true));
        Assert.Equal(CapsuleLayout.FullWidth, CapsuleLayout.WidthFor(weatherEnabled: true, quotaEnabled: true));
    }

    [Fact]
    public void WidthFor_IsStableForSameToggleState()
    {
        // 同一组开关必须永远是同一个宽度，否则每次刷新都会触发一次窗口尺寸变化。
        Assert.Equal(
            CapsuleLayout.WidthFor(weatherEnabled: true, quotaEnabled: true),
            CapsuleLayout.WidthFor(weatherEnabled: true, quotaEnabled: true));
    }

    [Fact]
    public void WidthFor_TiersGrowWithSlotCount()
    {
        Assert.True(CapsuleLayout.ClockOnlyWidth < CapsuleLayout.QuotaWidth);
        Assert.True(CapsuleLayout.QuotaWidth < CapsuleLayout.WeatherWidth);
        Assert.True(CapsuleLayout.WeatherWidth < CapsuleLayout.FullWidth);
    }
}
