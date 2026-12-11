using Pawland.Core.Forms;

namespace Pawland.Tests;

/// <summary>
/// 灵动岛四边停靠、两种收起态外观与 Flyout 自动弹出方向（ADR-0002、ADR-0006）。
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
            CapsuleSize, WorkArea, IslandDockEdge.Top, IslandAppearance.FloatingIsland, 8.0);

        Assert.Equal(new PixelPoint(892.0, 8.0), position);
    }

    [Fact]
    public void CapsuleFor_BottomFloating_StaysInsideWorkArea()
    {
        PixelPoint position = IslandPlacement.CapsuleFor(
            CapsuleSize, WorkArea, IslandDockEdge.Bottom, IslandAppearance.FloatingIsland, 8.0);

        Assert.Equal(new PixelPoint(892.0, 996.0), position);
    }

    [Fact]
    public void CapsuleFor_LeftAndRightFloating_CenterVertically()
    {
        PixelPoint left = IslandPlacement.CapsuleFor(
            CapsuleSize, WorkArea, IslandDockEdge.Left, IslandAppearance.FloatingIsland, 8.0);
        PixelPoint right = IslandPlacement.CapsuleFor(
            CapsuleSize, WorkArea, IslandDockEdge.Right, IslandAppearance.FloatingIsland, 8.0);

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
            CapsuleSize, WorkArea, IslandDockEdge.Top, IslandAppearance.FloatingIsland, margin));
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
    public void ResolveFlyout_WithoutDockEdge_OpensDownInUpperHalfAndUpInLowerHalf()
    {
        var upper = new PixelRect(892.0, 300.0, CapsuleSize.Width, CapsuleSize.Height);
        var center = new PixelRect(892.0, 502.0, CapsuleSize.Width, CapsuleSize.Height);
        var lower = new PixelRect(892.0, 700.0, CapsuleSize.Width, CapsuleSize.Height);

        FlyoutPlacement upperPlacement = IslandPlacement.ResolveFlyout(upper, FlyoutSize, WorkArea, 8.0);
        FlyoutPlacement centerPlacement = IslandPlacement.ResolveFlyout(center, FlyoutSize, WorkArea, 8.0);
        FlyoutPlacement lowerPlacement = IslandPlacement.ResolveFlyout(lower, FlyoutSize, WorkArea, 8.0);

        Assert.Equal(FlyoutDirection.Down, upperPlacement.Direction);
        Assert.Equal(new PixelPoint(780.0, 344.0), upperPlacement.Position);

        Assert.Equal(FlyoutDirection.Down, centerPlacement.Direction);
        Assert.Equal(new PixelPoint(780.0, 546.0), centerPlacement.Position);

        Assert.Equal(FlyoutDirection.Up, lowerPlacement.Direction);
        Assert.Equal(new PixelPoint(780.0, 460.0), lowerPlacement.Position);
    }

    [Fact]
    public void ResolveFlyout_WithEmptyCapsule_FallsBackToTopCenter()
    {
        FlyoutPlacement placement = IslandPlacement.ResolveFlyout(PixelRect.Empty, FlyoutSize, WorkArea, 8.0);

        Assert.Equal(FlyoutDirection.Down, placement.Direction);
        Assert.Equal(IslandPlacement.CapsuleTopCenter(FlyoutSize, WorkArea), placement.Position);
    }

    [Fact]
    public void SwitchSizeCentered_PreservesCenterAndClampsToWorkArea()
    {
        var notchSize = new PixelSize(298.0, 40.0);
        var floatingSize = new PixelSize(282.0, 36.0);

        PixelPoint switched = IslandPlacement.SwitchSizeCentered(
            new PixelPoint(811.0, 500.0),
            notchSize,
            floatingSize,
            WorkArea);

        Assert.Equal(new PixelPoint(819.0, 502.0), switched);

        PixelPoint clamped = IslandPlacement.SwitchSizeCentered(
            new PixelPoint(1900.0, 1020.0),
            floatingSize,
            notchSize,
            WorkArea);

        Assert.True(WorkAreaGeometry.FitsWithin(clamped, notchSize, WorkArea));
    }

    [Fact]
    public void FlushAlongHorizontalEdge_KeepsHorizontalCenterAndClamps()
    {
        var notchSize = new PixelSize(298.0, 40.0);
        var floatingSize = new PixelSize(282.0, 36.0);

        PixelPoint top = IslandPlacement.FlushAlongHorizontalEdge(
            new PixelPoint(300.0, 5.0),
            floatingSize,
            notchSize,
            WorkArea,
            IslandDockEdge.Top);

        Assert.Equal(new PixelPoint(292.0, 0.0), top);

        PixelPoint clampedBottom = IslandPlacement.FlushAlongHorizontalEdge(
            new PixelPoint(1900.0, 1000.0),
            floatingSize,
            notchSize,
            WorkArea,
            IslandDockEdge.Bottom);

        Assert.Equal(new PixelPoint(1622.0, 1000.0), clampedBottom);
    }
}
