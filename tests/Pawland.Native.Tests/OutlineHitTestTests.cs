using Pawland.Core.Forms;
using Pawland.Native.Windowing;

namespace Pawland.Native.Tests;

/// <summary>
/// 轮廓命中与 <c>WM_NCHITTEST</c> 坐标解包（ADR-0002）：穿透判定必须逐矩形精确到边界，
/// 且负坐标（副屏在主屏左侧或上方）要能正确还原。
/// </summary>
public sealed class OutlineHitTestTests
{
    /// <summary>两块分离的可视区域，模拟小猫身体与尾巴。</summary>
    private static readonly PixelRect[] TwoRects =
    [
        new(0, 0, 100, 50),
        new(200, 100, 80, 40),
    ];

    [Theory]
    [InlineData(100, 200)]
    [InlineData(-1920, -24)]
    [InlineData(0, 0)]
    [InlineData(32767, 32767)]
    [InlineData(-32768, -32768)]
    public void ScreenPoint_RoundTripsThroughLParam(int x, int y)
    {
        nint packed = OutlineHitTest.PackScreenPoint(new PixelPoint(x, y));

        Assert.Equal(new PixelPoint(x, y), OutlineHitTest.UnpackScreenPoint(packed));
    }

    [Fact]
    public void UnpackScreenPoint_DecodesNegativeMultiMonitorCoordinates()
    {
        // 副屏位于主屏左侧且顶部更高：X = -1920，Y = -24。
        var packed = new nint(unchecked((int)0xFFE8_F880u));

        Assert.Equal(new PixelPoint(-1920, -24), OutlineHitTest.UnpackScreenPoint(packed));
    }

    [Fact]
    public void UnpackScreenPoint_TreatsBothHalvesAsSigned()
    {
        // lParam 全 1 时按有符号 16 位解码应为 (-1, -1)，而不是 (65535, 65535)。
        Assert.Equal(new PixelPoint(-1, -1), OutlineHitTest.UnpackScreenPoint(new nint(-1)));
    }

    [Fact]
    public void UnpackScreenPoint_Zero_ReturnsOrigin()
    {
        Assert.Equal(new PixelPoint(0, 0), OutlineHitTest.UnpackScreenPoint(0));
    }

    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(99, 49, true)]
    [InlineData(100, 49, false)]
    [InlineData(99, 50, false)]
    [InlineData(-1, 0, false)]
    [InlineData(250, 120, true)]
    [InlineData(280, 140, false)]
    [InlineData(150, 120, false)]
    public void Contains_MatchesInsideAnyRect(int x, int y, bool expected)
    {
        Assert.Equal(expected, OutlineHitTest.Contains(TwoRects, new PixelPoint(x, y)));
    }

    [Fact]
    public void Contains_EmptyOutline_IsTransparent()
    {
        Assert.False(OutlineHitTest.Contains([], new PixelPoint(10, 10)));
    }

    [Fact]
    public void Contains_DegenerateRect_IsIgnored()
    {
        PixelRect[] outline = [new(0, 0, 0, 100), new(0, 0, 100, 0)];

        Assert.False(OutlineHitTest.Contains(outline, new PixelPoint(0, 0)));
    }

    [Fact]
    public void Contains_NegativeCoordinates_StillHit()
    {
        PixelRect[] outline = [new(-1920, -24, 100, 50)];

        Assert.True(OutlineHitTest.Contains(outline, new PixelPoint(-1900, -10)));
        Assert.False(OutlineHitTest.Contains(outline, new PixelPoint(-1800, -10)));
    }

    [Fact]
    public void Contains_NullOutline_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => OutlineHitTest.Contains(null!, new PixelPoint(0, 0)));
    }

    [Fact]
    public void Evaluate_InsideOutline_ReturnsClient()
    {
        Assert.Equal(HitTestResult.Client, OutlineHitTest.Evaluate(TwoRects, new PixelPoint(10, 10)));
    }

    [Fact]
    public void Evaluate_OutsideOutline_ReturnsTransparent()
    {
        Assert.Equal(HitTestResult.Transparent, OutlineHitTest.Evaluate(TwoRects, new PixelPoint(500, 500)));
    }

    [Fact]
    public void HitTestResult_MatchesWin32Values()
    {
        Assert.Equal(1, (int)HitTestResult.Client);
        Assert.Equal(-1, (int)HitTestResult.Transparent);
    }

    [Fact]
    public void EvaluateLParam_ReturnsClientInsideOutline()
    {
        nint lParam = OutlineHitTest.PackScreenPoint(new PixelPoint(50, 20));

        Assert.Equal(1, (int)OutlineHitTest.EvaluateLParam(lParam, TwoRects));
    }

    [Fact]
    public void EvaluateLParam_ReturnsTransparentOutsideOutline()
    {
        nint lParam = OutlineHitTest.PackScreenPoint(new PixelPoint(50, 80));

        Assert.Equal(-1, (int)OutlineHitTest.EvaluateLParam(lParam, TwoRects));
    }

    [Fact]
    public void EvaluateLParam_HandlesNegativeScreenCoordinates()
    {
        PixelRect[] outline = [new(-1920, -24, 100, 50)];
        nint lParam = OutlineHitTest.PackScreenPoint(new PixelPoint(-1900, -10));

        Assert.Equal(1, (int)OutlineHitTest.EvaluateLParam(lParam, outline));
    }
}
