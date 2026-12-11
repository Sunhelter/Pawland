using Pawland.Native.Windowing;

namespace Pawland.Native.Tests;

/// <summary>
/// 扩展样式位运算：掩码取值、置位/清位以及对其余样式位的保留。
/// </summary>
public sealed class ExtendedWindowStyleTests
{
    /// <summary><c>WS_EX_LAYERED</c>，用于验证置位时不会误清其他样式。</summary>
    private const int Layered = 0x0008_0000;

    [Fact]
    public void Masks_MatchWin32Values()
    {
        Assert.Equal(0x0000_0080, ExtendedWindowStyle.ToolWindow);
        Assert.Equal(0x0000_0020, ExtendedWindowStyle.Transparent);
        Assert.Equal(0x0800_0000, ExtendedWindowStyle.NoActivate);
        Assert.Equal(0x0000_0008, ExtendedWindowStyle.TopMost);
        Assert.Equal(0x0004_0000, ExtendedWindowStyle.AppWindow);
        Assert.Equal(0x0800_0080, ExtendedWindowStyle.NonActivatingToolWindowMask);
    }

    [Fact]
    public void AddNonActivatingToolWindow_ClearsAppWindowBit()
    {
        // WS_EX_APPWINDOW 会压过工具窗样式将窗口推回任务栏，置位时必须一并清除。
        int original = ExtendedWindowStyle.AppWindow | Layered;

        int result = ExtendedWindowStyle.AddNonActivatingToolWindow(original);

        Assert.Equal(0, result & ExtendedWindowStyle.AppWindow);
        Assert.Equal(Layered, result & Layered);
        Assert.True(ExtendedWindowStyle.HasNonActivatingToolWindow(result));
    }

    [Fact]
    public void AddNonActivatingToolWindow_FromZero_SetsBothBits()
    {
        int result = ExtendedWindowStyle.AddNonActivatingToolWindow(0);

        Assert.Equal(ExtendedWindowStyle.NoActivate, result & ExtendedWindowStyle.NoActivate);
        Assert.Equal(ExtendedWindowStyle.ToolWindow, result & ExtendedWindowStyle.ToolWindow);
    }

    [Fact]
    public void AddNonActivatingToolWindow_KeepsOtherBits()
    {
        int original = Layered | ExtendedWindowStyle.TopMost;

        int result = ExtendedWindowStyle.AddNonActivatingToolWindow(original);

        Assert.Equal(Layered, result & Layered);
        Assert.Equal(ExtendedWindowStyle.TopMost, result & ExtendedWindowStyle.TopMost);
        Assert.True(ExtendedWindowStyle.HasNonActivatingToolWindow(result));
    }

    [Fact]
    public void AddNonActivatingToolWindow_IsIdempotent()
    {
        int once = ExtendedWindowStyle.AddNonActivatingToolWindow(Layered);
        int twice = ExtendedWindowStyle.AddNonActivatingToolWindow(once);

        Assert.Equal(once, twice);
    }

    [Fact]
    public void RemoveNonActivatingToolWindow_ClearsBothBits_KeepsOthers()
    {
        int style = Layered | ExtendedWindowStyle.TopMost | ExtendedWindowStyle.NonActivatingToolWindowMask;

        int result = ExtendedWindowStyle.RemoveNonActivatingToolWindow(style);

        Assert.False(ExtendedWindowStyle.HasNonActivatingToolWindow(result));
        Assert.Equal(Layered, result & Layered);
        Assert.Equal(ExtendedWindowStyle.TopMost, result & ExtendedWindowStyle.TopMost);
    }

    [Theory]
    [InlineData(0x0800_0080, true)]
    [InlineData(0x0800_0000, false)]
    [InlineData(0x0000_0080, false)]
    [InlineData(0x0000_0000, false)]
    [InlineData(0x0800_00C8, true)]
    [InlineData(0x0808_0088, true)]
    public void HasNonActivatingToolWindow_RequiresBothBits(int style, bool expected)
    {
        Assert.Equal(expected, ExtendedWindowStyle.HasNonActivatingToolWindow(style));
    }

    [Theory]
    [InlineData(0x0000_0008, true)]
    [InlineData(0x0800_0088, true)]
    [InlineData(0x0800_0080, false)]
    public void HasTopMost_ReadsTopMostBit(int style, bool expected)
    {
        Assert.Equal(expected, ExtendedWindowStyle.HasTopMost(style));
    }
}
