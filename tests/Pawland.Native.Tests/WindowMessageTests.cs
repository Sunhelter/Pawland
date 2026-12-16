using Pawland.Native.Windowing;

namespace Pawland.Native.Tests;

/// <summary>
/// 窗口消息常量与拓扑变更判定
/// </summary>
public sealed class WindowMessageTests
{
    [Fact]
    public void Constants_MatchWin32Values()
    {
        Assert.Equal(0x001A, WindowMessage.SettingChange);
        Assert.Equal(0x0047, WindowMessage.WindowPosChanged);
        Assert.Equal(0x007E, WindowMessage.DisplayChange);
        Assert.Equal(0x00FF, WindowMessage.Input);
        Assert.Equal(0x02B1, WindowMessage.SessionChange);
        Assert.Equal(0x02E0, WindowMessage.DpiChanged);
        Assert.Equal(0x002F, WindowMessage.WorkAreaSettingAction);
    }

    [Fact]
    public void IsWorkAreaSettingChange_MatchesSettingChangeWithWorkAreaAction()
    {
        Assert.True(WindowMessage.IsWorkAreaSettingChange(0x001A, new IntPtr(0x002F)));
    }

    [Theory]
    [InlineData(0x001A, 0x0000)]
    [InlineData(0x001A, 0x002E)]
    [InlineData(0x007E, 0x002F)]
    [InlineData(0x02E0, 0x002F)]
    [InlineData(0x0000, 0x002F)]
    public void IsWorkAreaSettingChange_RejectsOtherMessagesOrActions(int message, int wParam)
    {
        Assert.False(WindowMessage.IsWorkAreaSettingChange(message, new IntPtr(wParam)));
    }

    [Theory]
    [InlineData(0x007E, 0x0000, true)]
    [InlineData(0x007E, 0x002F, true)]
    [InlineData(0x001A, 0x002F, true)]
    [InlineData(0x001A, 0x0000, false)]
    [InlineData(0x02E0, 0x0000, false)]
    [InlineData(0x0312, 0x002F, false)]
    public void IsDisplayTopologyChange_MatchesDisplayAndWorkAreaChanges(int message, int wParam, bool expected)
    {
        Assert.Equal(expected, WindowMessage.IsDisplayTopologyChange(message, new IntPtr(wParam)));
    }
}
