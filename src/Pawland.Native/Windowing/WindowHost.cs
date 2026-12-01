using System.Runtime.InteropServices;
using Pawland.Native.Interop;

namespace Pawland.Native.Windowing;

/// <summary>
/// 窗口宿主样式操作：把 <see cref="ExtendedWindowStyle"/> 的位掩码落到真实 <c>HWND</c> 上。
/// 断言失败一律返回 <see langword="false"/>，不抛异常，便于启动阶段降级。
/// </summary>
public static class WindowHost
{
    /// <summary>
    /// 为窗口追加 <c>WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW</c> 并强制重算非客户区。
    /// 样式已具备时仍会触发一次 <c>SetWindowPos</c>，确保 <c>SWP_FRAMECHANGED</c> 让系统刷新窗口框架。
    /// </summary>
    /// <param name="handle">目标窗口句柄。</param>
    /// <returns>读取样式与写回样式都成功时返回 <see langword="true"/>。</returns>
    public static bool TryApplyNonActivatingToolWindow(IntPtr handle)
    {
        if (handle == IntPtr.Zero)
        {
            return false;
        }

        var current = ReadExtendedStyle(handle);
        if (current is null)
        {
            return false;
        }

        var updated = ExtendedWindowStyle.AddNonActivatingToolWindow(current.Value);
        if (updated != current.Value && !WriteExtendedStyle(handle, updated))
        {
            return false;
        }

        // SetWindowPos 的 Z 序、位置、尺寸全部保持不变，只让系统重算非客户区样式。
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

    /// <summary>
    /// 以不抢焦点的方式调整置顶状态：<c>HWND_TOPMOST</c> 或 <c>HWND_NOTOPMOST</c>，
    /// 位置与尺寸不变，且整个过程不会激活窗口（ADR-0006）。
    /// </summary>
    /// <param name="handle">目标窗口句柄。</param>
    /// <param name="topMost">为 <see langword="true"/> 时置顶，否则取消置顶。</param>
    /// <returns>系统调用成功时返回 <see langword="true"/>。</returns>
    public static bool TrySetTopMost(IntPtr handle, bool topMost)
    {
        if (handle == IntPtr.Zero)
        {
            return false;
        }

        var insertAfter = topMost ? WindowingInterop.HWND_TOPMOST : WindowingInterop.HWND_NOTOPMOST;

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

    /// <summary>读取扩展样式；句柄无效时返回 <see langword="null"/>。</summary>
    /// <param name="handle">目标窗口句柄。</param>
    private static int? ReadExtendedStyle(IntPtr handle)
    {
        // 成功时系统不清零上一个错误码，必须先置零再判断返回值，否则“样式为 0”会被误判成失败。
        Marshal.SetLastPInvokeError(0);
        var value = WindowingInterop.GetWindowLongPtr(handle, WindowingInterop.GWL_EXSTYLE);
        if (value == IntPtr.Zero && Marshal.GetLastPInvokeError() != 0)
        {
            return null;
        }

        return unchecked((int)value.ToInt64());
    }

    /// <summary>写回扩展样式；返回 <see langword="false"/> 表示写入被系统拒绝。</summary>
    /// <param name="handle">目标窗口句柄。</param>
    /// <param name="exStyle">新的扩展样式。</param>
    private static bool WriteExtendedStyle(IntPtr handle, int exStyle)
    {
        Marshal.SetLastPInvokeError(0);
        var previous = WindowingInterop.SetWindowLongPtr(handle, WindowingInterop.GWL_EXSTYLE, new IntPtr(exStyle));

        return previous != IntPtr.Zero || Marshal.GetLastPInvokeError() == 0;
    }
}
