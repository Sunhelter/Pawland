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

    [Theory]
    [InlineData(100.0, 200.0, 0.0, 0.0)]
    [InlineData(241.0, 218.0, 0.5, 0.5)]
    [InlineData(382.0, 200.0, 1.0, 0.0)]
    [InlineData(100.0, 236.0, 0.0, 1.0)]
    [InlineData(382.0, 236.0, 1.0, 1.0)]
    public void CaptureGrabRatio_MapsCenterAndCorners(
        double pointerX,
        double pointerY,
        double expectedXRatio,
        double expectedYRatio)
    {
        var windowPosition = new PixelPoint(100.0, 200.0);
        var windowSize = new PixelSize(282.0, 36.0);

        DragAnchor anchor = IslandPlacement.CaptureGrabRatio(
            new PixelPoint(pointerX, pointerY),
            windowPosition,
            windowSize);

        Assert.Equal(expectedXRatio, anchor.XRatio, 6);
        Assert.Equal(expectedYRatio, anchor.YRatio, 6);
    }

    [Fact]
    public void CaptureGrabRatio_ClampsPointerOutsideWindow()
    {
        var windowPosition = new PixelPoint(100.0, 200.0);
        var windowSize = new PixelSize(282.0, 36.0);

        DragAnchor before = IslandPlacement.CaptureGrabRatio(
            new PixelPoint(20.0, 150.0),
            windowPosition,
            windowSize);
        DragAnchor after = IslandPlacement.CaptureGrabRatio(
            new PixelPoint(500.0, 300.0),
            windowPosition,
            windowSize);

        Assert.Equal(new DragAnchor(0.0, 0.0), before);
        Assert.Equal(new DragAnchor(1.0, 1.0), after);
    }

    [Theory]
    [InlineData(double.NaN, 200.0, 282.0, 36.0)]
    [InlineData(150.0, double.PositiveInfinity, 282.0, 36.0)]
    [InlineData(150.0, 200.0, 0.0, 36.0)]
    [InlineData(150.0, 200.0, 282.0, -10.0)]
    public void CaptureGrabRatio_DefendsEmptySizeAndNonFiniteInputs(
        double pointerX,
        double pointerY,
        double width,
        double height)
    {
        DragAnchor anchor = IslandPlacement.CaptureGrabRatio(
            new PixelPoint(pointerX, pointerY),
            new PixelPoint(100.0, 200.0),
            new PixelSize(width, height));

        Assert.InRange(anchor.XRatio, 0.0, 1.0);
        Assert.InRange(anchor.YRatio, 0.0, 1.0);
    }

    [Fact]
    public void PositionFromPointer_PreservesRatioAcrossMixedDpiAndClampsToWorkArea()
    {
        // 100% DPI (282 x 36) 抓取右四分之一处 (0.75, 0.5)。
        var size100 = new PixelSize(282.0, 36.0);
        DragAnchor anchor = IslandPlacement.CaptureGrabRatio(
            new PixelPoint(100.0 + (282.0 * 0.75), 200.0 + 18.0),
            new PixelPoint(100.0, 200.0),
            size100);

        // 切换到 150% DPI 显示器 (423 x 54)，指针位于目标工作区内。
        var workArea150 = new PixelRect(1920.0, 0.0, 2560.0, 1440.0);
        var size150 = new PixelSize(423.0, 54.0);
        var pointer150 = new PixelPoint(2500.0, 300.0);

        PixelPoint moved150 = IslandPlacement.PositionFromPointer(pointer150, anchor, size150, workArea150);
        Assert.Equal(2500.0 - (423.0 * 0.75), moved150.X, 6);
        Assert.Equal(300.0 - 27.0, moved150.Y, 6);
        Assert.True(WorkAreaGeometry.FitsWithin(moved150, size150, workArea150));

        // 切换到 200% DPI 负坐标副屏并贴近左上边缘，确保钳制到副屏工作区边界。
        var negativeMonitor200 = new PixelRect(-1920.0, -200.0, 1920.0, 1040.0);
        var size200 = new PixelSize(564.0, 72.0);
        PixelPoint clamped = IslandPlacement.PositionFromPointer(
            new PixelPoint(-1900.0, -195.0),
            anchor,
            size200,
            negativeMonitor200);

        Assert.Equal(new PixelPoint(-1920.0, -200.0), clamped);
        Assert.True(WorkAreaGeometry.FitsWithin(clamped, size200, negativeMonitor200));
    }

    [Fact]
    public void PositionFromPointer_DefendsInvalidInputsWithoutThrowing()
    {
        PixelPoint nanPointer = IslandPlacement.PositionFromPointer(
            new PixelPoint(double.NaN, 100.0),
            new DragAnchor(double.NaN, 2.0),
            new PixelSize(282.0, 36.0),
            WorkArea);

        Assert.True(WorkAreaGeometry.FitsWithin(nanPointer, new PixelSize(282.0, 36.0), WorkArea));

        PixelPoint emptySize = IslandPlacement.PositionFromPointer(
            new PixelPoint(5000.0, 5000.0),
            DragAnchor.Center,
            new PixelSize(0.0, 0.0),
            WorkArea);

        Assert.Equal(new PixelPoint(1920.0, 1040.0), emptySize);
    }

    [Theory]
    [InlineData(IslandDockEdge.Top, 0.0)]
    [InlineData(IslandDockEdge.Bottom, 1340.0)]
    public void Reanchor_DockedMode_RecentersAndFlushesToEdgeOnDisplayChange(
        IslandDockEdge edge,
        double expectedY)
    {
        var oldSize = new PixelSize(298.0, 40.0);
        var newSize = new PixelSize(447.0, 60.0);
        var newWorkArea = new PixelRect(0.0, 0.0, 2560.0, 1400.0);

        PixelPoint result = IslandPlacement.Reanchor(
            IslandPositionMode.Docked,
            IslandAppearance.NotchAttached,
            edge,
            new PixelPoint(100.0, 0.0),
            oldSize,
            newSize,
            newWorkArea);

        Assert.Equal((2560.0 - 447.0) / 2.0, result.X, 6);
        Assert.Equal(expectedY, result.Y, 6);
    }

    [Fact]
    public void Reanchor_FreeNotchMode_MapsHorizontalRatioAndStaysFlush()
    {
        var oldWorkArea = new PixelRect(0.0, 0.0, 1920.0, 1040.0);
        var oldSize = new PixelSize(298.0, 40.0);
        // 位于旧工作区可移动宽度的 25% 处。
        double oldX = (1920.0 - 298.0) * 0.25;

        var newWorkArea = new PixelRect(0.0, 0.0, 2880.0, 1560.0);
        var newSize = new PixelSize(447.0, 60.0);

        PixelPoint result = IslandPlacement.Reanchor(
            IslandPositionMode.Free,
            IslandAppearance.NotchAttached,
            IslandDockEdge.Bottom,
            new PixelPoint(oldX, 1000.0),
            oldSize,
            newSize,
            newWorkArea,
            oldWorkArea);

        double expectedX = (2880.0 - 447.0) * 0.25;
        Assert.Equal(expectedX, result.X, 6);
        Assert.Equal(1560.0 - 60.0, result.Y, 6);
    }

    [Fact]
    public void Reanchor_FreeFloatingMode_KeepsInsideOrClampsIntoTargetWorkArea()
    {
        var floatingSize = new PixelSize(282.0, 36.0);
        var smallerWorkArea = new PixelRect(0.0, 0.0, 1280.0, 680.0);

        PixelPoint preserved = IslandPlacement.Reanchor(
            IslandPositionMode.Free,
            IslandAppearance.FloatingIsland,
            IslandDockEdge.Top,
            new PixelPoint(300.0, 240.0),
            floatingSize,
            floatingSize,
            smallerWorkArea);
        Assert.Equal(new PixelPoint(300.0, 240.0), preserved);

        // 原坐标落在副屏或超出缩小后的主屏范围时，钳制回目标工作区。
        PixelPoint clamped = IslandPlacement.Reanchor(
            IslandPositionMode.Free,
            IslandAppearance.FloatingIsland,
            IslandDockEdge.Top,
            new PixelPoint(2400.0, 900.0),
            floatingSize,
            floatingSize,
            smallerWorkArea);
        Assert.Equal(new PixelPoint(1280.0 - 282.0, 680.0 - 36.0), clamped);
        Assert.True(WorkAreaGeometry.FitsWithin(clamped, floatingSize, smallerWorkArea));
    }

    [Fact]
    public void Reanchor_DefendsEmptyOrNonFiniteWorkArea()
    {
        var position = new PixelPoint(400.0, 300.0);
        var size = new PixelSize(282.0, 36.0);

        PixelPoint empty = IslandPlacement.Reanchor(
            IslandPositionMode.Free,
            IslandAppearance.FloatingIsland,
            IslandDockEdge.Top,
            position,
            size,
            size,
            PixelRect.Empty);
        Assert.Equal(position, empty);

        PixelPoint invalidPos = IslandPlacement.Reanchor(
            IslandPositionMode.Free,
            IslandAppearance.FloatingIsland,
            IslandDockEdge.Top,
            new PixelPoint(double.NaN, double.NegativeInfinity),
            size,
            size,
            WorkArea);
        Assert.True(WorkAreaGeometry.FitsWithin(invalidPos, size, WorkArea));
    }

    [Fact]
    public void MaxFlyoutHeightDip_ClampsAcrossStandardAndSmallScreens()
    {
        // 1080p@100%：顶部胶囊下可用空间充裕，封顶 440 DIP。
        var area1080p100 = new PixelRect(0.0, 0.0, 1920.0, 1040.0);
        var capsule1080p100 = new PixelRect(811.0, 0.0, 298.0, 40.0);
        Assert.Equal(
            440.0,
            IslandPlacement.MaxFlyoutHeightDip(capsule1080p100, area1080p100, 8.0, 1.0, IslandDockEdge.Top));

        // 1080p@150%：可用空间 948 px = 632 DIP，封顶 440 DIP。
        var area1080p150 = new PixelRect(0.0, 0.0, 1920.0, 1020.0);
        var capsule1080p150 = new PixelRect(736.5, 0.0, 447.0, 60.0);
        Assert.Equal(
            440.0,
            IslandPlacement.MaxFlyoutHeightDip(capsule1080p150, area1080p150, 12.0, 1.5, IslandDockEdge.Top));

        // 720p@150%：工作区高 660 px，胶囊占 60 px，间距 12 px → 剩余 588 px = 392 DIP < 440 DIP。
        var area720p150 = new PixelRect(0.0, 0.0, 1280.0, 660.0);
        var capsule720p150 = new PixelRect(416.5, 0.0, 447.0, 60.0);
        double max720p150 = IslandPlacement.MaxFlyoutHeightDip(
            capsule720p150, area720p150, 12.0, 1.5, IslandDockEdge.Top);
        Assert.Equal(392.0, max720p150, 6);

        // 验证用该限高生成 Flyout 后，不与胶囊重叠且完全留在工作区内。
        var flyoutSize720 = new PixelSize(400.0 * 1.5, max720p150 * 1.5);
        FlyoutPlacement placed = IslandPlacement.ResolveFlyout(
            capsule720p150, flyoutSize720, area720p150, 12.0, IslandDockEdge.Top);
        var flyoutRect = new PixelRect(
            placed.Position.X, placed.Position.Y, flyoutSize720.Width, flyoutSize720.Height);
        Assert.False(flyoutRect.IntersectsWith(capsule720p150));
        Assert.True(WorkAreaGeometry.FitsWithin(placed.Position, flyoutSize720, area720p150));
    }

    [Fact]
    public void MaxFlyoutHeightDip_RespectsTightWorkAreaBelowMinHeightAndFloorAtOne()
    {
        var tightArea = new PixelRect(0.0, 0.0, 1280.0, 420.0);
        var capsule = new PixelRect(416.5, 0.0, 447.0, 60.0);

        // (420 - 60 - 12) / 1.5 = 232 DIP < 默认最小高度 260 DIP，应优先服从可用高度。
        double tightDip = IslandPlacement.MaxFlyoutHeightDip(
            capsule, tightArea, 12.0, 1.5, IslandDockEdge.Top);
        Assert.Equal(232.0, tightDip, 6);

        // 极端狭小空间仍保持 >= 1.0 下限，同时非法输入不抛异常。
        var tinyArea = new PixelRect(0.0, 0.0, 400.0, 50.0);
        Assert.Equal(1.0, IslandPlacement.MaxFlyoutHeightDip(capsule, tinyArea, 12.0, 1.5, IslandDockEdge.Top));
        Assert.Equal(440.0, IslandPlacement.MaxFlyoutHeightDip(capsule, PixelRect.Empty, double.NaN, 0.0));
    }
}
