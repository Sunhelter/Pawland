using Pawland.Native.Windowing;

namespace Pawland.Native.Tests;

/// <summary>
/// 会话恢复与任务栏重建消息封装测试
/// </summary>
public sealed class ShellNotificationsTests
{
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
