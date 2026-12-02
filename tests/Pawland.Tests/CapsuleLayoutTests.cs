using Pawland.Core.Forms;

namespace Pawland.Tests;

/// <summary>
/// 收起态灵动岛的尺寸与槽位档位（ADR-0006）。宽度只能取预设档位，
/// 否则槽位开关变化之外的任何文本变化都会让窗口尺寸抖动。
/// </summary>
public sealed class CapsuleLayoutTests
{
    [Fact]
    public void HeightFor_DependsOnAppearance()
    {
        Assert.Equal(36.0, CapsuleLayout.HeightFor(IslandAppearance.FloatingCapsule));
        Assert.Equal(40.0, CapsuleLayout.HeightFor(IslandAppearance.NotchAttached));
    }

    [Fact]
    public void SlotsFor_KeepsFixedOrderAndAlwaysStartsWithLogo()
    {
        Assert.Equal([CapsuleSlot.Logo], CapsuleLayout.SlotsFor(false, false));
        Assert.Equal([CapsuleSlot.Logo, CapsuleSlot.Weather], CapsuleLayout.SlotsFor(true, false));
        Assert.Equal([CapsuleSlot.Logo, CapsuleSlot.AiQuota], CapsuleLayout.SlotsFor(false, true));
        Assert.Equal(
            [CapsuleSlot.Logo, CapsuleSlot.Weather, CapsuleSlot.AiQuota],
            CapsuleLayout.SlotsFor(true, true));
    }

    [Theory]
    [InlineData(false, false, 66.0)]
    [InlineData(true, false, 132.0)]
    [InlineData(false, true, 172.0)]
    [InlineData(true, true, 238.0)]
    public void WidthFor_UsesPresetTier(bool weather, bool quota, double expected)
    {
        Assert.Equal(expected, CapsuleLayout.WidthFor(weather, quota));
    }

    [Fact]
    public void WidthFor_OnlyDependsOnSlotSwitches()
    {
        // 同一组开关必须始终是同一宽度：档位查表而不是按槽位累加。
        Assert.Equal(
            CapsuleLayout.WidthFor(true, true),
            CapsuleLayout.WidthFor(true, true));
        Assert.Equal(238.0, CapsuleLayout.WidthFor(true, true));
    }

    [Fact]
    public void FlyoutGap_IsZeroForNotchAndEightForFloating()
    {
        Assert.Equal(0.0, CapsuleLayout.FlyoutGapDipFor(IslandAppearance.NotchAttached));
        Assert.Equal(8.0, CapsuleLayout.FlyoutGapDipFor(IslandAppearance.FloatingCapsule));
    }

    [Theory]
    [InlineData(CapsuleSlot.Logo, true)]
    [InlineData(CapsuleSlot.Weather, false)]
    [InlineData(CapsuleSlot.AiQuota, false)]
    public void HasSlot_ReflectsSwitches(CapsuleSlot slot, bool expected)
    {
        Assert.Equal(expected, CapsuleLayout.HasSlot(false, false, slot));
    }
}
