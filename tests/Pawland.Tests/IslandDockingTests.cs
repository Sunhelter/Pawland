using Pawland.Core.Forms;

namespace Pawland.Tests;

/// <summary>
/// 灵动岛拖拽释放后的停靠判定（ADR-0002 / ADR-0006）：仅顶边与底边触发刘海吸附、自由移动与阈值校验。
/// </summary>
public sealed class IslandDockingTests
{
    private static readonly PixelRect WorkArea = new(0.0, 0.0, 1920.0, 1040.0);
    private static readonly PixelSize FloatingSize = new(282.0, 36.0);
    private static readonly PixelSize NotchSize = new(298.0, 40.0);

    [Fact]
    public void DefaultSnapThresholdDip_IsTwentyFive()
        => Assert.Equal(25.0, IslandDocking.DefaultSnapThresholdDip);

    [Fact]
    public void Resolve_ReleasedNearLeftOrRightEdge_StaysFreeUntilVerticalLayoutExists()
    {
        IslandDockPlacement left = IslandDocking.Resolve(
            new PixelPoint(4.0, 400.0), FloatingSize, WorkArea, 8.0, NotchSize);
        IslandDockPlacement right = IslandDocking.Resolve(
            new PixelPoint(1636.0, 400.0), FloatingSize, WorkArea, 8.0, NotchSize);

        Assert.Equal(IslandPositionMode.Free, left.Mode);
        Assert.Equal(IslandPositionMode.Free, right.Mode);
    }

    [Fact]
    public void Resolve_ReleasedWithinThresholdNearTopEdge_DocksFlushAsNotch()
    {
        var position = new PixelPoint(420.0, 8.0);

        IslandDockPlacement result = IslandDocking.Resolve(
            position, FloatingSize, WorkArea, 8.0, NotchSize);

        Assert.Equal(IslandPositionMode.Docked, result.Mode);
        Assert.Equal(IslandDockEdge.Top, result.Edge);
        Assert.Equal(new PixelPoint(811.0, 0.0), result.Position);
    }

    [Fact]
    public void Resolve_ReleasedWithinThresholdNearTopEdge_KeepsHorizontalPositionWhenFree()
    {
        var position = new PixelPoint(300.0, 6.0);

        IslandDockPlacement result = IslandDocking.Resolve(
            position, FloatingSize, WorkArea, 8.0, NotchSize, centerAlongEdge: false);

        Assert.Equal(IslandPositionMode.Docked, result.Mode);
        Assert.Equal(IslandDockEdge.Top, result.Edge);
        Assert.Equal(new PixelPoint(292.0, 0.0), result.Position);
    }

    [Fact]
    public void Resolve_ReleasedWithinThresholdNearBottomEdge_DocksFlushWithNotchSize()
    {
        var position = new PixelPoint(840.0, 998.0);

        IslandDockPlacement result = IslandDocking.Resolve(
            position, FloatingSize, WorkArea, 8.0, NotchSize);

        Assert.Equal(IslandPositionMode.Docked, result.Mode);
        Assert.Equal(IslandDockEdge.Bottom, result.Edge);
        Assert.Equal(new PixelPoint(811.0, 1000.0), result.Position);
    }

    [Fact]
    public void Resolve_ReleasedBeyondThreshold_StaysFreeAndClamped()
    {
        var position = new PixelPoint(700.0, 500.0);

        IslandDockPlacement result = IslandDocking.Resolve(
            position, FloatingSize, WorkArea, 8.0, NotchSize);

        Assert.Equal(IslandPositionMode.Free, result.Mode);
        Assert.Equal(position, result.Position);
    }

    [Fact]
    public void Resolve_WithZeroThreshold_OnlyDocksAtExactEdge()
    {
        var onePixelAway = new PixelPoint(800.0, 1.0);
        IslandDockPlacement miss = IslandDocking.Resolve(
            onePixelAway, FloatingSize, WorkArea, 0.0, NotchSize);
        Assert.Equal(IslandPositionMode.Free, miss.Mode);

        var flush = new PixelPoint(800.0, 0.0);
        IslandDockPlacement hit = IslandDocking.Resolve(
            flush, FloatingSize, WorkArea, 0.0, NotchSize);
        Assert.Equal(IslandPositionMode.Docked, hit.Mode);
        Assert.Equal(IslandDockEdge.Top, hit.Edge);
    }

    [Fact]
    public void Resolve_ReleasedOutsideWorkAreaBeyondThreshold_ClampsIntoWorkArea()
    {
        var position = new PixelPoint(1600.0, 980.0);

        IslandDockPlacement result = IslandDocking.Resolve(
            position, FloatingSize, WorkArea, 8.0, NotchSize);

        Assert.Equal(IslandPositionMode.Free, result.Mode);
        Assert.True(WorkAreaGeometry.FitsWithin(result.Position, FloatingSize, WorkArea));
    }

    [Fact]
    public void Resolve_NearestVerticalEdgeWins()
    {
        // 左下角：即使贴近左边，也按底边吸附成底部刘海。
        var position = new PixelPoint(4.0, 1002.0);

        IslandDockPlacement result = IslandDocking.Resolve(
            position, FloatingSize, WorkArea, 8.0, NotchSize);

        Assert.Equal(IslandPositionMode.Docked, result.Mode);
        Assert.Equal(IslandDockEdge.Bottom, result.Edge);
    }

    [Theory]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    public void Resolve_RejectsInvalidThreshold(double threshold)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => IslandDocking.Resolve(
            new PixelPoint(100.0, 100.0),
            FloatingSize,
            WorkArea,
            threshold,
            NotchSize));
    }
}
