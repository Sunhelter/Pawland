using Pawland.Core.Forms;

namespace Pawland.Tests;

/// <summary>
/// 工作区几何纯函数：边界钳制与自由态默认落点（主屏右下角）。
/// </summary>
public sealed class WorkAreaGeometryTests
{
    private static readonly PixelRect WorkArea = new(0.0, 0.0, 1920.0, 1040.0);
    private static readonly PixelSize WindowSize = new(200.0, 200.0);

    [Fact]
    public void ClampToWorkArea_PullsBackIntoBounds()
    {
        PixelPoint clamped = WorkAreaGeometry.ClampToWorkArea(
            new PixelPoint(2000.0, 1200.0),
            WindowSize,
            WorkArea);

        Assert.Equal(new PixelPoint(1720.0, 840.0), clamped);
    }

    [Fact]
    public void ClampToWorkArea_LeavesInsidePositionUnchanged()
    {
        var inside = new PixelPoint(300.0, 400.0);

        PixelPoint clamped = WorkAreaGeometry.ClampToWorkArea(inside, WindowSize, WorkArea);

        Assert.Equal(inside, clamped);
    }

    [Fact]
    public void ClampToWorkArea_HandlesNegativeOrigin()
    {
        PixelPoint clamped = WorkAreaGeometry.ClampToWorkArea(
            new PixelPoint(-50.0, -50.0),
            WindowSize,
            WorkArea);

        Assert.Equal(new PixelPoint(0.0, 0.0), clamped);
    }

    [Fact]
    public void ClampToWorkArea_WindowLargerThanArea_PinsToTopLeft()
    {
        var oversized = new PixelSize(2000.0, 2000.0);

        PixelPoint clamped = WorkAreaGeometry.ClampToWorkArea(
            new PixelPoint(100.0, 100.0),
            oversized,
            WorkArea);

        Assert.Equal(new PixelPoint(0.0, 0.0), clamped);
    }

    [Fact]
    public void ClampToWorkArea_EmptyWorkArea_ReturnsInput()
    {
        var position = new PixelPoint(500.0, 500.0);

        PixelPoint clamped = WorkAreaGeometry.ClampToWorkArea(position, WindowSize, PixelRect.Empty);

        Assert.Equal(position, clamped);
    }

    [Fact]
    public void DefaultFreePosition_PlacesAtBottomRight()
    {
        PixelPoint position = WorkAreaGeometry.DefaultFreePosition(WindowSize, WorkArea);

        Assert.Equal(new PixelPoint(1720.0, 840.0), position);
    }

    [Fact]
    public void DefaultFreePosition_AppliesMargin()
    {
        PixelPoint position = WorkAreaGeometry.DefaultFreePosition(WindowSize, WorkArea, marginPixels: 24.0);

        Assert.Equal(new PixelPoint(1696.0, 816.0), position);
    }

    [Fact]
    public void DefaultFreePosition_OffsetsWithWorkAreaOrigin()
    {
        // 副屏的 rcWork 原点不在 (0,0)：落点必须跟随工作区，而不是回落到主屏坐标。
        var secondary = new PixelRect(1920.0, -200.0, 1280.0, 920.0);

        PixelPoint position = WorkAreaGeometry.DefaultFreePosition(WindowSize, secondary);

        Assert.Equal(new PixelPoint(3000.0, 520.0), position);
    }

    [Theory]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void DefaultFreePosition_WithInvalidMargin_Throws(double margin)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => WorkAreaGeometry.DefaultFreePosition(WindowSize, WorkArea, marginPixels: margin));
    }

    [Fact]
    public void ClampToWorkArea_WithNonFinitePosition_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => WorkAreaGeometry.ClampToWorkArea(
                new PixelPoint(double.NaN, 0.0),
                WindowSize,
                WorkArea));
    }

    [Fact]
    public void FitsWithin_ReturnsTrueForFullyVisibleWindow()
    {
        Assert.True(WorkAreaGeometry.FitsWithin(new PixelPoint(100.0, 100.0), WindowSize, WorkArea));
    }

    [Fact]
    public void FitsWithin_ReturnsFalseWhenPartiallyOutside()
    {
        // 可容忍的越界是 1 像素，超出这个范围才算落到工作区之外。
        Assert.False(WorkAreaGeometry.FitsWithin(new PixelPoint(1730.0, 100.0), WindowSize, WorkArea));
    }

    [Fact]
    public void FitsWithin_ToleratesRoundingError()
    {
        Assert.True(WorkAreaGeometry.FitsWithin(new PixelPoint(-0.5, -0.5), WindowSize, WorkArea));
    }

    [Fact]
    public void FitsWithin_WithEmptyWorkArea_ReturnsFalse()
    {
        Assert.False(WorkAreaGeometry.FitsWithin(new PixelPoint(0.0, 0.0), WindowSize, PixelRect.Empty));
    }

    [Fact]
    public void TopCenter_CentersHorizontallyOnTopEdge()
    {
        PixelPoint position = WorkAreaGeometry.TopCenter(WindowSize, WorkArea);

        Assert.Equal(new PixelPoint(860.0, 0.0), position);
    }

    [Fact]
    public void IntersectsWith_DetectsOverlap()
    {
        var monitor = new PixelRect(0.0, 0.0, 1920.0, 1080.0);
        var fullScreen = new PixelRect(0.0, 0.0, 1920.0, 1080.0);

        Assert.True(monitor.IntersectsWith(fullScreen));
    }

    [Fact]
    public void IntersectsWith_AdjacentRectanglesDoNotOverlap()
    {
        var left = new PixelRect(0.0, 0.0, 1920.0, 1080.0);
        var right = new PixelRect(1920.0, 0.0, 1920.0, 1080.0);

        Assert.False(left.IntersectsWith(right));
    }

    [Fact]
    public void IntersectsWith_WithEmptyRect_ReturnsFalse()
    {
        Assert.False(PixelRect.Empty.IntersectsWith(new PixelRect(0.0, 0.0, 10.0, 10.0)));
    }
}
