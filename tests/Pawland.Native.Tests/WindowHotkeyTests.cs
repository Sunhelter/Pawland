using Pawland.Native.Windowing;

namespace Pawland.Native.Tests;

/// <summary>
/// 取消拖拽热键封装的判定与失败路径：注册/注销在句柄无效时只返回 <see langword="false"/>，
/// 消息识别按热键 ID 精确匹配，避免把其他窗口热键当成 Esc。
/// </summary>
public sealed class WindowHotkeyTests
{
    /// <summary><c>WM_HOTKEY</c> 的消息号。</summary>
    private const int HotkeyMessage = 0x0312;

    [Fact]
    public void IsCancelKeyMessage_MatchesRegisteredHotkey()
    {
        Assert.True(WindowHotkey.IsCancelKeyMessage(HotkeyMessage, new IntPtr(WindowHotkey.CancelDragHotkeyId)));
    }

    [Fact]
    public void IsCancelKeyMessage_RejectsOtherHotkeyIds()
    {
        Assert.False(WindowHotkey.IsCancelKeyMessage(HotkeyMessage, new IntPtr(WindowHotkey.CancelDragHotkeyId + 1)));
        Assert.False(WindowHotkey.IsCancelKeyMessage(HotkeyMessage, IntPtr.Zero));
    }

    [Fact]
    public void IsCancelKeyMessage_RejectsOtherMessages()
    {
        Assert.False(WindowHotkey.IsCancelKeyMessage(0x0100, new IntPtr(WindowHotkey.CancelDragHotkeyId)));
    }

    [Fact]
    public void TryRegisterCancelKey_WithZeroHandle_ReturnsFalse()
    {
        Assert.False(WindowHotkey.TryRegisterCancelKey(IntPtr.Zero));
        Assert.False(WindowHotkey.TryUnregisterCancelKey(IntPtr.Zero));
    }
}
