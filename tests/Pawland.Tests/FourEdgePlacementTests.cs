using Pawland.Core.Forms;

namespace Pawland.Tests;

/// <summary>
/// 灵动岛四边停靠、两种收起态外观与 Flyout 自动弹出方向（ADR-0002 / ADR-0006 变更记录）。
/// </summary>
public sealed class FourEdgePlacementTests
{
    private static readonly PixelRect WorkArea = new(0.0, 0.0, 1920.0, 1040.0);
    private static readonly PixelSize CapsuleSize = new(136.0, 36.0);
    private static readonly PixelSize FlyoutSize = new(360.0, 232.0);

    [Fact]
    public void CapsuleFor_TopFloating_UsesConfiguredMargin()
    {
        PixelPoint position = IslandPlacement.CapsuleFor(
            CapsuleSize, WorkArea, IslandDockEdge.Top, IslandAppearance.FloatingCapsule, 8.0);

        Assert.Equal(new PixelPoint(892.0, 8.0), position);
    }

    [Fact]
    public void CapsuleFor_BottomFloating_StaysInsideWorkArea()
    {
        PixelPoint position = IslandPlacement.CapsuleFor(
            CapsuleSize, WorkArea, IslandDockEdge.Bottom, IslandAppearance.FloatingCapsule, 8.0);

        Assert.Equal(new PixelPoint(892.0, 996.0), position);
    }

    [Fact]
    public void CapsuleFor_LeftAndRightFloating_CenterVertically()
    {
        PixelPoint left = IslandPlacement.CapsuleFor(
            CapsuleSize, WorkArea, IslandDockEdge.Left, IslandAppearance.FloatingCapsule, 8.0);
        PixelPoint right = IslandPlacement.CapsuleFor(
            CapsuleSize, WorkArea, IslandDockEdge.Right, IslandAppearance.FloatingCapsule, 8.0);

        Assert.Equal(new PixelPoint(8.0, 502.0), left);
        Assert.Equal(new PixelPoint(1776.0, 502.0), right);
    }

    [Fact]
    public void CapsuleFor_NotchAttached_FlushesToEdgeRegardlessOfMargin()
    {
        PixelPoint top = IslandPlacement.CapsuleFor(
            CapsuleSize, WorkArea, IslandDockEdge.Top, IslandAppearance.NotchAttached, 128.0);
        PixelPoint left = IslandPlacement.CapsuleFor(
            CapsuleSize, WorkArea, IslandDockEdge.Left, IslandAppearance.NotchAttached, 128.0);

        Assert.Equal(new PixelPoint(892.0, 0.0), top);
        Assert.Equal(new PixelPoint(0.0, 502.0), left);
    }

    [Theory]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void CapsuleFor_RejectsInvalidMargin(double margin)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => IslandPlacement.CapsuleFor(
            CapsuleSize, WorkArea, IslandDockEdge.Top, IslandAppearance.FloatingCapsule, margin));
    }

    [Fact]
    public void ResolveFlyout_TopDock_OpensDown()
    {
        var capsule = new PixelRect(892.0, 0.0, CapsuleSize.Width, CapsuleSize.Height);

        FlyoutPlacement placement = IslandPlacement.ResolveFlyout(capsule, FlyoutSize, WorkArea, 8.0, IslandDockEdge.Top);

        Assert.Equal(FlyoutDirection.Down, placement.Direction);
        Assert.Equal(new PixelPoint(780.0, 44.0), placement.Position);
    }

    [Fact]
    public void ResolveFlyout_BottomDock_OpensUp()
    {
        var capsule = new PixelRect(892.0, 1004.0, CapsuleSize.Width, CapsuleSize.Height);

        FlyoutPlacement placement = IslandPlacement.ResolveFlyout(capsule, FlyoutSize, WorkArea, 8.0, IslandDockEdge.Bottom);

        Assert.Equal(FlyoutDirection.Up, placement.Direction);
        Assert.Equal(new PixelPoint(780.0, 764.0), placement.Position);
    }

    [Fact]
    public void ResolveFlyout_LeftDock_OpensRight()
    {
        var capsule = new PixelRect(0.0, 502.0, CapsuleSize.Width, CapsuleSize.Height);

        FlyoutPlacement placement = IslandPlacement.ResolveFlyout(capsule, FlyoutSize, WorkArea, 8.0, IslandDockEdge.Left);

        Assert.Equal(FlyoutDirection.Right, placement.Direction);
        Assert.Equal(new PixelPoint(144.0, 404.0), placement.Position);
    }

    [Fact]
    public void ResolveFlyout_RightDock_OpensLeft()
    {
        var capsule = new PixelRect(1784.0, 502.0, CapsuleSize.Width, CapsuleSize.Height);

        FlyoutPlacement placement = IslandPlacement.ResolveFlyout(capsule, FlyoutSize, WorkArea, 8.0, IslandDockEdge.Right);

        Assert.Equal(FlyoutDirection.Left, placement.Direction);
        Assert.Equal(new PixelPoint(1416.0, 404.0), placement.Position);
    }

    [Fact]
    public void ResolveFlyout_WhenPreferredDirectionHasNoSpace_PicksRoomiestDirection()
    {
        var shortWorkArea = new PixelRect(0.0, 0.0, 1920.0, 260.0);
        var capsule = new PixelRect(892.0, 0.0, CapsuleSize.Width, CapsuleSize.Height);

        FlyoutPlacement placement = IslandPlacement.ResolveFlyout(
            capsule, FlyoutSize, shortWorkArea, 8.0, IslandDockEdge.Top);

        Assert.Equal(FlyoutDirection.Right, placement.Direction);
        Assert.True(WorkAreaGeometry.FitsWithin(placement.Position, FlyoutSize, shortWorkArea));
    }

    [Fact]
    public void ResolveFlyout_ClampsIntoWorkArea()
    {
        var capsule = new PixelRect(1880.0, 0.0, CapsuleSize.Width, CapsuleSize.Height);

        FlyoutPlacement placement = IslandPlacement.ResolveFlyout(capsule, FlyoutSize, WorkArea, 8.0, IslandDockEdge.Top);

        Assert.Equal(FlyoutDirection.Down, placement.Direction);
        Assert.True(WorkAreaGeometry.FitsWithin(placement.Position, FlyoutSize, WorkArea));
        Assert.Equal(1560.0, placement.Position.X);
    }

    [Fact]
    public void ResolveFlyout_WithoutDockEdge_ChoosesDirectionBySpace()
    {
        var capsule = new PixelRect(892.0, 700.0, CapsuleSize.Width, CapsuleSize.Height);

        FlyoutPlacement placement = IslandPlacement.ResolveFlyout(capsule, FlyoutSize, WorkArea, 8.0);

        // 没有停靠边时按剩余空间从大到小选：左右两侧都比上下更宽裕。
        Assert.Equal(FlyoutDirection.Right, placement.Direction);
        Assert.Equal(new PixelPoint(1036.0, 602.0), placement.Position);
    }

    [Fact]
    public void ResolveFlyout_WithEmptyCapsule_FallsBackToTopCenter()
    {
        FlyoutPlacement placement = IslandPlacement.ResolveFlyout(PixelRect.Empty, FlyoutSize, WorkArea, 8.0);

        Assert.Equal(FlyoutDirection.Down, placement.Direction);
        Assert.Equal(IslandPlacement.CapsuleTopCenter(FlyoutSize, WorkArea), placement.Position);
    }

    [Fact]
    public void BottomEdgeHit_FormsIslandAndCentersOnWorkArea()
    {
        var window = new PixelRect(300.0, 1000.0, 200.0, 200.0);

        var options = new SnapOptions(SnapEdges.Bottom, SnapOptions.DefaultThresholdDip);
        SnapEvaluation result = SnapEvaluator.Evaluate(
            new PixelPoint(400.0, 1040.0),
            window,
            WorkArea,
            options,
            new PixelSize(120.0, 36.0));

        Assert.Equal(SnapEdges.Bottom, result.Edge);
        Assert.True(result.FormsIsland);
        Assert.Equal(new PixelPoint(900.0, 1004.0), result.Position);
    }

    [Fact]
    public void BottomEdgeBeyondThreshold_Misses()
    {
        var window = new PixelRect(300.0, 1065.0, 200.0, 200.0);

        var options = new SnapOptions(SnapEdges.Bottom, SnapOptions.DefaultThresholdDip);
        SnapEvaluation result = SnapEvaluator.Evaluate(
            new PixelPoint(400.0, 1065.0), window, WorkArea, options);

        Assert.Equal(SnapEvaluation.Miss, result);
    }

    [Fact]
    public void SnapEdges_Bottom_IsOptInUntilAppAdapts()
    {
        SnapOptions options = SnapOptions.Default;

        // 默认拖拽不会突然在底边成岛，符合 App 当前仅适配顶边 Flyout 的现状。
        Assert.False(options.Allows(SnapEdges.Bottom));
        Assert.True(options.Allows(SnapEdges.All));
        Assert.True(new SnapOptions(SnapEdges.Bottom, SnapOptions.DefaultThresholdDip).Allows(SnapEdges.Bottom));
    }
}
