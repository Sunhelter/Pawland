using System.Runtime.InteropServices;
using Pawland.Core.Forms;
using Pawland.Native.Interop;

namespace Pawland.Native.Windowing;

/// <summary>
/// 前台窗口切换事件参数
/// </summary>
public sealed class ForegroundWindowEventArgs(IntPtr handle) : EventArgs
{
    public IntPtr Handle { get; } = handle;
}

/// <summary>
/// 前台窗口变化监听
/// </summary>
public sealed class ForegroundWindowWatcher : IDisposable
{
    // 仅关注顶层窗口自身的几何变化，过滤光标与子控件的高频事件。
    private const int ObjIdWindow = 0;
    private const int ChildIdSelf = 0;

    private delegate void WinEventCallback(
        IntPtr hook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint eventThread,
        uint eventTime);

    // 必须用字段持有委托，否则托管对象会被回收、原生回调变成野指针。
    private readonly WinEventCallback _callback;
    private readonly Func<IntPtr> _getForegroundWindow;
    private IntPtr _foregroundHook;
    private IntPtr _locationHook;
    private bool _disposed;

    public ForegroundWindowWatcher()
        : this(WindowingInterop.GetForegroundWindow)
    {
    }

    internal ForegroundWindowWatcher(Func<IntPtr> getForegroundWindow)
    {
        _getForegroundWindow = getForegroundWindow;
        _callback = OnWinEvent;
    }

    // 回调处在系统事件的同步路径上，订阅方只应做轻量转发（例如投递到 UI 线程）。
    public event EventHandler<ForegroundWindowEventArgs>? ForegroundWindowChanged;

    // 仅在当前前景顶层窗口几何变化时触发，用于感知同窗口进出全屏。
    public event EventHandler<ForegroundWindowEventArgs>? ForegroundLocationChanged;

    public bool IsActive => _foregroundHook != IntPtr.Zero && _locationHook != IntPtr.Zero;

    // 必须在有消息泵的线程（WPF UI 线程）上调用。
    public unsafe bool Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (IsActive)
        {
            return true;
        }

        var callback = (delegate* unmanaged<IntPtr, uint, IntPtr, int, int, uint, uint, void>)
            Marshal.GetFunctionPointerForDelegate(_callback);
        uint flags = WindowingInterop.WINEVENT_OUTOFCONTEXT | WindowingInterop.WINEVENT_SKIPOWNPROCESS;

        _foregroundHook = WindowingInterop.SetWinEventHook(
            WindowingInterop.EVENT_SYSTEM_FOREGROUND,
            WindowingInterop.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero,
            callback,
            0,
            0,
            flags);

        if (_foregroundHook == IntPtr.Zero)
        {
            return false;
        }

        _locationHook = WindowingInterop.SetWinEventHook(
            WindowingInterop.EVENT_OBJECT_LOCATIONCHANGE,
            WindowingInterop.EVENT_OBJECT_LOCATIONCHANGE,
            IntPtr.Zero,
            callback,
            0,
            0,
            flags);

        if (_locationHook == IntPtr.Zero)
        {
            Unhook();
            return false;
        }

        return true;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        Unhook();
        _disposed = true;
        GC.SuppressFinalize(this);
    }

    // 调用方漏调 Dispose 时，托管 thunk 会随实例回收而释放，而系统仍持有 HWINEVENTHOOK，
    // 下一次切窗回调就会跳到已释放的地址；终结器线程上只执行一次 UnhookWinEvent，不访问托管事件。
    ~ForegroundWindowWatcher() => Unhook();

    private void Unhook()
    {
        if (_locationHook != IntPtr.Zero)
        {
            WindowingInterop.UnhookWinEvent(_locationHook);
            _locationHook = IntPtr.Zero;
        }

        if (_foregroundHook != IntPtr.Zero)
        {
            WindowingInterop.UnhookWinEvent(_foregroundHook);
            _foregroundHook = IntPtr.Zero;
        }
    }

    // 对外暴露到程序集内部，便于单元测试直接验证异常隔离与句柄过滤。
    internal void OnWinEvent(
        IntPtr hook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint eventThread,
        uint eventTime)
    {
        if (_disposed || hwnd == IntPtr.Zero)
        {
            return;
        }

        try
        {
            if (eventType == WindowingInterop.EVENT_SYSTEM_FOREGROUND)
            {
                ForegroundWindowChanged?.Invoke(this, new ForegroundWindowEventArgs(hwnd));
            }
            else if (eventType == WindowingInterop.EVENT_OBJECT_LOCATIONCHANGE
                && idObject == ObjIdWindow
                && idChild == ChildIdSelf
                && hwnd == _getForegroundWindow())
            {
                ForegroundLocationChanged?.Invoke(this, new ForegroundWindowEventArgs(hwnd));
            }
        }
        catch (Exception)
        {
            // 此处位于原生回调栈帧：托管异常穿过 delegate* unmanaged 边界会直接终止进程，只能捕获隔离后忽略。
        }
    }
}

/// <summary>
/// 全屏判定窗口快照
/// </summary>
public readonly record struct FullScreenProbe(
    PixelRect Window,
    PixelRect Monitor,
    string? ClassName,
    uint ProcessId,
    int WindowStyle = 0);

/// <summary>
/// 前景窗口全屏检测
/// </summary>
public static class FullScreenDetector
{
    // 显示器缩放与坐标取整会让窗口矩形偏离 rcMonitor 一两个像素。
    public const double DefaultTolerance = 1.0;

    // Win32 类名上限 256 个字符，再多留一个 \0 的位置。
    private const int MaxClassNameLength = 257;

    // WS_CAPTION / WS_THICKFRAME / WS_MAXIMIZE 三位同时成立才是常规最大化窗口；无边框全屏应用使用 WS_POPUP。
    private const int CaptionStyle = 0x00C0_0000;
    private const int ThickFrameStyle = 0x0004_0000;
    private const int MaximizedStyle = 0x0100_0000;
    private const int NormalMaximizedStyle = CaptionStyle | ThickFrameStyle | MaximizedStyle;

    // 桌面、桌面工作层与任务栏常年铺满整块屏幕，不算全屏应用；多屏任务栏的类名是 Shell_SecondaryTrayWnd。
    private static readonly HashSet<string> ShellSurfaceClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
    };

    public static bool IsShellSurface(string? className)
        => !string.IsNullOrEmpty(className) && ShellSurfaceClasses.Contains(className);

    public static bool IsMaximizedNormalWindow(int windowStyle)
        => (windowStyle & NormalMaximizedStyle) == NormalMaximizedStyle;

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

    public static bool IsForegroundFullScreen(uint currentProcessId)
        => TryProbeForeground(currentProcessId, out _);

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

    private static PixelRect ReadVisibleBounds(IntPtr window, RECT windowRect)
    {
        // DWMWA_EXTENDED_FRAME_BOUNDS 去掉了 DWM 的不可见边框，不可用时退回 GetWindowRect。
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

    private static unsafe string? ReadClassName(IntPtr window)
    {
        char* buffer = stackalloc char[MaxClassNameLength];
        int length = WindowingInterop.GetClassName(window, buffer, MaxClassNameLength);

        return length > 0 ? new string(buffer, 0, length) : null;
    }
}
