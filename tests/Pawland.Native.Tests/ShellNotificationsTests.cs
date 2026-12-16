using System.Runtime.InteropServices;
using Pawland.Native.Interop;
using Pawland.Native.Windowing;

namespace Pawland.Native.Tests;

/// <summary>
/// 会话恢复、任务栏重建与原始鼠标输入封装测试
/// </summary>
public sealed class ShellNotificationsTests
{
    private const int ExpectedRawInputDeviceSizeOnX64 = 16;

    [Fact]
    public unsafe void RawInputDeviceLayout_MatchesWinUserHeaderOnX64()
    {
        Assert.Equal(ExpectedRawInputDeviceSizeOnX64, sizeof(RAWINPUTDEVICE));
        Assert.Equal(8, Marshal.OffsetOf<RAWINPUTDEVICE>(nameof(RAWINPUTDEVICE.hwndTarget)).ToInt32());
    }

    [Fact]
    public void RawMouseInput_ZeroHandleReturnsFalse_AndMatchesInputMessage()
    {
        Assert.False(RawMouseInput.TryRegister(IntPtr.Zero));
        Assert.True(RawMouseInput.IsInputMessage(0x00FF));
        Assert.False(RawMouseInput.IsInputMessage(0x0000));
    }

    [Fact]
    public void RegisterTaskbarCreated_ReturnsNonZeroMessageId()
    {
        Assert.NotEqual(0u, WindowMessage.RegisterTaskbarCreated());
    }

    [Fact]
    public void SessionNotification_ZeroOrBogusHandle_ReturnsFalse()
    {
        Assert.False(SessionNotification.TryRegister(IntPtr.Zero));
        Assert.False(SessionNotification.TryUnregister(IntPtr.Zero));
        Assert.False(SessionNotification.TryRegister(new IntPtr(0x1234)));
        Assert.False(SessionNotification.TryUnregister(new IntPtr(0x1234)));
    }

    [Theory]
    [InlineData(0x02B1, 0x1, true)]
    [InlineData(0x02B1, 0x3, true)]
    [InlineData(0x02B1, 0x8, true)]
    [InlineData(0x02B1, 0x2, false)]
    [InlineData(0x02B1, 0x7, false)]
    [InlineData(0x001A, 0x8, false)]
    [InlineData(0x007E, 0x1, false)]
    public void SessionNotification_IsSessionResumeMessage_MatchesUnlockAndReconnect(
        int message,
        int wParam,
        bool expected)
    {
        Assert.Equal(expected, SessionNotification.IsSessionResumeMessage(message, new IntPtr(wParam)));
    }
}
