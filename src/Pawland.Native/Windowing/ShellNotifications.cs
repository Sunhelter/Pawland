using Pawland.Native.Interop;

namespace Pawland.Native.Windowing;

/// <summary>
/// 会话状态变更通知管理
/// </summary>
public static class SessionNotification
{
    public const int ConsoleConnect = WindowingInterop.WTS_CONSOLE_CONNECT;

    public const int RemoteConnect = WindowingInterop.WTS_REMOTE_CONNECT;

    public const int SessionUnlock = WindowingInterop.WTS_SESSION_UNLOCK;

    public static bool TryRegister(IntPtr handle)
    {
        if (handle == IntPtr.Zero)
        {
            return false;
        }

        return WindowingInterop.WTSRegisterSessionNotification(handle, WindowingInterop.NOTIFY_FOR_THIS_SESSION);
    }

    public static bool TryUnregister(IntPtr handle)
    {
        if (handle == IntPtr.Zero)
        {
            return false;
        }

        return WindowingInterop.WTSUnRegisterSessionNotification(handle);
    }

    public static bool IsSessionResumeMessage(int message, IntPtr wParam)
        => message == WindowMessage.SessionChange
            && wParam.ToInt64() is ConsoleConnect or RemoteConnect or SessionUnlock;
}

/// <summary>
/// 原始鼠标输入事件订阅
/// </summary>
public static class RawMouseInput
{
    public static unsafe bool TryRegister(IntPtr handle)
    {
        if (handle == IntPtr.Zero)
        {
            return false;
        }

        var device = new RAWINPUTDEVICE
        {
            usUsagePage = WindowingInterop.HID_USAGE_PAGE_GENERIC,
            usUsage = WindowingInterop.HID_USAGE_GENERIC_MOUSE,
            dwFlags = WindowingInterop.RIDEV_INPUTSINK,
            hwndTarget = handle,
        };

        return WindowingInterop.RegisterRawInputDevices(ref device, 1, (uint)sizeof(RAWINPUTDEVICE));
    }

    public static unsafe bool TryUnregister()
    {
        var device = new RAWINPUTDEVICE
        {
            usUsagePage = WindowingInterop.HID_USAGE_PAGE_GENERIC,
            usUsage = WindowingInterop.HID_USAGE_GENERIC_MOUSE,
            dwFlags = WindowingInterop.RIDEV_REMOVE,
            hwndTarget = IntPtr.Zero,
        };

        return WindowingInterop.RegisterRawInputDevices(ref device, 1, (uint)sizeof(RAWINPUTDEVICE));
    }

    public static bool IsInputMessage(int message) => message == WindowMessage.Input;
}
