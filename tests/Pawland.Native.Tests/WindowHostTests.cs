using Pawland.Core.Forms;
using Pawland.Native.Windowing;

namespace Pawland.Native.Tests;

/// <summary>
/// 窗口宿主封装的失败路径：句柄无效时只返回 <see langword="false"/>，不抛异常，
/// 保证启动阶段可以静默降级。真实窗口的样式生效由运行期人工验证。
/// </summary>
public sealed class WindowHostTests
{
    [Fact]
    public void TryApplyNonActivatingToolWindow_WithZeroHandle_ReturnsFalse()
    {
        Assert.False(WindowHost.TryApplyNonActivatingToolWindow(IntPtr.Zero));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TrySetTopMost_WithZeroHandle_ReturnsFalse(bool topMost)
    {
        Assert.False(WindowHost.TrySetTopMost(IntPtr.Zero, topMost));
    }

    [Fact]
    public void TryApplyNonActivatingToolWindow_WithBogusHandle_DoesNotThrow()
    {
        // 0x1234 不是有效窗口：系统调用失败，封装负责隔离失败而非中断宿主。
        Assert.False(WindowHost.TryApplyNonActivatingToolWindow(new IntPtr(0x1234)));
    }

    [Fact]
    public void TryGetWindowStyle_WithZeroHandle_ReturnsFalse()
    {
        Assert.False(WindowHost.TryGetWindowStyle(IntPtr.Zero, out int style));
        Assert.Equal(0, style);
    }

    [Fact]
    public void TryGetExtendedStyle_WithZeroOrBogusHandle_ReturnsFalse()
    {
        Assert.False(WindowHost.TryGetExtendedStyle(IntPtr.Zero, out int zeroStyle));
        Assert.Equal(0, zeroStyle);

        Assert.False(WindowHost.TryGetExtendedStyle(new IntPtr(0x1234), out int bogusStyle));
        Assert.Equal(0, bogusStyle);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TrySetClickThrough_WithZeroOrBogusHandle_ReturnsFalse(bool enabled)
    {
        Assert.False(WindowHost.TrySetClickThrough(IntPtr.Zero, enabled));
        Assert.False(WindowHost.TrySetClickThrough(new IntPtr(0x1234), enabled));
    }

    [Theory]
    [InlineData(true, double.NaN)]
    [InlineData(false, double.PositiveInfinity)]
    [InlineData(true, 0.3)]
    public void TrySetLayeredVisualState_WithInvalidHandleOrOpacity_ReturnsFalse(bool clickThrough, double opacity)
    {
        Assert.False(WindowHost.TrySetLayeredVisualState(IntPtr.Zero, clickThrough, opacity));
        Assert.False(WindowHost.TrySetLayeredVisualState(new IntPtr(0x1234), clickThrough, opacity));
    }

    [Fact]
    public void TryMoveTo_WithZeroHandle_ReturnsFalse()
    {
        Assert.False(WindowHost.TryMoveTo(IntPtr.Zero, new PixelPoint(10, 20)));
    }

    [Fact]
    public void TryBringToFront_WithZeroOrBogusHandle_ReturnsFalse()
    {
        Assert.False(WindowHost.TryBringToFront(IntPtr.Zero));
        Assert.False(WindowHost.TryBringToFront(new IntPtr(0x1234)));
    }

    [Theory]
    [InlineData(double.NaN, 0.0)]
    [InlineData(0.0, double.PositiveInfinity)]
    public void TryMoveTo_WithNonFinitePosition_ReturnsFalse(double x, double y)
    {
        // 非有限坐标会经 SetWindowPos 变成未定义的整数值，封装必须提前拦截。
        Assert.False(WindowHost.TryMoveTo(new IntPtr(0x1234), new PixelPoint(x, y)));
    }

    [Fact]
    public void TryGetWindowRect_WithZeroHandle_ReturnsFalseAndEmpty()
    {
        Assert.False(WindowHost.TryGetWindowRect(IntPtr.Zero, out PixelRect rect));
        Assert.Equal(PixelRect.Empty, rect);
    }

    [Fact]
    public void TryGetWindowRect_WithBogusHandle_ReturnsFalseAndEmpty()
    {
        Assert.False(WindowHost.TryGetWindowRect(new IntPtr(0x1234), out PixelRect rect));
        Assert.Equal(PixelRect.Empty, rect);
    }

    [Fact]
    public void TrySetBounds_WithZeroHandle_ReturnsFalse()
    {
        Assert.False(WindowHost.TrySetBounds(IntPtr.Zero, new PixelRect(10, 20, 300, 40)));
    }

    [Theory]
    [InlineData(0.0, 0.0, 0.0, 40.0)]
    [InlineData(0.0, 0.0, 300.0, 0.0)]
    [InlineData(0.0, 0.0, -10.0, 40.0)]
    [InlineData(0.0, 0.0, 300.0, -5.0)]
    [InlineData(0.0, 0.0, 0.4, 40.0)]
    [InlineData(0.0, 0.0, 300.0, 0.49)]
    [InlineData(double.NaN, 0.0, 300.0, 40.0)]
    [InlineData(0.0, double.NegativeInfinity, 300.0, 40.0)]
    [InlineData(0.0, 0.0, double.PositiveInfinity, 40.0)]
    [InlineData(0.0, 0.0, 300.0, double.NaN)]
    public void TrySetBounds_WithInvalidOrDegenerateBounds_ReturnsFalse(
        double left,
        double top,
        double width,
        double height)
    {
        Assert.False(WindowHost.TrySetBounds(new IntPtr(0x1234), new PixelRect(left, top, width, height)));
    }
}
