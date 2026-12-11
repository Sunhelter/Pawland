using Pawland.Core.Capsules;
using Pawland.Core.Forms;

namespace Pawland.Tests;

/// <summary>
/// 收起态灵动岛的尺寸与槽位档位（ADR-0006）。宽度只能取自静态计算，
/// 两种展示模式下都必须是确定性偶数，数值跳变与动画帧不得触发窗口改宽。
/// </summary>
public sealed class CapsuleLayoutTests
{
    [Fact]
    public void HeightFor_DependsOnAppearance()
    {
        Assert.Equal(36.0, CapsuleLayout.HeightFor(IslandAppearance.FloatingIsland));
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
    [InlineData(false, false, 48.0)]
    [InlineData(true, false, 130.0)]
    [InlineData(false, true, 188.0)]
    [InlineData(true, true, 282.0)]
    public void WidthFor_CarouselUsesPresetTier(bool weather, bool quota, double expected)
        => Assert.Equal(
            expected,
            CapsuleLayout.WidthFor(
                IslandAppearance.FloatingIsland,
                weather,
                quota,
                AiQuotaCapsuleDisplayMode.SingleCarousel,
                ringCount: 0,
                balanceCount: 0));

    [Fact]
    public void WidthFor_CarouselTierIgnoresSourceCounts()
    {
        // 单源轮播只展示一个来源，宽度不能随启用来源数量变化。
        foreach (int rings in new[] { 0, 1, 2, 5 })
        {
            foreach (int balances in new[] { 0, 1, 3 })
            {
                Assert.Equal(
                    282.0,
                    CapsuleLayout.WidthFor(
                        IslandAppearance.FloatingIsland,
                        weatherEnabled: true,
                        quotaEnabled: true,
                        AiQuotaCapsuleDisplayMode.SingleCarousel,
                        rings,
                        balances));
            }
        }
    }

    [Theory]
    [InlineData(0, 0, 68.0)]
    [InlineData(1, 0, 36.0)]
    [InlineData(2, 0, 66.0)]
    [InlineData(3, 0, 96.0)]
    [InlineData(0, 1, 84.0)]
    [InlineData(0, 2, 164.0)]
    [InlineData(1, 1, 118.0)]
    [InlineData(2, 2, 228.0)]
    public void AiSlotWidthFor_SpreadFollowsEnabledCounts(int rings, int balances, double expected)
        => Assert.Equal(
            expected,
            CapsuleLayout.AiSlotWidthFor(AiQuotaCapsuleDisplayMode.AllSpread, rings, balances));

    [Fact]
    public void AiSlotWidthFor_CarouselKeepsSingleTier()
        => Assert.Equal(130.0, CapsuleLayout.AiSlotWidthFor(AiQuotaCapsuleDisplayMode.SingleCarousel, 4, 2));

    [Fact]
    public void AiSlotWidthFor_CarouselDualRingUsesCompactFixedTier()
    {
        Assert.Equal(
            CapsuleLayout.AiCarouselDualRingSlotWidth,
            CapsuleLayout.AiSlotWidthFor(
                AiQuotaCapsuleDisplayMode.SingleCarousel,
                4,
                2,
                AiQuotaDisplayStyle.DualRing));
    }

    [Theory]
    [InlineData(IslandAppearance.FloatingIsland, false, true, 142.0)]
    [InlineData(IslandAppearance.FloatingIsland, true, true, 236.0)]
    [InlineData(IslandAppearance.NotchAttached, true, true, 252.0)]
    public void WidthFor_CarouselDualRingIsEvenAndIgnoresSourceCounts(
        IslandAppearance appearance,
        bool weather,
        bool quota,
        double expected)
    {
        double width = CapsuleLayout.WidthFor(
            appearance,
            weather,
            quota,
            AiQuotaCapsuleDisplayMode.SingleCarousel,
            ringCount: 3,
            balanceCount: 2,
            AiQuotaDisplayStyle.DualRing);

        Assert.Equal(expected, width);
        Assert.Equal(0.0, width % 2.0);
    }

    [Fact]
    public void AiSlotWidthFor_NegativeCountsAreTreatedAsEmpty()
    {
        // 计数来自配置统计，异常值不能把宽度算成负数。
        Assert.Equal(
            CapsuleLayout.AiSpreadPlaceholderWidth + CapsuleLayout.AiStaleDotWidth,
            CapsuleLayout.AiSlotWidthFor(AiQuotaCapsuleDisplayMode.AllSpread, -3, -1));
    }

    [Theory]
    [InlineData(false, false, 0, 0, 48.0)]
    [InlineData(false, true, 1, 0, 94.0)]
    [InlineData(true, true, 1, 1, 270.0)]
    [InlineData(true, true, 2, 2, 380.0)]
    public void WidthFor_SpreadUsesEnabledCounts(bool weather, bool quota, int rings, int balances, double expected)
        => Assert.Equal(
            expected,
            CapsuleLayout.WidthFor(
                IslandAppearance.FloatingIsland,
                weather,
                quota,
                AiQuotaCapsuleDisplayMode.AllSpread,
                rings,
                balances));

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void WidthFor_NotchAddsFlarePaddingOnBothSides(bool weather, bool quota)
    {
        foreach (AiQuotaCapsuleDisplayMode mode in Enum.GetValues<AiQuotaCapsuleDisplayMode>())
        {
            double capsule = CapsuleLayout.WidthFor(
                IslandAppearance.FloatingIsland,
                weather,
                quota,
                mode,
                ringCount: 2,
                balanceCount: 1);

            double notch = CapsuleLayout.WidthFor(
                IslandAppearance.NotchAttached,
                weather,
                quota,
                mode,
                ringCount: 2,
                balanceCount: 1);

            Assert.Equal(8.0, CapsuleLayout.NotchHorizontalFlareDip);
            Assert.Equal(CapsuleLayout.NotchHorizontalFlareDip * 2.0, notch - capsule, 6);
            Assert.Equal(16.0, notch - capsule, 6);
        }
    }

    [Fact]
    public void NotchFlareDip_LeavesRoomForReverseCornerRadius()
    {
        // 反向圆角半径与翼部余量必须一致，否则内容会侵入凹角。
        Assert.Equal(8.0, CapsuleLayout.NotchHorizontalFlareDip);
        Assert.Equal(CapsuleLayout.ContentPadding + CapsuleLayout.NotchHorizontalFlareDip, 22.0);
    }

    [Fact]
    public void WidthFor_IsAlwaysAnEvenDeterministicValue()
    {
        foreach (IslandAppearance appearance in Enum.GetValues<IslandAppearance>())
        {
            foreach (AiQuotaCapsuleDisplayMode mode in Enum.GetValues<AiQuotaCapsuleDisplayMode>())
            {
                for (int weather = 0; weather <= 1; weather++)
                {
                    for (int quota = 0; quota <= 1; quota++)
                    {
                        for (int rings = 0; rings <= 5; rings++)
                        {
                            for (int balances = 0; balances <= 3; balances++)
                            {
                                double width = CapsuleLayout.WidthFor(
                                    appearance,
                                    weather == 1,
                                    quota == 1,
                                    mode,
                                    rings,
                                    balances);

                                // 偶数宽度让 DPI 缩放不出现半像素，重复计算必须稳定。
                                Assert.Equal(0.0, width % 2.0, 6);
                                Assert.Equal(
                                    width,
                                    CapsuleLayout.WidthFor(
                                        appearance,
                                        weather == 1,
                                        quota == 1,
                                        mode,
                                        rings,
                                        balances));
                            }
                        }
                    }
                }
            }
        }
    }

    [Fact]
    public void WidthFor_CoversFixedSlotChrome()
    {
        // 左右内边距 + 标识 + 槽位间距 + 分隔线 + 两个固定槽位。
        double expected = (CapsuleLayout.ContentPadding * 2.0)
            + CapsuleLayout.LogoSize
            + CapsuleLayout.SlotGap
            + CapsuleLayout.WeatherSlotWidth
            + CapsuleLayout.DividerLead
            + CapsuleLayout.DividerWidth
            + CapsuleLayout.DividerTrail
            + CapsuleLayout.AiSlotWidthFor(AiQuotaCapsuleDisplayMode.SingleCarousel, 0, 0);

        Assert.Equal(
            expected,
            CapsuleLayout.WidthFor(
                IslandAppearance.FloatingIsland,
                weatherEnabled: true,
                quotaEnabled: true,
                AiQuotaCapsuleDisplayMode.SingleCarousel,
                ringCount: 0,
                balanceCount: 0));
    }

    [Fact]
    public void FlyoutGap_SeparatesCardFromBothAppearances()
    {
        // 刘海附着态同样留出间距，卡片顶边不与岛体圆角贴成一片。
        Assert.Equal(IslandPlacement.DefaultFlyoutGapDip, CapsuleLayout.FlyoutGapDipFor(IslandAppearance.NotchAttached));
        Assert.Equal(IslandPlacement.DefaultFlyoutGapDip, CapsuleLayout.FlyoutGapDipFor(IslandAppearance.FloatingIsland));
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
