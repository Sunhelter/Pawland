using Pawland.Core.Forms;

namespace Pawland.Tests;

/// <summary>
/// 吸附评估纯函数（ADR-0002）：顶边成岛、左右仅贴边对齐、四角顶边优先、
/// 允许边缘集合与阈值边界。
/// </summary>
public sealed class SnapEvaluatorTests
{
    private static readonly PixelRect WorkArea = new(0.0, 0.0, 1920.0, 1040.0);
    private static readonly PixelSize WindowSize = new(200.0, 200.0);

    [Fact]
    public void TopEdgeWithinThreshold_HitsAndFormsIsland()
    {
        var window = new PixelRect(300.0, 10.0, WindowSize.Width, WindowSize.Height);

        SnapEvaluation result = SnapEvaluator.Evaluate(window, WorkArea, SnapOptions.Default);

        Assert.True(result.IsHit);
        Assert.True(result.FormsIsland);
        Assert.False(result.IsEdgeAlignment);
        Assert.Equal(SnapEdges.Top, result.Edge);

        // 成岛后贴在顶边、水平居中于工作区中轴：1920 / 2 - 200 / 2 = 860。
        Assert.Equal(new PixelPoint(860.0, 0.0), result.Position);
    }

    [Theory]
    [InlineData(-20.0)]
    [InlineData(0.0)]
    [InlineData(24.0)]
    public void TopEdgeAtOrInsideThreshold_Hits(double top)
    {
        // 越界不多（-20）与正好压线（24）都算命中：阈值是绝对距离，越界同样计入贴合程度。
        var window = new PixelRect(300.0, top, WindowSize.Width, WindowSize.Height);

        SnapEvaluation result = SnapEvaluator.Evaluate(window, WorkArea, SnapOptions.Default);

        Assert.Equal(SnapEdges.Top, result.Edge);
    }

    [Fact]
    public void TopEdgeFarOutsideWorkArea_Misses()
    {
        var window = new PixelRect(300.0, -160.0, WindowSize.Width, WindowSize.Height);

        SnapEvaluation result = SnapEvaluator.Evaluate(window, WorkArea, SnapOptions.Default);

        Assert.False(result.IsHit);
    }

    [Fact]
    public void TopEdgeBeyondThreshold_Misses()
    {
        var window = new PixelRect(300.0, 25.0, WindowSize.Width, WindowSize.Height);

        SnapEvaluation result = SnapEvaluator.Evaluate(window, WorkArea, SnapOptions.Default);

        Assert.False(result.IsHit);
        Assert.Equal(SnapEdges.None, result.Edge);
        Assert.Equal(SnapEvaluation.Miss, result);
    }

    [Fact]
    public void TopHit_ClampsWhenWindowWiderThanWorkArea()
    {
        var narrowArea = new PixelRect(0.0, 0.0, 100.0, 100.0);
        var window = new PixelRect(0.0, 5.0, 200.0, 200.0);

        SnapEvaluation result = SnapEvaluator.Evaluate(window, narrowArea, SnapOptions.Default);

        Assert.Equal(SnapEdges.Top, result.Edge);
        Assert.Equal(new PixelPoint(0.0, 0.0), result.Position);
    }

    [Fact]
    public void LeftEdgeWithinThreshold_AlignsWithoutFormChange()
    {
        var window = new PixelRect(10.0, 500.0, WindowSize.Width, WindowSize.Height);

        SnapEvaluation result = SnapEvaluator.Evaluate(window, WorkArea, SnapOptions.Default);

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

        SnapEvaluation result = SnapEvaluator.Evaluate(window, WorkArea, SnapOptions.Default);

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

        SnapEvaluation result = SnapEvaluator.Evaluate(window, WorkArea, SnapOptions.Default);

        Assert.False(result.IsHit);
    }

    [Fact]
    public void SideAlignment_ClampsVerticallyIntoWorkArea()
    {
        // 窗口下半部分超出工作区：贴左边对齐时纵向必须被拉回工作区内。
        var window = new PixelRect(10.0, 900.0, WindowSize.Width, WindowSize.Height);

        SnapEvaluation result = SnapEvaluator.Evaluate(window, WorkArea, SnapOptions.Default);

        Assert.Equal(SnapEdges.Left, result.Edge);
        Assert.Equal(new PixelPoint(0.0, 840.0), result.Position);
    }

    [Fact]
    public void Corner_PrefersTopEdge()
    {
        // 左上角同时落在顶边与左边的阈值内，四角不做特殊处理，顶边优先。
        var window = new PixelRect(10.0, 10.0, WindowSize.Width, WindowSize.Height);

        SnapEvaluation result = SnapEvaluator.Evaluate(window, WorkArea, SnapOptions.Default);

        Assert.Equal(SnapEdges.Top, result.Edge);
        Assert.True(result.FormsIsland);
    }

    [Fact]
    public void TopEdgeNotAllowed_FallsBackToSideAlignment()
    {
        var window = new PixelRect(10.0, 10.0, WindowSize.Width, WindowSize.Height);
        var options = new SnapOptions(SnapEdges.Sides, SnapOptions.DefaultThresholdDip);

        SnapEvaluation result = SnapEvaluator.Evaluate(window, WorkArea, options);

        Assert.Equal(SnapEdges.Left, result.Edge);
        Assert.False(result.FormsIsland);
    }

    [Fact]
    public void NoEdgesAllowed_NeverHits()
    {
        var window = new PixelRect(10.0, 10.0, WindowSize.Width, WindowSize.Height);
        var options = new SnapOptions(SnapEdges.None, SnapOptions.DefaultThresholdDip);

        SnapEvaluation result = SnapEvaluator.Evaluate(window, WorkArea, options);

        Assert.False(result.IsHit);
    }

    [Fact]
    public void EmptyWorkArea_Misses()
    {
        var window = new PixelRect(0.0, 0.0, WindowSize.Width, WindowSize.Height);

        SnapEvaluation result = SnapEvaluator.Evaluate(window, PixelRect.Empty, SnapOptions.Default);

        Assert.Equal(SnapEvaluation.Miss, result);
    }

    [Fact]
    public void EmptyWindowBounds_Misses()
    {
        var window = new PixelRect(0.0, 0.0, 0.0, 0.0);

        SnapEvaluation result = SnapEvaluator.Evaluate(window, WorkArea, SnapOptions.Default);

        Assert.Equal(SnapEvaluation.Miss, result);
    }

    [Fact]
    public void NegativeThreshold_Throws()
    {
        var window = new PixelRect(0.0, 0.0, WindowSize.Width, WindowSize.Height);
        var options = new SnapOptions(SnapEdges.All, -1.0);

        Assert.Throws<ArgumentOutOfRangeException>(() => SnapEvaluator.Evaluate(window, WorkArea, options));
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

    [Fact]
    public void SnapOptions_FromDip_RejectsNonPositiveScale()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => SnapOptions.FromDip(SnapEdges.All, 0.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => SnapOptions.FromDip(SnapEdges.All, -1.0));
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
