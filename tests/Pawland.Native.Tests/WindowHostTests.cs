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
}
