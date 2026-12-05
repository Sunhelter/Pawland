using Pawland.Core.Forms;
using Pawland.Native.Windowing;

namespace Pawland.Native.Tests;

/// <summary>
/// 显示器查询的冒烟测试：真实显示器数据来自运行环境，这里只断言映射结果满足物理约束
/// （工作区不为空、DPI 不低于 96、工作区不超出显示器范围）。
/// </summary>
public sealed class MonitorQueryTests
{
    [Fact]
    public void PrimaryWorkArea_IsUsable()
    {
        PixelRect workArea = MonitorQuery.PrimaryWorkArea;

        Assert.False(workArea.IsEmpty);
    }

    [Fact]
    public void Primary_WorkAreaIsInsideMonitorArea()
    {
        MonitorInfo primary = MonitorQuery.Primary;

        Assert.False(primary.Monitor.IsEmpty);
        Assert.True(primary.WorkArea.Left >= primary.Monitor.Left);
        Assert.True(primary.WorkArea.Top >= primary.Monitor.Top);
        Assert.True(primary.WorkArea.Right <= primary.Monitor.Right);
        Assert.True(primary.WorkArea.Bottom <= primary.Monitor.Bottom);
    }

    [Fact]
    public void FromPoint_InPrimaryMonitor_ReturnsNonEmptyRects()
    {
        MonitorInfo info = MonitorQuery.FromPoint(new PixelPoint(10, 10));

        Assert.False(info.Monitor.IsEmpty);
        Assert.False(info.WorkArea.IsEmpty);
        Assert.True(info.Dpi >= DpiConversion.DefaultDpi);
        Assert.True(info.Scale >= 1.0);
    }

    [Fact]
    public void DpiForMonitor_WithZeroHandle_FallsBackToDefault()
    {
        Assert.Equal(DpiConversion.DefaultDpi, MonitorQuery.DpiForMonitor(IntPtr.Zero));
    }

    [Fact]
    public void DpiForWindow_WithZeroHandle_StillReturnsValidDpi()
    {
        Assert.True(MonitorQuery.DpiForWindow(IntPtr.Zero) >= DpiConversion.DefaultDpi);
    }

    [Fact]
    public void FromHandle_WithZeroHandle_ReturnsPrimaryMonitor()
    {
        MonitorInfo fromHandle = MonitorQuery.FromHandle(IntPtr.Zero);

        Assert.Equal(MonitorQuery.Primary.Monitor, fromHandle.Monitor);
    }
}
