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
