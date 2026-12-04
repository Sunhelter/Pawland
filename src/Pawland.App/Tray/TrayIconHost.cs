using System.Windows.Interop;
using Pawland.Native.Menu;
using Pawland.Native.Tray;

namespace Pawland.App.Tray;

/// <summary>
/// 托盘图标宿主：用一个不可见窗口承接 <see cref="TrayIcon"/> 的回调，并在右键时弹出
/// <see cref="TrayContextMenu"/>。图标与菜单壳都在 Native，文案与动作留在 App 层（ADR-0004）。
/// </summary>
internal sealed class TrayIconHost : IDisposable
{
    /// <summary>托盘回调消息号，取 WM_APP + 1 以避开系统消息区间。</summary>
    private const uint TrayCallbackMessage = 0x8001;

    private const int WsPopup = unchecked((int)0x80000000);

    private readonly HwndSource _messageSource;
    private readonly TrayIcon _icon;

    private bool _petVisible = true;
    private bool _isMenuOpen;
    private bool _disposed;

    /// <param name="iconPath">图标文件路径；不存在时托底为系统默认图标。</param>
    public TrayIconHost(string iconPath)
    {
        // 无 WS_VISIBLE 的弹出窗口：创建后不可见，只用来接收消息与承接菜单的前台状态。
        var parameters = new HwndSourceParameters("PawlandTrayMessageWindow")
        {
            Width = 0,
            Height = 0,
            WindowStyle = WsPopup,
        };
        _messageSource = new HwndSource(parameters);
        _messageSource.AddHook(WndProc);

        _icon = new TrayIcon(_messageSource.Handle, TrayCallbackMessage, iconPath, "Pawland · 爪爪岛");
        _icon.Clicked += OnIconClicked;
    }

    public event EventHandler? TogglePetRequested;

    public event EventHandler? OpenSettingsRequested;

    /// <summary>临时测试入口：打开油猴脚本配对页（ADR-0008）。</summary>
    public event EventHandler? PairScriptRequested;

    public event EventHandler? ExitRequested;

    /// <summary>把图标登记到通知区域。</summary>
    public void Show()
    {
        _icon.Show();
    }

    /// <summary>同步小猫可见状态，决定菜单首项是「隐藏小猫」还是「显示小猫」。</summary>
    /// <param name="visible">小猫当前是否可见。</param>
    public void UpdatePetVisibility(bool visible)
    {
        _petVisible = visible;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _icon.Clicked -= OnIconClicked;
        _icon.Dispose();
        _messageSource.RemoveHook(WndProc);
        _messageSource.Dispose();
        _disposed = true;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if ((uint)msg == TrayCallbackMessage)
        {
            _icon.ProcessCallback(wParam, lParam);
            handled = true;
        }
        else if (_icon.TaskbarCreatedMessage != 0 && (uint)msg == _icon.TaskbarCreatedMessage)
        {
            // RegisterWindowMessage 失败会返回 0（即 WM_NULL），此时不能把菜单收尾的 WM_NULL 当成重启广播。
            _icon.Refresh();
            handled = true;
        }

        return IntPtr.Zero;
    }

    private void OnIconClicked(object? sender, TrayIconClickEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        if (e.Kind == TrayIconClickKind.Left)
        {
            Dispatch(() => TogglePetRequested?.Invoke(this, EventArgs.Empty));
            return;
        }

        // TrackPopupMenuEx 会开嵌套模态消息循环，期间可能再次进到这里。
        if (_isMenuOpen)
        {
            return;
        }

        _isMenuOpen = true;
        try
        {
            ShowMenu(e.ScreenX, e.ScreenY);
        }
        finally
        {
            _isMenuOpen = false;
        }
    }

    private void ShowMenu(int screenX, int screenY)
    {
        uint selected;
        uint toggleCommand;
        uint settingsCommand;
        uint pairCommand;
        uint exitCommand;

        using (var menu = new TrayContextMenu())
        {
            toggleCommand = menu.AddItem(_petVisible ? "隐藏小猫" : "显示小猫");
            settingsCommand = menu.AddItem("设置…");
            pairCommand = menu.AddItem("配对油猴脚本（测试）");
            menu.AddSeparator();
            exitCommand = menu.AddItem("退出 Pawland");

            selected = menu.Show(_messageSource.Handle, screenX, screenY);
        }

        // 菜单是模态的，返回时应用可能已被其他路径关掉。
        if (_disposed)
        {
            return;
        }

        if (selected == toggleCommand)
        {
            Dispatch(() => TogglePetRequested?.Invoke(this, EventArgs.Empty));
        }
        else if (selected == settingsCommand)
        {
            Dispatch(() => OpenSettingsRequested?.Invoke(this, EventArgs.Empty));
        }
        else if (selected == pairCommand)
        {
            Dispatch(() => PairScriptRequested?.Invoke(this, EventArgs.Empty));
        }
        else if (selected == exitCommand)
        {
            Dispatch(() => ExitRequested?.Invoke(this, EventArgs.Empty));
        }
    }

    /// <summary>把动作推迟到当前消息处理结束之后，避免在窗口过程里关窗口、退出应用。</summary>
    private void Dispatch(Action action)
    {
        _messageSource.Dispatcher.InvokeAsync(action);
    }
}
