using Pawland.Core.Forms;

namespace Pawland.Tests;

/// <summary>
/// 灵动岛拖拽释放后的停靠判定（ADR-0002 / ADR-0006）：四边停靠、留白与自由移动。
/// </summary>
public sealed class IslandDockingTests
{
    private static readonly PixelRect WorkArea = new(0.0, 0.0, 1920.0, 1040.0);
    private static readonly PixelSize CapsuleSize = new(238.0, 36.0);

    [Fact]
    public void Resolve_ReleasedNearLeftEdge_DocksLeftWithFloatingMargin()
    {
        var position = new PixelPoint(10.0, 400.0);

        IslandDockPlacement result = IslandDocking.Resolve(
            position, CapsuleSize, WorkArea, IslandAppearance.FloatingCapsule, 8.0, 24.0);

        Assert.Equal(IslandPositionMode.Docked, result.Mode);
        Assert.Equal(IslandDockEdge.Left, result.Edge);
        Assert.Equal(new PixelPoint(8.0, 502.0), result.Position);
    }

    [Fact]
    public void Resolve_ReleasedNearBottomEdge_NotchFlushesToEdge()
    {
        var position = new PixelPoint(840.0, 1010.0);

        IslandDockPlacement result = IslandDocking.Resolve(
            position, CapsuleSize, WorkArea, IslandAppearance.NotchAttached, 32.0, 24.0);

        Assert.Equal(IslandPositionMode.Docked, result.Mode);
        Assert.Equal(IslandDockEdge.Bottom, result.Edge);
        Assert.Equal(new PixelPoint(841.0, 1004.0), result.Position);
    }

    [Fact]
    public void Resolve_ReleasedInMiddle_StaysFreeAndClamped()
    {
        var position = new PixelPoint(700.0, 500.0);

        IslandDockPlacement result = IslandDocking.Resolve(
            position, CapsuleSize, WorkArea, IslandAppearance.FloatingCapsule, 8.0, 24.0);

        Assert.Equal(IslandPositionMode.Free, result.Mode);
        Assert.Equal(position, result.Position);
    }

    [Fact]
    public void Resolve_ReleasedOutsideWorkArea_ClampsIntoWorkArea()
    {
        var position = new PixelPoint(1900.0, 1030.0);

        IslandDockPlacement result = IslandDocking.Resolve(
            position, CapsuleSize, WorkArea, IslandAppearance.FloatingCapsule, 8.0, 24.0);

        // 右下角都在阈值外，按自由模式处理并钳制回工作区。
        Assert.Equal(IslandPositionMode.Free, result.Mode);
        Assert.True(WorkAreaGeometry.FitsWithin(result.Position, CapsuleSize, WorkArea));
    }

    [Fact]
    public void Resolve_NearestEdgeWins()
    {
        // 左下角：到左边缘 4，到下边缘 2，应贴下边。
        var position = new PixelPoint(4.0, 1002.0);

        IslandDockPlacement result = IslandDocking.Resolve(
            position, CapsuleSize, WorkArea, IslandAppearance.FloatingCapsule, 8.0, 24.0);

        Assert.Equal(IslandDockEdge.Bottom, result.Edge);
    }

    [Theory]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    public void Resolve_RejectsInvalidThreshold(double threshold)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => IslandDocking.Resolve(
            new PixelPoint(100.0, 100.0),
            CapsuleSize,
            WorkArea,
            IslandAppearance.FloatingCapsule,
            8.0,
            threshold));
    }
}
