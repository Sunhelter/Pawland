using Pawland.Core.Forms;

namespace Pawland.Tests;

/// <summary>
/// 灵动岛两块窗口的摆放：收起态胶囊贴工作区顶边居中，展开态卡片在胶囊下方居中并受工作区钳制（ADR-0006）。
/// </summary>
public sealed class IslandPlacementTests
{
    private static readonly PixelRect WorkArea = new(0.0, 0.0, 1920.0, 1040.0);

    private static readonly PixelSize CapsuleSize = new(136.0, 40.0);

    private static readonly PixelSize FlyoutSize = new(360.0, 232.0);

    [Fact]
    public void CapsuleTopCenter_CentersOnTopEdge()
    {
        PixelPoint position = IslandPlacement.CapsuleTopCenter(CapsuleSize, WorkArea);

        Assert.Equal(892.0, position.X);
        Assert.Equal(0.0, position.Y);
    }

    [Fact]
    public void CapsuleTopCenter_UsesWorkAreaOriginOnOffsetMonitor()
    {
        // 副屏在主屏左侧：工作区原点为负，居中要按该工作区算而不是全局零点。
        var offscreen = new PixelRect(-1920.0, -200.0, 1920.0, 1040.0);

        PixelPoint position = IslandPlacement.CapsuleTopCenter(CapsuleSize, offscreen);

        Assert.Equal(-1028.0, position.X);
        Assert.Equal(-200.0, position.Y);
    }

    [Fact]
    public void CapsuleTopCenter_ClampsWhenCapsuleWiderThanWorkArea()
    {
        var narrow = new PixelRect(0.0, 0.0, 100.0, 600.0);

        PixelPoint position = IslandPlacement.CapsuleTopCenter(CapsuleSize, narrow);

        Assert.Equal(0.0, position.X);
    }

    [Fact]
    public void FlyoutBelow_SitsBeneathCapsuleCentered()
    {
        var capsule = new PixelRect(892.0, 0.0, 136.0, 40.0);

        PixelPoint position = IslandPlacement.FlyoutBelow(capsule, FlyoutSize, WorkArea, gapPixels: 8.0);

        // 胶囊中心 960，卡片宽 360 → 左边界 780；纵向 40 + 8。
        Assert.Equal(780.0, position.X);
        Assert.Equal(48.0, position.Y);
    }

    [Fact]
    public void FlyoutBelow_KeepsCardInsideWorkAreaNearRightEdge()
    {
        var capsule = new PixelRect(1880.0, 0.0, 136.0, 40.0);

        PixelPoint position = IslandPlacement.FlyoutBelow(capsule, FlyoutSize, WorkArea, gapPixels: 8.0);

        Assert.Equal(1560.0, position.X);
    }

    [Fact]
    public void FlyoutBelow_WithoutCapsuleBounds_FallsBackToTopCenter()
    {
        PixelPoint position = IslandPlacement.FlyoutBelow(PixelRect.Empty, FlyoutSize, WorkArea, gapPixels: 8.0);

        Assert.Equal(IslandPlacement.CapsuleTopCenter(FlyoutSize, WorkArea), position);
    }

    [Theory]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    public void FlyoutBelow_RejectsNegativeOrInvalidGap(double gap)
    {
        var capsule = new PixelRect(892.0, 0.0, 136.0, 40.0);

        Assert.Throws<ArgumentOutOfRangeException>(
            () => IslandPlacement.FlyoutBelow(capsule, FlyoutSize, WorkArea, gap));
    }
}
