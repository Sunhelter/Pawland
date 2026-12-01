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

    [Theory]
    [InlineData(0x01C4_0000, true)]
    [InlineData(0x0100_0000, false)]
    [InlineData(0x00C4_0000, false)]
    [InlineData(unchecked((int)0x9000_0000), false)]
    [InlineData(0, false)]
    public void IsMaximizedNormalWindow_RequiresCaptionThickFrameAndMaximize(int style, bool expected)
    {
        Assert.Equal(expected, FullScreenDetector.IsMaximizedNormalWindow(style));
    }

    [Fact]
    public void IsFullScreen_ExcludesMaximizedNormalWindow()
    {
        // 任务栏自动隐藏时，常规最大化窗口同样铺满 rcMonitor，几何上无法与全屏应用区分，只能靠样式排除。
        var probe = new FullScreenProbe(Monitor, Monitor, "ApplicationFrameWindow", 1234u, 0x01C4_0000);

        Assert.False(FullScreenDetector.IsFullScreen(probe, OwnProcessId));
    }

    [Fact]
    public void IsFullScreen_BorderlessPopupCoveringMonitor_IsFullScreen()
    {
        // 无边框全屏应用是 WS_POPUP，没有标题栏与可调边框。
        var probe = new FullScreenProbe(Monitor, Monitor, "Chrome_WidgetWin_1", 1234u, unchecked((int)0x9000_0000));

        Assert.True(FullScreenDetector.IsFullScreen(probe, OwnProcessId));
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
