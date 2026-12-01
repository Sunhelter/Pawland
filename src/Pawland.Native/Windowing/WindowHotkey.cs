using Pawland.Native.Interop;

namespace Pawland.Native.Windowing;

/// <summary>
/// 拖拽期间的系统级按键监听：用 <c>RegisterHotKey</c> 把 <c>Esc</c> 挂到指定窗口上，
/// 窗口处于非激活状态（<c>WS_EX_NOACTIVATE</c>）也能收到 <c>WM_HOTKEY</c>。
/// </summary>
/// <remarks>
/// 不用 <c>WH_KEYBOARD_LL</c>：全局低级钩子要常驻消息通道，而取消拖拽只需要在整个拖拽会话期间
/// 临时占据一个按键，注册在会话开始、注销在会话结束，代价更小，也不会拖慢系统输入。
/// 注册失败（键位已被其他程序占用）只表示本次拖拽无法用 <c>Esc</c> 取消，不影响拖拽本身。
/// </remarks>
public static class WindowHotkey
{
    /// <summary>取消拖拽用的热键 ID，取一个不太可能与同进程其他热键冲突的值。</summary>
    public const int CancelDragHotkeyId = 0x5041;

    /// <summary>为窗口注册 <c>Esc</c> 热键（不重复触发）。</summary>
    /// <param name="handle">接收 <c>WM_HOTKEY</c> 的窗口句柄，必须属于调用线程。</param>
    /// <returns>注册成功时返回 <see langword="true"/>。</returns>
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

    /// <summary>注销 <see cref="TryRegisterCancelKey"/> 注册的热键；未注册时调用无副作用。</summary>
    /// <param name="handle">注册时使用的窗口句柄。</param>
    /// <returns>注销成功时返回 <see langword="true"/>。</returns>
    public static bool TryUnregisterCancelKey(IntPtr handle)
    {
        if (handle == IntPtr.Zero)
        {
            return false;
        }

        return WindowingInterop.UnregisterHotKey(handle, CancelDragHotkeyId);
    }

    /// <summary>
    /// 判断一条窗口消息是否是本组件注册的取消热键。
    /// </summary>
    /// <param name="message">窗口消息号。</param>
    /// <param name="wParam">消息的 <c>wParam</c>，热键消息里是热键 ID。</param>
    /// <returns>是本组件注册的取消热键时返回 <see langword="true"/>。</returns>
    public static bool IsCancelKeyMessage(int message, IntPtr wParam)
        => message == WindowMessage.Hotkey && wParam == CancelDragHotkeyId;
}
