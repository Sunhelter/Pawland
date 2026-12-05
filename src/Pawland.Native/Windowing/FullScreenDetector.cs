using System.Runtime.InteropServices;
using Pawland.Core.Forms;
using Pawland.Native.Interop;

namespace Pawland.Native.Windowing;

/// <summary>
/// 全屏判定所需的窗口快照。把查询结果与判定逻辑分开，纯函数部分可以在单元测试里完整覆盖。
/// </summary>
/// <param name="Window">
/// 窗口可视矩形（屏幕物理像素）。优先取 <c>DWMWA_EXTENDED_FRAME_BOUNDS</c>，
/// 已剔除 DWM 那圈约 7~8px 的不可见边框，与 <c>rcMonitor</c> 的比较才有意义。
/// </param>
/// <param name="Monitor">该窗口所在显示器的 <c>rcMonitor</c>。</param>
/// <param name="ClassName">窗口类名，读取失败时为 <see langword="null"/>。</param>
/// <param name="ProcessId">窗口所属进程 ID。</param>
/// <param name="WindowStyle">窗口基本样式 <c>GWL_STYLE</c>，读取失败时为 0。</param>
public readonly record struct FullScreenProbe(
    PixelRect Window,
    PixelRect Monitor,
    string? ClassName,
    uint ProcessId,
    int WindowStyle = 0);

/// <summary>
/// 前景窗口全屏检测，用于灵动岛在无边框全屏应用（游戏、播放器）前自动收起（ADR-0002）。
/// 判定看窗口可视矩形是否覆盖显示器 <c>rcMonitor</c>，并排除桌面外壳、常规最大化窗口与本进程窗口。
/// </summary>
public static class FullScreenDetector
{
    /// <summary>允许的像素误差：显示器缩放与坐标取整会让窗口矩形偏离 <c>rcMonitor</c> 一两个像素。</summary>
    public const double DefaultTolerance = 1.0;

    /// <summary>窗口类名缓冲区：Win32 类名上限 256 个字符，再多留一个 <c>\0</c> 的位置。</summary>
    private const int MaxClassNameLength = 257;

    /// <summary><c>WS_CAPTION</c>：窗口带标题栏，无边框全屏应用不会具备。</summary>
    private const int CaptionStyle = 0x00C0_0000;

    /// <summary><c>WS_THICKFRAME</c>：边框可拖动缩放，同样是标准窗口才有。</summary>
    private const int ThickFrameStyle = 0x0004_0000;

    /// <summary><c>WS_MAXIMIZE</c>：窗口处于最大化状态。</summary>
    private const int MaximizedStyle = 0x0100_0000;

    /// <summary>「标题栏 + 可调边框 + 最大化」三位同时成立，才是常规最大化窗口。</summary>
    private const int NormalMaximizedStyle = CaptionStyle | ThickFrameStyle | MaximizedStyle;

    /// <summary>
    /// 桌面、桌面工作层与任务栏的窗口类名。这些窗口常年铺满整块屏幕，但不算「全屏应用」，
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
    /// <param name="className">窗口类名，可以为 <see langword="null"/>。</param>
    /// <returns>属于外壳窗口时返回 <see langword="true"/>。</returns>
    public static bool IsShellSurface(string? className)
        => !string.IsNullOrEmpty(className) && ShellSurfaceClasses.Contains(className);

    /// <summary>
    /// 判断窗口是否是「常规最大化窗口」。任务栏自动隐藏（或副屏不显示任务栏）时，
    /// 这类窗口的可视矩形同样铺满 <c>rcMonitor</c>，纯几何判定会把它误当成全屏应用；
    /// 真正的无边框全屏应用使用 <c>WS_POPUP</c>，不会同时带标题栏与可调边框。
    /// </summary>
    /// <param name="windowStyle">窗口基本样式 <c>GWL_STYLE</c>。</param>
    /// <returns>三位样式同时成立时返回 <see langword="true"/>。</returns>
    public static bool IsMaximizedNormalWindow(int windowStyle)
        => (windowStyle & NormalMaximizedStyle) == NormalMaximizedStyle;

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
    /// 综合判定一次全屏命中：排除本进程窗口、桌面外壳与常规最大化窗口后，再看是否覆盖所在显示器。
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

        if (IsMaximizedNormalWindow(probe.WindowStyle))
        {
            return false;
        }

        return CoversMonitor(probe.Window, probe.Monitor, tolerance);
    }

    /// <summary>采集指定窗口的判定快照。句柄无效或系统查询失败时返回 <see langword="false"/>。</summary>
    /// <param name="window">目标窗口句柄。</param>
    /// <param name="probe">成功时输出窗口快照，失败时为 <see langword="default"/>。</param>
    /// <returns>成功采集时返回 <see langword="true"/>。</returns>
    public static bool TryProbe(IntPtr window, out FullScreenProbe probe)
    {
        probe = default;

        if (window == IntPtr.Zero || !WindowingInterop.GetWindowRect(window, out RECT windowRect))
        {
            return false;
        }

        IntPtr monitor = WindowingInterop.MonitorFromWindow(window, WindowingInterop.MONITOR_DEFAULTTONEAREST);
        var monitorInfo = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (monitor == IntPtr.Zero || !WindowingInterop.GetMonitorInfo(monitor, ref monitorInfo))
        {
            return false;
        }

        // 返回 0 说明窗口在查询过程中已销毁，此时 processId 也为 0，直接放弃本次判定。
        if (WindowingInterop.GetWindowThreadProcessId(window, out uint processId) == 0)
        {
            return false;
        }

        WindowHost.TryGetWindowStyle(window, out int windowStyle);

        probe = new FullScreenProbe(
            ReadVisibleBounds(window, windowRect),
            RectAdapter.ToPixelRect(monitorInfo.rcMonitor),
            ReadClassName(window),
            processId,
            windowStyle);

        return true;
    }

    /// <summary>判断当前前台窗口是否处于全屏状态。</summary>
    /// <param name="currentProcessId">Pawland 自身进程 ID。</param>
    /// <returns>前台窗口全屏时返回 <see langword="true"/>；无前台窗口或查询失败时返回 <see langword="false"/>。</returns>
    public static bool IsForegroundFullScreen(uint currentProcessId)
        => TryProbeForeground(currentProcessId, out _);

    /// <summary>
    /// 探测当前前台窗口是否全屏，并带回窗口快照，供调用方判断其覆盖哪块显示器。
    /// </summary>
    /// <param name="currentProcessId">Pawland 自身进程 ID。</param>
    /// <param name="probe">全屏判定为真时是被测窗口的快照，否则为 <see langword="default"/>。</param>
    /// <param name="tolerance">允许的像素误差。</param>
    /// <returns>前台窗口处于全屏状态时返回 <see langword="true"/>。</returns>
    public static bool TryProbeForeground(uint currentProcessId, out FullScreenProbe probe, double tolerance = DefaultTolerance)
    {
        probe = default;

        IntPtr foreground = WindowingInterop.GetForegroundWindow();
        if (!TryProbe(foreground, out FullScreenProbe candidate) || !IsFullScreen(candidate, currentProcessId, tolerance))
        {
            return false;
        }

        probe = candidate;
        return true;
    }

    /// <summary>
    /// 取窗口的可视矩形：<c>DWMWA_EXTENDED_FRAME_BOUNDS</c> 去掉了 DWM 的不可见边框，
    /// 不可用时退回 <c>GetWindowRect</c>。
    /// </summary>
    /// <param name="window">窗口句柄。</param>
    /// <param name="windowRect">之前读到的 <c>GetWindowRect</c> 结果。</param>
    private static PixelRect ReadVisibleBounds(IntPtr window, RECT windowRect)
    {
        if (WindowingInterop.DwmGetWindowAttribute(
                window,
                WindowingInterop.DWMWA_EXTENDED_FRAME_BOUNDS,
                out RECT bounds,
                Marshal.SizeOf<RECT>()) == 0)
        {
            PixelRect visible = RectAdapter.ToPixelRect(bounds);
            if (!visible.IsEmpty)
            {
                return visible;
            }
        }

        return RectAdapter.ToPixelRect(windowRect);
    }

    /// <summary>读取窗口类名；失败时返回 <see langword="null"/>。</summary>
    private static unsafe string? ReadClassName(IntPtr window)
    {
        char* buffer = stackalloc char[MaxClassNameLength];
        int length = WindowingInterop.GetClassName(window, buffer, MaxClassNameLength);

        return length > 0 ? new string(buffer, 0, length) : null;
    }
}
