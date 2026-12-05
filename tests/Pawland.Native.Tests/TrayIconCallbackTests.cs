using Pawland.Native.Tray;

namespace Pawland.Native.Tests;

/// <summary>
/// 托盘回调编码解析：v4 通知把事件类型放在 lParam 低 16 位，wParam 低 16 位为锚点 X、高 16 位为 Y。
/// 编码写错不会抛异常，只会让菜单弹到错误位置或完全不弹，因此逐项固定。
/// </summary>
public sealed class TrayIconCallbackTests
{
    private const uint NinSelect = 0x0400;
    private const uint NinKeySelect = 0x0401;
    private const uint WmContextMenu = 0x007B;
    private const uint NinPopupOpen = 0x0406;
    private const uint NinBalloonShow = 0x0404;

    [Fact]
    public void LeftClick_ReportsScreenAnchor()
    {
        (TrayIcon icon, List<TrayIconClickEventArgs> clicks) = CreateIcon();
        using (icon)
        {
            icon.ProcessCallback(MakePoint(120, 2400), Notification(NinSelect));
        }

        TrayIconClickEventArgs click = Assert.Single(clicks);
        Assert.Equal(TrayIconClickKind.Left, click.Kind);
        Assert.Equal(120, click.ScreenX);
        Assert.Equal(2400, click.ScreenY);
    }

    [Fact]
    public void KeyboardSelect_IsTreatedAsLeftClick()
    {
        (TrayIcon icon, List<TrayIconClickEventArgs> clicks) = CreateIcon();
        using (icon)
        {
            icon.ProcessCallback(MakePoint(16, 32), Notification(NinKeySelect));
        }

        TrayIconClickEventArgs click = Assert.Single(clicks);
        Assert.Equal(TrayIconClickKind.Left, click.Kind);
        Assert.Equal(16, click.ScreenX);
        Assert.Equal(32, click.ScreenY);
    }

    [Fact]
    public void ContextMenuRequest_IsTreatedAsRightClick()
    {
        (TrayIcon icon, List<TrayIconClickEventArgs> clicks) = CreateIcon();
        using (icon)
        {
            icon.ProcessCallback(MakePoint(1919, 2492), Notification(WmContextMenu));
        }

        TrayIconClickEventArgs click = Assert.Single(clicks);
        Assert.Equal(TrayIconClickKind.Right, click.Kind);
        Assert.Equal(1919, click.ScreenX);
        Assert.Equal(2492, click.ScreenY);
    }

    [Theory]
    [InlineData(NinPopupOpen)]
    [InlineData(NinBalloonShow)]
    public void UnrelatedNotifications_AreIgnored(uint notification)
    {
        (TrayIcon icon, List<TrayIconClickEventArgs> clicks) = CreateIcon();
        using (icon)
        {
            icon.ProcessCallback(MakePoint(10, 10), Notification(notification));
        }

        Assert.Empty(clicks);
    }

    [Fact]
    public void NegativeAnchor_IsSignExtended()
    {
        // 副屏在主屏左侧时 X 为负，回调里的 16 位无符号值必须按有符号还原。
        (TrayIcon icon, List<TrayIconClickEventArgs> clicks) = CreateIcon();
        using (icon)
        {
            icon.ProcessCallback(MakePoint(-1920, -20), Notification(WmContextMenu));
        }

        TrayIconClickEventArgs click = Assert.Single(clicks);
        Assert.Equal(-1920, click.ScreenX);
        Assert.Equal(-20, click.ScreenY);
    }

    [Fact]
    public void Constructor_RejectsZeroWindowHandle()
    {
        Assert.Throws<ArgumentException>(() => new TrayIcon(IntPtr.Zero, 0x8001, iconPath: null));
    }

    /// <summary>构造图标对象但不登记到通知区域：整个测试过程不会在任务栏留下图标。</summary>
    private static (TrayIcon Icon, List<TrayIconClickEventArgs> Clicks) CreateIcon()
    {
        var clicks = new List<TrayIconClickEventArgs>();
        var icon = new TrayIcon(new IntPtr(0x1234), 0x8001, iconPath: null);
        icon.Clicked += (_, e) => clicks.Add(e);
        return (icon, clicks);
    }

    private static IntPtr MakePoint(int x, int y) => new((y << 16) | (x & 0xFFFF));

    private static IntPtr Notification(uint value) => new(unchecked((long)value));
}
