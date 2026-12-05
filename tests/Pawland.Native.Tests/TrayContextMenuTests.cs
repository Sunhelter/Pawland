using Pawland.Native.Menu;

namespace Pawland.Native.Tests;

/// <summary>
/// 原生托盘菜单的命令分配与参数校验。这里只构造并释放菜单句柄，不弹出窗口，因此不需要用户交互。
/// </summary>
public sealed class TrayContextMenuTests
{
    [Fact]
    public void AddItem_AssignsSequentialCommandIds()
    {
        using var menu = new TrayContextMenu();

        uint first = menu.AddItem("隐藏小猫");
        uint second = menu.AddItem("设置…");
        uint third = menu.AddItem("退出 Pawland");

        Assert.Equal(1u, first);
        Assert.Equal(2u, second);
        Assert.Equal(3u, third);
    }

    [Fact]
    public void AddSeparator_DoesNotConsumeCommandId()
    {
        using var menu = new TrayContextMenu();

        menu.AddItem("隐藏小猫");
        menu.AddSeparator();
        uint next = menu.AddItem("退出 Pawland");

        Assert.Equal(2u, next);
    }

    [Fact]
    public void AddItem_EscapesMnemonicMarker()
    {
        using var menu = new TrayContextMenu();

        // 含 & 的文案必须转义成 &&，否则会被 Win32 菜单解析为助记符。
        uint commandId = menu.AddItem("保存 && 退出");

        Assert.Equal(1u, commandId);
    }

    [Theory]
    [InlineData("退出 Pawland", "退出 Pawland")]
    [InlineData("保存 & 退出", "保存 && 退出")]
    [InlineData("保存 && 退出", "保存 &&&& 退出")]
    [InlineData("", "")]
    public void EscapeMnemonic_DoublesAmpersands(string text, string expected)
    {
        Assert.Equal(expected, TrayContextMenu.EscapeMnemonic(text));
    }

    [Fact]
    public void AddItem_WithNullText_ThrowsArgumentNullException()
    {
        using var menu = new TrayContextMenu();

        Assert.Throws<ArgumentNullException>(() => menu.AddItem(null!));
    }

    [Fact]
    public void Show_RejectsZeroWindowHandle()
    {
        using var menu = new TrayContextMenu();

        Assert.Throws<ArgumentException>(() => menu.Show(IntPtr.Zero, 0, 0));
    }

    [Fact]
    public void AddItem_AfterDispose_Throws()
    {
        var menu = new TrayContextMenu();
        menu.Dispose();

        Assert.Throws<ObjectDisposedException>(() => menu.AddItem("隐藏小猫"));
    }

    [Fact]
    public void Show_AfterDispose_Throws()
    {
        var menu = new TrayContextMenu();
        menu.Dispose();

        Assert.Throws<ObjectDisposedException>(() => menu.Show(new IntPtr(0x1234), 0, 0));
    }

    [Fact]
    public void Dispose_IsIdempotent()
    {
        var menu = new TrayContextMenu();

        menu.Dispose();
        menu.Dispose();
    }
}
