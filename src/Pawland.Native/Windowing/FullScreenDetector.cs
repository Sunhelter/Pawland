using System.Runtime.InteropServices;
using Pawland.Core.Forms;
using Pawland.Native.Interop;

namespace Pawland.Native.Windowing;

/// <summary>
/// 全屏判定所需的窗口快照。把查询结果与判定逻辑分开，纯函数部分可以在单元测试里完整覆盖。
/// </summary>
/// <param name="Window">前景窗口矩形（屏幕物理像素，含窗口边框）。</param>
/// <param name="Monitor">该窗口所在显示器的 <c>rcMonitor</c>。</param>
/// <param name="ClassName">窗口类名，读取失败时为 <see langword="null"/>。</param>
/// <param name="ProcessId">窗口所属进程 ID。</param>
public readonly record struct FullScreenProbe(PixelRect Window, PixelRect Monitor, string? ClassName, uint ProcessId);

/// <summary>
/// 前景窗口全屏检测，用于灵动岛在无边框全屏应用（游戏、播放器）前自动收起（ADR-0002 / ROADMAP Phase 1）。
/// 判定只看窗口矩形是否覆盖显示器 <c>rcMonitor</c>，并排除桌面外壳与本进程窗口。
/// </summary>
public static class FullScreenDetector
{
    /// <summary>允许的像素误差：DWM 会给窗口加不可见边框，最大化窗口常比 <c>rcMonitor</c> 略大或略小。</summary>
    public const double DefaultTolerance = 1.0;

    /// <summary>窗口类名上限，Win32 保证类名不超过 256 个字符。</summary>
    private const int MaxClassNameLength = 256;

    /// <summary>
    /// 桌面、桌面工作层与任务栏的窗口类名。这些窗口常年铺满整块屏幕，但不算“全屏应用”，
    /// 否则切回桌面就会误判为需要隐藏灵动岛。多屏任务栏的类名是 <c>Shell_SecondaryTrayWnd</c>。
    /// </summary>
    private static readonly HashSet<string> ShellSurfaceClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
    };

    /// <summary>判断窗口类名是否属于桌面外壳（桌面、桌面工作层、任务栏）。</summary>
    /// <param name="className">窗口类名。</param>
    /// <returns>属于外壳窗口时返回 <see langword="true"/>。</returns>
    public static bool IsShellSurface(string? className)
        => !string.IsNullOrEmpty(className) && ShellSurfaceClasses.Contains(className);

    /// <summary>判断窗口矩形是否覆盖整个显示器范围。</summary>
    /// <param name="window">窗口矩形。</param>
    /// <param name="monitor">显示器 <c>rcMonitor</c>。</param>
    /// <param name="tolerance">允许的像素误差，不能为负。</param>
    /// <returns>四边都不小于显示器范围（在误差内）时返回 <see langword="true"/>。</returns>
    public static bool CoversMonitor(PixelRect window, PixelRect monitor, double tolerance = DefaultTolerance)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(tolerance);

        if (window.IsEmpty || monitor.IsEmpty)
        {
            return false;
        }

        return window.Left <= monitor.Left + tolerance
            && window.Top <= monitor.Top + tolerance
            && window.Right >= monitor.Right - tolerance
            && window.Bottom >= monitor.Bottom - tolerance;
    }

    /// <summary>
    /// 综合判定一次全屏命中：排除本进程窗口与桌面外壳后，再看是否覆盖所在显示器。
    /// </summary>
    /// <param name="probe">窗口快照。</param>
    /// <param name="currentProcessId">Pawland 自身进程 ID，其窗口一律不参与判定。</param>
    /// <param name="tolerance">允许的像素误差。</param>
    /// <returns>前景窗口处于全屏状态时返回 <see langword="true"/>。</returns>
    public static bool IsFullScreen(
        in FullScreenProbe probe,
        uint currentProcessId,
        double tolerance = DefaultTolerance)
    {
        if (probe.ProcessId == currentProcessId)
        {
            return false;
        }

        if (IsShellSurface(probe.ClassName))
        {
            return false;
        }

        return CoversMonitor(probe.Window, probe.Monitor, tolerance);
    }

    /// <summary>采集指定窗口的判定快照。句柄无效或系统查询失败时返回 <see langword="false"/>。</summary>
    /// <param name="window">窗口句柄。</param>
    /// <param name="probe">采集结果。</param>
    /// <returns>成功采集时返回 <see langword="true"/>。</returns>
    public static bool TryProbe(IntPtr window, out FullScreenProbe probe)
    {
        probe = default;

        if (window == IntPtr.Zero || !WindowingInterop.GetWindowRect(window, out var windowRect))
        {
            return false;
        }

        var monitor = WindowingInterop.MonitorFromWindow(window, WindowingInterop.MONITOR_DEFAULTTONEAREST);
        var monitorInfo = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (monitor == IntPtr.Zero || !WindowingInterop.GetMonitorInfo(monitor, ref monitorInfo))
        {
            return false;
        }

        WindowingInterop.GetWindowThreadProcessId(window, out var processId);

        probe = new FullScreenProbe(
            RectAdapter.ToPixelRect(windowRect),
            RectAdapter.ToPixelRect(monitorInfo.rcMonitor),
            ReadClassName(window),
            processId);

        return true;
    }

    /// <summary>判断当前前台窗口是否处于全屏状态。</summary>
    /// <param name="currentProcessId">Pawland 自身进程 ID。</param>
    /// <returns>前台窗口全屏时返回 <see langword="true"/>；无前台窗口或查询失败时返回 <see langword="false"/>。</returns>
    public static bool IsForegroundFullScreen(uint currentProcessId)
    {
        var foreground = WindowingInterop.GetForegroundWindow();

        return TryProbe(foreground, out var probe) && IsFullScreen(probe, currentProcessId);
    }

    /// <summary>读取窗口类名；失败时返回 <see langword="null"/>。</summary>
    /// <param name="window">窗口句柄。</param>
    private static unsafe string? ReadClassName(IntPtr window)
    {
        char* buffer = stackalloc char[MaxClassNameLength];
        var length = WindowingInterop.GetClassName(window, buffer, MaxClassNameLength);

        return length > 0 ? new string(buffer, 0, length) : null;
    }
}
