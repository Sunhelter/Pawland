using Pawland.Core.Forms;

namespace Pawland.Tests;

/// <summary>
/// 轮廓换算：视图的局部 DIP 包围盒要能准确落到屏幕物理像素上，否则穿透边界会和画面错位（ADR-0002、ADR-0003）。
/// </summary>
public sealed class OutlineComposerTests
{
    private static readonly IReadOnlyList<PixelRect> LocalBounds =
    [
        new(28.0, 6.0, 64.0, 62.0),
        new(28.0, 56.0, 64.0, 52.0),
    ];

    [Fact]
    public void ToScreen_AtUnitScale_OnlyOffsetsByWindowOrigin()
    {
        var origin = new PixelPoint(1200.0, 800.0);

        IReadOnlyList<PixelRect> screen = OutlineComposer.ToScreen(LocalBounds, origin, 1.0);

        Assert.Equal(new PixelRect(1228.0, 806.0, 64.0, 62.0), screen[0]);
        Assert.Equal(new PixelRect(1228.0, 856.0, 64.0, 52.0), screen[1]);
    }

    [Fact]
    public void ToScreen_ScalesBoundsAtHigherDpi()
    {
        var origin = new PixelPoint(100.0, 50.0);

        IReadOnlyList<PixelRect> screen = OutlineComposer.ToScreen(LocalBounds, origin, 1.5);

        Assert.Equal(new PixelRect(142.0, 59.0, 96.0, 93.0), screen[0]);
    }

    [Fact]
    public void ToScreen_WithEmptyInput_ReturnsEmptyList()
    {
        Assert.Empty(OutlineComposer.ToScreen([], new PixelPoint(0.0, 0.0), 1.0));
    }

    [Fact]
    public void ToScreen_LeavesEmptyRectEntriesAsEmpty()
    {
        IReadOnlyList<PixelRect> screen = OutlineComposer.ToScreen([PixelRect.Empty], new PixelPoint(0.0, 0.0), 2.0);

        Assert.Single(screen);
        Assert.True(screen[0].IsEmpty);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    public void ToScreen_RejectsInvalidScale(double scale)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => OutlineComposer.ToScreen(LocalBounds, new PixelPoint(0.0, 0.0), scale));
    }

    [Fact]
    public void ToScreen_WithNullBounds_Throws()
    {
        Assert.Throws<ArgumentNullException>(
            () => OutlineComposer.ToScreen(null!, new PixelPoint(0.0, 0.0), 1.0));
    }
}
