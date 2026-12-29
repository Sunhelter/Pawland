using System.Windows.Interop;
using Pawland.App.Diagnostics;
using Pawland.Core.Settings;
using Pawland.Native.Menu;
using Pawland.Native.Tray;

namespace Pawland.App.Tray;

/// <summary>
/// 托盘图标宿主
/// </summary>
internal sealed class TrayIconHost : IDisposable
{
    // 取 WM_APP + 1 以避开系统消息区间。
    private const uint TrayCallbackMessage = 0x8001;

    // 无 WS_VISIBLE 的弹出窗口，只接收消息。
    private const int WsPopup = unchecked((int)0x80000000);

    private readonly HwndSource _messageSource;
    private readonly TrayIcon _icon;

    private bool _isMenuOpen;
    private bool _disposed;

    public TrayIconHost(string iconPath)
    {
        _messageSource = new HwndSource(new HwndSourceParameters("PawlandTrayMessageWindow")
        {
            Width = 0,
            Height = 0,
            WindowStyle = WsPopup,
        });
        _messageSource.AddHook(WndProc);

        string tooltip = AppBuildProfile.Current.IsDebug
            ? "Pawland · 爪爪岛（开发版）"
            : "Pawland · 爪爪岛";
        _icon = new TrayIcon(_messageSource.Handle, TrayCallbackMessage, iconPath, tooltip);
        _icon.Clicked += OnIconClicked;
    }

    public event EventHandler? OpenSettingsRequested;

    public event EventHandler? ExitRequested;

    public void Show() => _icon.Show();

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
            // RegisterWindowMessage 失败返回 0。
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
            UiInteractionLogger.LogClick("TrayIconHost", "left-click", "action=open-settings");
            Dispatch(() => OpenSettingsRequested?.Invoke(this, EventArgs.Empty));
            return;
        }

        // 菜单开嵌套模态循环，期间可能再次进入。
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
        uint settingsCommand;
        uint exitCommand;

        using (var menu = new TrayContextMenu())
        {
            settingsCommand = menu.AddItem("设置…");
            menu.AddSeparator();
            exitCommand = menu.AddItem("退出 Pawland");

            selected = menu.Show(_messageSource.Handle, screenX, screenY);
        }

        // 菜单是模态的，返回时应用可能已被其他路径关闭。
        if (_disposed)
        {
            return;
        }

        if (selected == settingsCommand)
        {
            UiInteractionLogger.LogClick("TrayIconHost", "context-menu", "result=settings");
            Dispatch(() => OpenSettingsRequested?.Invoke(this, EventArgs.Empty));
        }
        else if (selected == exitCommand)
        {
            UiInteractionLogger.LogClick("TrayIconHost", "context-menu", "result=exit");
            Dispatch(() => ExitRequested?.Invoke(this, EventArgs.Empty));
        }
        else
        {
            UiInteractionLogger.LogClick("TrayIconHost", "context-menu", "result=cancel");
        }
    }

    // 推迟到当前消息处理之后。
    private void Dispatch(Action action) => _messageSource.Dispatcher.InvokeAsync(action);
}
