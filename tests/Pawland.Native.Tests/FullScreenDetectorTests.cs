using Pawland.Core.Forms;
using Pawland.Native.Windowing;

namespace Pawland.Native.Tests;

/// <summary>
/// 全屏避让判定：只看窗口矩形是否覆盖所在显示器，并排除桌面外壳与本进程窗口。
/// 覆盖不到时不应误收起灵动岛，因此边界与排除规则都逐项验证。
/// </summary>
public sealed class FullScreenDetectorTests
{
    private const uint OwnProcessId = 4242;

    private static readonly PixelRect Monitor = new(0, 0, 1920, 1080);

    [Theory]
    [InlineData(0, 0, 1920, 1080, true)]
    [InlineData(1, 1, 1918, 1078, true)]
    [InlineData(2, 2, 1916, 1076, false)]
    [InlineData(-2, -2, 1924, 1084, true)]
    [InlineData(0, 0, 1920, 1070, false)]
    [InlineData(0, 100, 1920, 1080, false)]
    public void CoversMonitor_ComparesAllEdgesWithinTolerance(
        double left,
        double top,
        double width,
        double height,
        bool expected)
    {
        Assert.Equal(expected, FullScreenDetector.CoversMonitor(new PixelRect(left, top, width, height), Monitor));
    }

    [Fact]
    public void CoversMonitor_HandlesNegativeOriginMonitor()
    {
        var monitor = new PixelRect(-1920, -24, 1920, 1080);

        Assert.True(FullScreenDetector.CoversMonitor(monitor, monitor));
        Assert.False(FullScreenDetector.CoversMonitor(new PixelRect(0, -24, 1920, 1080), monitor));
    }

    [Fact]
    public void CoversMonitor_EmptyRect_IsNotFullScreen()
    {
        Assert.False(FullScreenDetector.CoversMonitor(PixelRect.Empty, Monitor));
        Assert.False(FullScreenDetector.CoversMonitor(Monitor, PixelRect.Empty));
    }

    [Fact]
    public void CoversMonitor_NegativeTolerance_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => FullScreenDetector.CoversMonitor(Monitor, Monitor, -1.0));
    }

    [Theory]
    [InlineData("Progman", true)]
    [InlineData("WorkerW", true)]
    [InlineData("Shell_TrayWnd", true)]
    [InlineData("Shell_SecondaryTrayWnd", true)]
    [InlineData("progman", true)]
    [InlineData("ApplicationFrameWindow", false)]
    [InlineData("Chrome_WidgetWin_1", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsShellSurface_RecognizesDesktopAndTaskbar(string? className, bool expected)
    {
        Assert.Equal(expected, FullScreenDetector.IsShellSurface(className));
    }

    [Theory]
    [InlineData("ApplicationFrameWindow", 1234u, true)]
    [InlineData("Chrome_WidgetWin_1", 1234u, true)]
    [InlineData("ApplicationFrameWindow", OwnProcessId, false)]
    [InlineData("Progman", 1234u, false)]
    [InlineData("WorkerW", 1234u, false)]
    [InlineData("Shell_TrayWnd", 1234u, false)]
    [InlineData(null, 1234u, true)]
    public void IsFullScreen_ExcludesShellAndOwnProcess(string? className, uint processId, bool expected)
    {
        var probe = new FullScreenProbe(Monitor, Monitor, className, processId);

        Assert.Equal(expected, FullScreenDetector.IsFullScreen(probe, OwnProcessId));
    }

    [Fact]
    public void IsFullScreen_PartiallyCoveredWindow_IsNotFullScreen()
    {
        var probe = new FullScreenProbe(new PixelRect(0, 0, 1920, 900), Monitor, "ApplicationFrameWindow", 1234u);

        Assert.False(FullScreenDetector.IsFullScreen(probe, OwnProcessId));
    }

    [Fact]
    public void IsFullScreen_SelfWindowCoveringMonitor_IsNotFullScreen()
    {
        var probe = new FullScreenProbe(Monitor, Monitor, null, OwnProcessId);

        Assert.False(FullScreenDetector.IsFullScreen(probe, OwnProcessId));
    }

    [Fact]
    public void IsFullScreen_UsesCustomTolerance()
    {
        var probe = new FullScreenProbe(new PixelRect(4, 4, 1912, 1072), Monitor, "ApplicationFrameWindow", 1234u);

        Assert.False(FullScreenDetector.IsFullScreen(probe, OwnProcessId));
        Assert.True(FullScreenDetector.IsFullScreen(probe, OwnProcessId, tolerance: 5.0));
    }

    [Fact]
    public void TryProbe_WithZeroHandle_ReturnsFalse()
    {
        Assert.False(FullScreenDetector.TryProbe(IntPtr.Zero, out _));
    }
}
