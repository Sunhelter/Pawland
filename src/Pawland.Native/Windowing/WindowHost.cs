using System.Runtime.InteropServices;
using Pawland.Core.Forms;
using Pawland.Native.Interop;

namespace Pawland.Native.Windowing;

/// <summary>
/// 窗口过程常用消息号
/// </summary>
public static class WindowMessage
{
    public const int HitTest = WindowingInterop.WM_NCHITTEST;

    public const int Input = WindowingInterop.WM_INPUT;

    public const int Hotkey = WindowingInterop.WM_HOTKEY;

    public const int SettingChange = WindowingInterop.WM_SETTINGCHANGE;

    public const int WindowPosChanged = WindowingInterop.WM_WINDOWPOSCHANGED;

    public const int DisplayChange = WindowingInterop.WM_DISPLAYCHANGE;

    public const int SessionChange = WindowingInterop.WM_WTSSESSION_CHANGE;

    public const int DpiChanged = WindowingInterop.WM_DPICHANGED;

    // 对应 WM_SETTINGCHANGE 的 wParam，覆盖任务栏隐藏、调高与换边引发的工作区变化。
    public const int WorkAreaSettingAction = WindowingInterop.SPI_SETWORKAREA;

    /// <summary>
    /// 判定消息是否为工作区设置变更
    /// </summary>
    public static bool IsWorkAreaSettingChange(int message, IntPtr wParam)
        => message == SettingChange && wParam == WorkAreaSettingAction;

    /// <summary>
    /// 判定消息是否为显示拓扑或工作区变更
    /// </summary>
    public static bool IsDisplayTopologyChange(int message, IntPtr wParam)
        => message == DisplayChange || IsWorkAreaSettingChange(message, wParam);

    /// <summary>
    /// 注册资源管理器重启后的任务栏重建广播消息号
    /// </summary>
    public static uint RegisterTaskbarCreated() => NativeMethods.RegisterWindowMessage("TaskbarCreated");
}

/// <summary>
/// 扩展窗口样式位运算
/// </summary>
public static class ExtendedWindowStyle
{
    public const int ToolWindow = 0x0000_0080;

    public const int Transparent = 0x0000_0020;

    public const int Layered = 0x0008_0000;

    public const int NoActivate = 0x0800_0000;

    // WS_EX_TOPMOST 仅用于查询样式位，置顶实际通过 SetWindowPos 设置。
    public const int TopMost = 0x0000_0008;

    // WS_EX_APPWINDOW 会覆盖 WS_EX_TOOLWINDOW 的效果，置工具窗样式时必须一并清除。
    public const int AppWindow = 0x0004_0000;

    // 桌面悬浮窗口必须同时具备的样式组合。
    public const int NonActivatingToolWindowMask = NoActivate | ToolWindow;

    public static int AddNonActivatingToolWindow(int exStyle)
        => (exStyle & ~AppWindow) | NonActivatingToolWindowMask;

    // 已清除的 WS_EX_APPWINDOW 不会自动还原，需要留在任务栏时由调用方自行补回。
    public static int RemoveNonActivatingToolWindow(int exStyle) => exStyle & ~NonActivatingToolWindowMask;

    public static bool HasNonActivatingToolWindow(int exStyle)
        => (exStyle & NonActivatingToolWindowMask) == NonActivatingToolWindowMask;

    public static bool HasTopMost(int exStyle) => (exStyle & TopMost) == TopMost;

    public static bool HasLayered(int exStyle) => (exStyle & Layered) == Layered;

    public static bool HasTransparent(int exStyle) => (exStyle & Transparent) == Transparent;
}

/// <summary>
/// Win32 窗口宿主操作
/// </summary>
public static class WindowHost
{
    // 应在窗口首次显示前调用（WPF 的 SourceInitialized），否则任务栏图标要等外壳下次刷新才消失。
    public static bool TryApplyNonActivatingToolWindow(IntPtr handle)
    {
        if (handle == IntPtr.Zero)
        {
            return false;
        }

        int? current = ReadStyle(handle, WindowingInterop.GWL_EXSTYLE);
        if (current is null)
        {
            return false;
        }

        int updated = ExtendedWindowStyle.AddNonActivatingToolWindow(current.Value);
        if (updated != current.Value && !WriteExtendedStyle(handle, updated))
        {
            return false;
        }

        // Z 序、位置、尺寸全部保持不变，只让系统重算非客户区样式。
        return WindowingInterop.SetWindowPos(
            handle,
            IntPtr.Zero,
            0,
            0,
            0,
            0,
            WindowingInterop.SWP_NOMOVE
                | WindowingInterop.SWP_NOSIZE
                | WindowingInterop.SWP_NOZORDER
                | WindowingInterop.SWP_NOACTIVATE
                | WindowingInterop.SWP_FRAMECHANGED);
    }

    public static bool TryApplyClickThrough(IntPtr handle) => TrySetClickThrough(handle, enabled: true);

    /// <summary>
    /// 切换分层透明窗口的鼠标穿透样式位
    /// </summary>
    public static bool TrySetClickThrough(IntPtr handle, bool enabled)
    {
        if (handle == IntPtr.Zero)
        {
            return false;
        }

        int? current = ReadStyle(handle, WindowingInterop.GWL_EXSTYLE);
        if (current is null)
        {
            return false;
        }

        int updated = enabled
            ? current.Value | ExtendedWindowStyle.Transparent
            : current.Value & ~ExtendedWindowStyle.Transparent;

        if (updated == current.Value)
        {
            return true;
        }

        if (!WriteExtendedStyle(handle, updated))
        {
            return false;
        }

        return RefreshWindowFrame(handle);
    }

    /// <summary>
    /// 同步非分层窗口的鼠标穿透与整体透明度
    /// </summary>
    public static bool TrySetLayeredVisualState(IntPtr handle, bool clickThrough, double opacity)
    {
        if (handle == IntPtr.Zero || !double.IsFinite(opacity))
        {
            return false;
        }

        int? current = ReadStyle(handle, WindowingInterop.GWL_EXSTYLE);
        if (current is null)
        {
            return false;
        }

        double clamped = Math.Clamp(opacity, 0.0, 1.0);
        byte alpha = (byte)Math.Round(clamped * 255.0, MidpointRounding.AwayFromZero);
        bool needsLayered = clickThrough || alpha < 255;

        int updated = current.Value;
        updated = needsLayered
            ? updated | ExtendedWindowStyle.Layered
            : updated & ~ExtendedWindowStyle.Layered;
        updated = clickThrough
            ? updated | ExtendedWindowStyle.Transparent
            : updated & ~ExtendedWindowStyle.Transparent;

        if (updated != current.Value)
        {
            if (!WriteExtendedStyle(handle, updated))
            {
                return false;
            }

            if (!RefreshWindowFrame(handle))
            {
                return false;
            }
        }

        if (needsLayered)
        {
            return WindowingInterop.SetLayeredWindowAttributes(handle, 0, alpha, WindowingInterop.LWA_ALPHA);
        }

        return true;
    }

    public static bool TrySetTopMost(IntPtr handle, bool topMost)
    {
        if (handle == IntPtr.Zero)
        {
            return false;
        }

        IntPtr insertAfter = topMost ? WindowingInterop.HWND_TOPMOST : WindowingInterop.HWND_NOTOPMOST;

        return WindowingInterop.SetWindowPos(
            handle,
            insertAfter,
            0,
            0,
            0,
            0,
            WindowingInterop.SWP_NOMOVE
                | WindowingInterop.SWP_NOSIZE
                | WindowingInterop.SWP_NOACTIVATE);
    }

    public static bool TryBringToFront(IntPtr handle)
    {
        if (handle == IntPtr.Zero)
        {
            return false;
        }

        if (WindowingInterop.IsIconic(handle))
        {
            WindowingInterop.ShowWindow(handle, WindowingInterop.SW_RESTORE);
        }

        return WindowingInterop.SetForegroundWindow(handle);
    }

    public static bool TryMoveTo(IntPtr handle, PixelPoint position)
    {
        if (handle == IntPtr.Zero || !double.IsFinite(position.X) || !double.IsFinite(position.Y))
        {
            return false;
        }

        // 拖拽跟随与弹簧吸附都是纯位移，用物理像素定位可避开 DIP 换算与多屏缩放误差，也不修改窗口尺寸。
        return WindowingInterop.SetWindowPos(
            handle,
            IntPtr.Zero,
            (int)Math.Round(position.X, MidpointRounding.AwayFromZero),
            (int)Math.Round(position.Y, MidpointRounding.AwayFromZero),
            0,
            0,
            WindowingInterop.SWP_NOSIZE
                | WindowingInterop.SWP_NOZORDER
                | WindowingInterop.SWP_NOACTIVATE);
    }

    /// <summary>
    /// 读取窗口当前物理矩形
    /// </summary>
    public static bool TryGetWindowRect(IntPtr handle, out PixelRect rect)
    {
        if (handle == IntPtr.Zero || !WindowingInterop.GetWindowRect(handle, out RECT windowRect))
        {
            rect = PixelRect.Empty;
            return false;
        }

        rect = RectAdapter.ToPixelRect(windowRect);
        return true;
    }

    /// <summary>
    /// 一次性同步物理位置与尺寸，严禁用于动画帧
    /// </summary>
    public static bool TrySetBounds(IntPtr handle, PixelRect bounds)
    {
        // 仅用于跨屏或 DPI 变更时的一次性边界对齐，禁止在动画帧中调用，避免引发闪烁与 DWM 卡顿。
        if (handle == IntPtr.Zero
            || !double.IsFinite(bounds.Left)
            || !double.IsFinite(bounds.Top)
            || !double.IsFinite(bounds.Width)
            || !double.IsFinite(bounds.Height)
            || bounds.IsEmpty)
        {
            return false;
        }

        double roundedLeft = Math.Round(bounds.Left, MidpointRounding.AwayFromZero);
        double roundedTop = Math.Round(bounds.Top, MidpointRounding.AwayFromZero);
        double roundedWidth = Math.Round(bounds.Width, MidpointRounding.AwayFromZero);
        double roundedHeight = Math.Round(bounds.Height, MidpointRounding.AwayFromZero);

        if (roundedLeft < int.MinValue
            || roundedLeft > int.MaxValue
            || roundedTop < int.MinValue
            || roundedTop > int.MaxValue
            || roundedWidth < 1.0
            || roundedWidth > int.MaxValue
            || roundedHeight < 1.0
            || roundedHeight > int.MaxValue)
        {
            return false;
        }

        return WindowingInterop.SetWindowPos(
            handle,
            IntPtr.Zero,
            (int)roundedLeft,
            (int)roundedTop,
            (int)roundedWidth,
            (int)roundedHeight,
            WindowingInterop.SWP_NOZORDER | WindowingInterop.SWP_NOACTIVATE);
    }

    // 供全屏判定识别「带标题栏的可调边框最大化窗口」。
    public static bool TryGetWindowStyle(IntPtr handle, out int style)
    {
        if (handle == IntPtr.Zero)
        {
            style = 0;
            return false;
        }

        int? value = ReadStyle(handle, WindowingInterop.GWL_STYLE);
        style = value ?? 0;

        return value.HasValue;
    }

    /// <summary>
    /// 读取窗口当前扩展样式位
    /// </summary>
    public static bool TryGetExtendedStyle(IntPtr handle, out int exStyle)
    {
        if (handle == IntPtr.Zero)
        {
            exStyle = 0;
            return false;
        }

        int? value = ReadStyle(handle, WindowingInterop.GWL_EXSTYLE);
        exStyle = value ?? 0;

        return value.HasValue;
    }

    private static int? ReadStyle(IntPtr handle, int index)
    {
        // 成功时系统不清零上一个错误码，必须先置零再判断返回值，否则「样式为 0」会被误判成失败。
        Marshal.SetLastPInvokeError(0);
        IntPtr value = WindowingInterop.GetWindowLongPtr(handle, index);
        if (value == IntPtr.Zero && Marshal.GetLastPInvokeError() != 0)
        {
            return null;
        }

        return unchecked((int)value.ToInt64());
    }

    private static bool RefreshWindowFrame(IntPtr handle) => WindowingInterop.SetWindowPos(
        handle,
        IntPtr.Zero,
        0,
        0,
        0,
        0,
        WindowingInterop.SWP_NOMOVE
            | WindowingInterop.SWP_NOSIZE
            | WindowingInterop.SWP_NOZORDER
            | WindowingInterop.SWP_NOACTIVATE
            | WindowingInterop.SWP_FRAMECHANGED);

    private static bool WriteExtendedStyle(IntPtr handle, int exStyle)
    {
        Marshal.SetLastPInvokeError(0);
        IntPtr previous = WindowingInterop.SetWindowLongPtr(handle, WindowingInterop.GWL_EXSTYLE, new IntPtr(exStyle));

        return previous != IntPtr.Zero || Marshal.GetLastPInvokeError() == 0;
    }
}

/// <summary>
/// DWM 系统背景材质
/// </summary>
public enum SystemBackdropType
{
    None = 1,
    MainWindow = 2,
    TransientWindow = 3,
    TabbedWindow = 4,
}

/// <summary>
/// DWM 窗口圆角偏好
/// </summary>
public enum WindowCornerPreference
{
    Default = 0,
    DoNotRound = 1,
    Round = 2,
    RoundSmall = 3,
}

/// <summary>
/// DWM 材质与窗口外观
/// </summary>
public static unsafe class DwmWindow
{
    public static bool TrySetBackdrop(IntPtr handle, SystemBackdropType backdrop)
        => TrySetIntAttribute(handle, WindowingInterop.DWMWA_SYSTEMBACKDROP_TYPE, (int)backdrop);

    public static bool TrySetCornerPreference(IntPtr handle, WindowCornerPreference preference)
        => TrySetIntAttribute(handle, WindowingInterop.DWMWA_WINDOW_CORNER_PREFERENCE, (int)preference);

    // 关闭时显式写入 0，让标题栏回到浅色，而不是依赖系统默认值。
    public static bool TrySetImmersiveDarkMode(IntPtr handle, bool enabled)
        => TrySetIntAttribute(handle, WindowingInterop.DWMWA_USE_IMMERSIVE_DARK_MODE, enabled ? 1 : 0);

    private static bool TrySetIntAttribute(IntPtr handle, int attribute, int value)
    {
        if (handle == IntPtr.Zero)
        {
            return false;
        }

        // 旧版 Windows 对未知属性返回 E_INVALIDARG，此处统一按未生效处理。
        return WindowingInterop.DwmSetWindowAttribute(handle, attribute, &value, sizeof(int)) == 0;
    }
}

/// <summary>
/// 拖拽取消热键管理
/// </summary>
public static class WindowHotkey
{
    public const int CancelDragHotkeyId = 0x5041;

    // 不用 WH_KEYBOARD_LL：全局低级钩子要常驻消息通道，而取消拖拽只需在会话期间临时占用一个键位。
    public static bool TryRegisterCancelKey(IntPtr handle)
    {
        if (handle == IntPtr.Zero)
        {
            return false;
        }

        return WindowingInterop.RegisterHotKey(
            handle,
            CancelDragHotkeyId,
            WindowingInterop.MOD_NOREPEAT,
            WindowingInterop.VK_ESCAPE);
    }

    public static bool TryUnregisterCancelKey(IntPtr handle)
    {
        if (handle == IntPtr.Zero)
        {
            return false;
        }

        return WindowingInterop.UnregisterHotKey(handle, CancelDragHotkeyId);
    }

    public static bool IsCancelKeyMessage(int message, IntPtr wParam)
        => message == WindowMessage.Hotkey && wParam == CancelDragHotkeyId;
}
