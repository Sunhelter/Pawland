using Pawland.Core.Forms;

namespace Pawland.Tests;

/// <summary>
/// 吸附评估纯函数（ADR-0002）：以指针位置判定命中、以窗口矩形计算落点，
/// 覆盖顶边成岛、左右仅贴边对齐、四角顶边优先、阈值边界与跨轴交集约束。
/// </summary>
public sealed class SnapEvaluatorTests
{
    private static readonly PixelRect WorkArea = new(0.0, 0.0, 1920.0, 1040.0);
    private static readonly PixelSize WindowSize = new(200.0, 200.0);

    [Fact]
    public void TopEdgeWithinThreshold_HitsAndFormsIsland()
    {
        var window = new PixelRect(300.0, 10.0, WindowSize.Width, WindowSize.Height);

        SnapEvaluation result = SnapEvaluator.Evaluate(new PixelPoint(400.0, 10.0), window, WorkArea, SnapOptions.Default);

        Assert.True(result.IsHit);
        Assert.True(result.FormsIsland);
        Assert.False(result.IsEdgeAlignment);
        Assert.Equal(SnapEdges.Top, result.Edge);

        // 成岛后贴在顶边、水平居中于工作区中轴：1920 / 2 - 200 / 2 = 860。
        Assert.Equal(new PixelPoint(860.0, 0.0), result.Position);
    }

    [Fact]
    public void TopEdgeHit_WhenWindowAlreadyPushedAboveWorkArea()
    {
        // 回归用例：用户抓住窗口偏下位置（抓点距上沿 100 px）把指针推到屏幕顶边，
        // 窗口上沿已经是 -100。命中判定必须看指针，否则越界越远反而判为未命中。
        var window = new PixelRect(300.0, -100.0, WindowSize.Width, WindowSize.Height);

        SnapEvaluation result = SnapEvaluator.Evaluate(new PixelPoint(400.0, 0.0), window, WorkArea, SnapOptions.Default);

        Assert.Equal(SnapEdges.Top, result.Edge);
        Assert.Equal(new PixelPoint(860.0, 0.0), result.Position);
    }

    [Theory]
    [InlineData(-20.0)]
    [InlineData(0.0)]
    [InlineData(24.0)]
    public void TopEdgeAtOrInsideThreshold_Hits(double pointerY)
    {
        var window = new PixelRect(300.0, pointerY, WindowSize.Width, WindowSize.Height);

        SnapEvaluation result = SnapEvaluator.Evaluate(
            new PixelPoint(400.0, pointerY),
            window,
            WorkArea,
            SnapOptions.Default);

        Assert.Equal(SnapEdges.Top, result.Edge);
    }

    [Fact]
    public void TopEdgeBeyondThreshold_Misses()
    {
        var window = new PixelRect(300.0, 25.0, WindowSize.Width, WindowSize.Height);

        SnapEvaluation result = SnapEvaluator.Evaluate(new PixelPoint(400.0, 25.0), window, WorkArea, SnapOptions.Default);

        Assert.False(result.IsHit);
        Assert.Equal(SnapEdges.None, result.Edge);
        Assert.Equal(SnapEvaluation.Miss, result);
    }

    [Fact]
    public void TopEdgeFarOutsideWorkArea_Misses()
    {
        var window = new PixelRect(300.0, -160.0, WindowSize.Width, WindowSize.Height);

        SnapEvaluation result = SnapEvaluator.Evaluate(new PixelPoint(400.0, -160.0), window, WorkArea, SnapOptions.Default);

        Assert.False(result.IsHit);
    }

    [Fact]
    public void TopHit_RequiresPointerWithinHorizontalSpan()
    {
        // 指针在横向已经离开工作区：即使纵向贴近顶边也不能判成顶边命中，
        // 没有跨轴交集约束时这里会被误判为成岛。
        var window = new PixelRect(-40.0, 10.0, WindowSize.Width, WindowSize.Height);

        SnapEvaluation result = SnapEvaluator.Evaluate(new PixelPoint(-10.0, 5.0), window, WorkArea, SnapOptions.Default);

        Assert.NotEqual(SnapEdges.Top, result.Edge);

        // 该位置横向确实贴着左边框，退化为贴边对齐是预期行为。
        Assert.Equal(SnapEdges.Left, result.Edge);
    }

    [Fact]
    public void TopHit_ClampsWhenWindowWiderThanWorkArea()
    {
        var narrowArea = new PixelRect(0.0, 0.0, 100.0, 100.0);
        var window = new PixelRect(0.0, 5.0, 200.0, 200.0);

        SnapEvaluation result = SnapEvaluator.Evaluate(
            new PixelPoint(50.0, 5.0),
            window,
            narrowArea,
            SnapOptions.Default);

        Assert.Equal(SnapEdges.Top, result.Edge);
        Assert.Equal(new PixelPoint(0.0, 0.0), result.Position);
    }

    [Fact]
    public void TopHit_UsesSettledSizeForCentering()
    {
        // 岛窗比小猫本体窗窄：落点要按岛窗宽度居中，而不是按拖拽窗口宽度。
        var window = new PixelRect(300.0, 10.0, WindowSize.Width, WindowSize.Height);
        var islandSize = new PixelSize(120.0, 36.0);

        SnapEvaluation result = SnapEvaluator.Evaluate(
            new PixelPoint(400.0, 10.0),
            window,
            WorkArea,
            SnapOptions.Default,
            islandSize);

        // 1920 / 2 - 120 / 2 = 900。
        Assert.Equal(new PixelPoint(900.0, 0.0), result.Position);
    }

    [Theory]
    [InlineData(0.0, 36.0)]
    [InlineData(120.0, 0.0)]
    [InlineData(-10.0, 36.0)]
    public void TopHit_WithEmptySettledSize_FallsBackToWindowBoundsSize(double width, double height)
    {
        var window = new PixelRect(300.0, 10.0, WindowSize.Width, WindowSize.Height);

        SnapEvaluation result = SnapEvaluator.Evaluate(
            new PixelPoint(400.0, 10.0),
            window,
            WorkArea,
            SnapOptions.Default,
            new PixelSize(width, height));

        // settledSize 为空时回退到 windowBounds.Size（200x200）：1920 / 2 - 200 / 2 = 860。
        Assert.Equal(SnapEdges.Top, result.Edge);
        Assert.Equal(new PixelPoint(860.0, 0.0), result.Position);
    }

    [Fact]
    public void LeftEdgeWithinThreshold_AlignsWithoutFormChange()
    {
        var window = new PixelRect(10.0, 500.0, WindowSize.Width, WindowSize.Height);

        SnapEvaluation result = SnapEvaluator.Evaluate(new PixelPoint(10.0, 600.0), window, WorkArea, SnapOptions.Default);

        Assert.True(result.IsHit);
        Assert.False(result.FormsIsland);
        Assert.True(result.IsEdgeAlignment);
        Assert.Equal(SnapEdges.Left, result.Edge);
        Assert.Equal(new PixelPoint(0.0, 500.0), result.Position);
    }

    [Fact]
    public void RightEdgeWithinThreshold_AlignsWithoutFormChange()
    {
        var window = new PixelRect(1710.0, 500.0, WindowSize.Width, WindowSize.Height);

        SnapEvaluation result = SnapEvaluator.Evaluate(new PixelPoint(1910.0, 600.0), window, WorkArea, SnapOptions.Default);

        Assert.True(result.IsHit);
        Assert.False(result.FormsIsland);
        Assert.Equal(SnapEdges.Right, result.Edge);

        // 右对齐：1920 - 200 = 1720，纵向位置保持。
        Assert.Equal(new PixelPoint(1720.0, 500.0), result.Position);
    }

    [Fact]
    public void LeftEdgeBeyondThreshold_Misses()
    {
        var window = new PixelRect(30.0, 500.0, WindowSize.Width, WindowSize.Height);

        SnapEvaluation result = SnapEvaluator.Evaluate(new PixelPoint(30.0, 600.0), window, WorkArea, SnapOptions.Default);

        Assert.False(result.IsHit);
    }

    [Fact]
    public void SideAlignment_RequiresPointerWithinVerticalSpan()
    {
        // 指针在工作区下方之外：横向再贴近左边也不做贴边对齐。
        var window = new PixelRect(10.0, 1100.0, WindowSize.Width, WindowSize.Height);

        SnapEvaluation result = SnapEvaluator.Evaluate(new PixelPoint(10.0, 1200.0), window, WorkArea, SnapOptions.Default);

        Assert.False(result.IsHit);
    }

    [Fact]
    public void SideAlignment_ClampsVerticallyIntoWorkArea()
    {
        // 窗口下半部分超出工作区：贴左边对齐时纵向必须被拉回工作区内。
        var window = new PixelRect(10.0, 900.0, WindowSize.Width, WindowSize.Height);

        SnapEvaluation result = SnapEvaluator.Evaluate(new PixelPoint(10.0, 1000.0), window, WorkArea, SnapOptions.Default);

        Assert.Equal(SnapEdges.Left, result.Edge);
        Assert.Equal(new PixelPoint(0.0, 840.0), result.Position);
    }

    [Fact]
    public void Corner_PrefersTopEdge()
    {
        // 左上角同时落在顶边与左边的阈值内，四角不做特殊处理，顶边优先。
        var window = new PixelRect(10.0, 10.0, WindowSize.Width, WindowSize.Height);

        SnapEvaluation result = SnapEvaluator.Evaluate(new PixelPoint(10.0, 10.0), window, WorkArea, SnapOptions.Default);

        Assert.Equal(SnapEdges.Top, result.Edge);
        Assert.True(result.FormsIsland);
    }

    [Fact]
    public void TopEdgeNotAllowed_FallsBackToSideAlignment()
    {
        var window = new PixelRect(10.0, 10.0, WindowSize.Width, WindowSize.Height);
        var options = new SnapOptions(SnapEdges.Sides, SnapOptions.DefaultThresholdDip);

        SnapEvaluation result = SnapEvaluator.Evaluate(new PixelPoint(10.0, 10.0), window, WorkArea, options);

        Assert.Equal(SnapEdges.Left, result.Edge);
        Assert.False(result.FormsIsland);
    }

    [Fact]
    public void NoEdgesAllowed_NeverHits()
    {
        var window = new PixelRect(10.0, 10.0, WindowSize.Width, WindowSize.Height);
        var options = new SnapOptions(SnapEdges.None, SnapOptions.DefaultThresholdDip);

        SnapEvaluation result = SnapEvaluator.Evaluate(new PixelPoint(10.0, 10.0), window, WorkArea, options);

        Assert.False(result.IsHit);
    }

    [Fact]
    public void EmptyWorkArea_Misses()
    {
        var window = new PixelRect(0.0, 0.0, WindowSize.Width, WindowSize.Height);

        SnapEvaluation result = SnapEvaluator.Evaluate(
            new PixelPoint(0.0, 0.0),
            window,
            PixelRect.Empty,
            SnapOptions.Default);

        Assert.Equal(SnapEvaluation.Miss, result);
    }

    [Fact]
    public void EmptyWindowBounds_Misses()
    {
        var window = new PixelRect(0.0, 0.0, 0.0, 0.0);

        SnapEvaluation result = SnapEvaluator.Evaluate(
            new PixelPoint(0.0, 0.0),
            window,
            WorkArea,
            SnapOptions.Default);

        Assert.Equal(SnapEvaluation.Miss, result);
    }

    [Theory]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void SnapOptions_WithInvalidThreshold_Throws(double threshold)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SnapOptions(SnapEdges.All, threshold));
    }

    [Fact]
    public void Evaluate_WithNonFinitePointer_Throws()
    {
        var window = new PixelRect(0.0, 0.0, WindowSize.Width, WindowSize.Height);

        Assert.Throws<ArgumentOutOfRangeException>(
            () => SnapEvaluator.Evaluate(new PixelPoint(double.NaN, 0.0), window, WorkArea, SnapOptions.Default));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => SnapEvaluator.Evaluate(
                new PixelPoint(0.0, double.PositiveInfinity),
                window,
                WorkArea,
                SnapOptions.Default));
    }

    [Theory]
    [InlineData(1.0, 24.0)]
    [InlineData(1.5, 36.0)]
    [InlineData(2.0, 48.0)]
    public void SnapOptions_FromDip_ScalesThreshold(double dpiScale, double expectedPixels)
    {
        SnapOptions options = SnapOptions.FromDip(SnapEdges.All, dpiScale);

        Assert.Equal(expectedPixels, options.ThresholdPixels);
        Assert.Equal(SnapEdges.All, options.AllowedEdges);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void SnapOptions_FromDip_RejectsInvalidScale(double dpiScale)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => SnapOptions.FromDip(SnapEdges.All, dpiScale));
    }

    [Fact]
    public void SnapOptions_Allows_RequiresEveryRequestedFlag()
    {
        var options = new SnapOptions(SnapEdges.Sides, SnapOptions.DefaultThresholdDip);

        Assert.True(options.Allows(SnapEdges.Left));
        Assert.True(options.Allows(SnapEdges.Right));
        Assert.False(options.Allows(SnapEdges.Top));
        Assert.False(options.Allows(SnapEdges.None));
        Assert.False(options.Allows(SnapEdges.All));
    }
}
