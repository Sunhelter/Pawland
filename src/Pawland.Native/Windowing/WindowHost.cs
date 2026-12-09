using System.Runtime.InteropServices;
using Pawland.Core.Forms;
using Pawland.Native.Interop;

namespace Pawland.Native.Windowing;

/// <summary>HwndSource 钩子需要匹配的消息号，原生常量在 <see cref="WindowingInterop"/> 中不可见，这里按需公开转发。</summary>
public static class WindowMessage
{
    public const int HitTest = WindowingInterop.WM_NCHITTEST;

    public const int Hotkey = WindowingInterop.WM_HOTKEY;

    public const int SettingChange = WindowingInterop.WM_SETTINGCHANGE;
}

/// <summary>扩展窗口样式（GWL_EXSTYLE）的位运算，纯函数以便脱离窗口验证掩码行为。</summary>
public static class ExtendedWindowStyle
{
    public const int ToolWindow = 0x0000_0080;

    public const int NoActivate = 0x0800_0000;

    // WS_EX_TOPMOST 仅用于查询样式位，置顶实际通过 SetWindowPos 设置。
    public const int TopMost = 0x0000_0008;

    // WS_EX_APPWINDOW 会覆盖 WS_EX_TOOLWINDOW 的效果，置工具窗样式时必须一并清除。
    public const int AppWindow = 0x0004_0000;

    // 桌面窗口必须同时具备的样式组合（ADR-0006）。
    public const int NonActivatingToolWindowMask = NoActivate | ToolWindow;

    public static int AddNonActivatingToolWindow(int exStyle)
        => (exStyle & ~AppWindow) | NonActivatingToolWindowMask;

    // 已清除的 WS_EX_APPWINDOW 不会自动还原，需要留在任务栏时由调用方自行补回。
    public static int RemoveNonActivatingToolWindow(int exStyle) => exStyle & ~NonActivatingToolWindowMask;

    public static bool HasNonActivatingToolWindow(int exStyle)
        => (exStyle & NonActivatingToolWindowMask) == NonActivatingToolWindowMask;

    public static bool HasTopMost(int exStyle) => (exStyle & TopMost) == TopMost;
}

/// <summary>窗口宿主样式操作，把 <see cref="ExtendedWindowStyle"/> 的位掩码落到真实 HWND 上；句柄无效或调用失败一律返回 <see langword="false"/>。</summary>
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

    private static bool WriteExtendedStyle(IntPtr handle, int exStyle)
    {
        Marshal.SetLastPInvokeError(0);
        IntPtr previous = WindowingInterop.SetWindowLongPtr(handle, WindowingInterop.GWL_EXSTYLE, new IntPtr(exStyle));

        return previous != IntPtr.Zero || Marshal.GetLastPInvokeError() == 0;
    }
}

/// <summary>系统背景材质（DWMWA_SYSTEMBACKDROP_TYPE），取值对应 DWM_SYSTEMBACKDROP_TYPE 且从 1 起。</summary>
public enum SystemBackdropType
{
    None = 1,
    MainWindow = 2,
    TransientWindow = 3,
    TabbedWindow = 4,
}

/// <summary>窗口圆角偏好（DWMWA_WINDOW_CORNER_PREFERENCE），取值对应 DWM_WINDOW_CORNER_PREFERENCE。</summary>
public enum WindowCornerPreference
{
    Default = 0,
    DoNotRound = 1,
    Round = 2,
    RoundSmall = 3,
}

/// <summary>DWM 原生材质与窗口外观（ADR-0006），旧版 Windows 上只返回 <see langword="false"/>，由调用方回退实色背景。</summary>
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

/// <summary>拖拽期间的 Esc 监听：用 RegisterHotKey 把 Esc 挂到指定窗口，非激活窗口也能收到 WM_HOTKEY。</summary>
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
