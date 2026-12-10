using Pawland.Native.Interop;

namespace Pawland.Native.Tray;

/// <summary>托盘图标的点击类型。</summary>
public enum TrayIconClickKind
{
    Left,
    Right,
}

/// <summary>托盘图标点击事件参数，坐标是回调携带的屏幕像素锚点，可直接用于定位菜单。</summary>
public sealed class TrayIconClickEventArgs(TrayIconClickKind kind, int screenX, int screenY) : EventArgs
{
    public TrayIconClickKind Kind { get; } = kind;

    public int ScreenX { get; } = screenX;

    public int ScreenY { get; } = screenY;
}

/// <summary>任务栏通知区域图标（Shell_NotifyIcon 的薄封装），回调经宿主窗口的窗口过程转交给 <see cref="ProcessCallback"/>（ADR-0004）。</summary>
public sealed class TrayIcon : IDisposable
{
    private const uint IconId = 1;

    private readonly IntPtr _ownerHwnd;
    private readonly uint _callbackMessage;
    private readonly uint _taskbarCreatedMessage;

    private IntPtr _iconHandle;
    private bool _ownsIconHandle;
    private string _toolTip;

    // 调用方是否要求图标常驻。与 _visible 分开，登记失败后仍能重试。
    private bool _shouldBeVisible;

    private bool _visible;
    private bool _disposed;

    public TrayIcon(IntPtr ownerHwnd, uint callbackMessage, string? iconPath, string? toolTip = "")
    {
        if (ownerHwnd == IntPtr.Zero)
        {
            throw new ArgumentException("承接托盘回调的窗口句柄不能为零。", nameof(ownerHwnd));
        }

        _ownerHwnd = ownerHwnd;
        _callbackMessage = callbackMessage;
        _taskbarCreatedMessage = NativeMethods.RegisterWindowMessage("TaskbarCreated");
        _toolTip = toolTip ?? string.Empty;
        _iconHandle = LoadIconHandle(iconPath);
    }

    public event EventHandler<TrayIconClickEventArgs>? Clicked;

    // 资源管理器重启后的广播消息号，宿主窗口收到时应调用 Refresh。
    public uint TaskbarCreatedMessage => _taskbarCreatedMessage;

    public bool IsVisible => _visible;

    public bool Show()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        _shouldBeVisible = true;
        return TryRegister();
    }

    public void Refresh()
    {
        if (_disposed || !_shouldBeVisible)
        {
            return;
        }

        if (_visible)
        {
            // 外壳已丢失图标，先清除本地登记状态，否则随后的 NIM_ADD 会因重复登记而失败。
            NOTIFYICONDATAW stale = CreateData(0);
            NativeMethods.Shell_NotifyIcon(NativeMethods.NIM_DELETE, ref stale);
            _visible = false;
        }

        TryRegister();
    }

    public void UpdateToolTip(string? toolTip)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        _toolTip = toolTip ?? string.Empty;
        if (!_visible)
        {
            return;
        }

        NOTIFYICONDATAW data = CreateData(NativeMethods.NIF_TIP | NativeMethods.NIF_SHOWTIP);
        NativeMethods.Shell_NotifyIcon(NativeMethods.NIM_MODIFY, ref data);
    }

    // v4 通知：lParam 低 16 位为事件类型，wParam 携带屏幕锚点。
    public void ProcessCallback(IntPtr wParam, IntPtr lParam)
    {
        if (_disposed)
        {
            return;
        }

        uint notification = (uint)(lParam.ToInt64() & 0xFFFF);
        TrayIconClickKind? kind = notification switch
        {
            NativeMethods.NIN_SELECT or NativeMethods.NIN_KEYSELECT => TrayIconClickKind.Left,
            NativeMethods.WM_CONTEXTMENU => TrayIconClickKind.Right,
            _ => null,
        };

        if (kind is null)
        {
            return;
        }

        int screenX = unchecked((short)(wParam.ToInt64() & 0xFFFF));
        int screenY = unchecked((short)((wParam.ToInt64() >> 16) & 0xFFFF));
        Clicked?.Invoke(this, new TrayIconClickEventArgs(kind.Value, screenX, screenY));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        if (_visible)
        {
            NOTIFYICONDATAW data = CreateData(0);
            NativeMethods.Shell_NotifyIcon(NativeMethods.NIM_DELETE, ref data);
            _visible = false;
        }

        if (_iconHandle != IntPtr.Zero && _ownsIconHandle)
        {
            NativeMethods.DestroyIcon(_iconHandle);
        }

        _iconHandle = IntPtr.Zero;
        _ownsIconHandle = false;
        _disposed = true;
    }

    private unsafe NOTIFYICONDATAW CreateData(uint flags)
    {
        var data = new NOTIFYICONDATAW
        {
            cbSize = (uint)sizeof(NOTIFYICONDATAW),
            hWnd = _ownerHwnd,
            uID = IconId,
            uFlags = flags,
            uCallbackMessage = _callbackMessage,
            hIcon = _iconHandle,
        };

        // 局部结构体的固定缓冲区已固定，可直接取指针写入提示文本；外壳只认前 127 个字符。
        string tipText = _toolTip.Length <= 127 ? _toolTip : _toolTip[..127];
        var buffer = new Span<char>(data.szTip, 128);
        buffer.Clear();
        tipText.AsSpan().CopyTo(buffer);

        return data;
    }

    private bool TryRegister()
    {
        if (_visible)
        {
            return true;
        }

        NOTIFYICONDATAW data = CreateData(NativeMethods.NIF_MESSAGE | NativeMethods.NIF_ICON | NativeMethods.NIF_TIP | NativeMethods.NIF_SHOWTIP);
        if (!NativeMethods.Shell_NotifyIcon(NativeMethods.NIM_ADD, ref data))
        {
            return false;
        }

        // 切到 v4 通知后回调才携带屏幕锚点并用 WM_CONTEXTMENU 表示右键；失败时图标仍在，无需回滚。
        NOTIFYICONDATAW version = CreateVersionData();
        NativeMethods.Shell_NotifyIcon(NativeMethods.NIM_SETVERSION, ref version);

        _visible = true;
        return true;
    }

    private unsafe NOTIFYICONDATAW CreateVersionData()
    {
        return new NOTIFYICONDATAW
        {
            cbSize = (uint)sizeof(NOTIFYICONDATAW),
            hWnd = _ownerHwnd,
            uID = IconId,
            uVersion = NativeMethods.NOTIFYICON_VERSION_4,
        };
    }

    private IntPtr LoadIconHandle(string? iconPath)
    {
        int size = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXSMICON);
        if (size <= 0)
        {
            size = 16;
        }

        if (!string.IsNullOrWhiteSpace(iconPath) && File.Exists(iconPath))
        {
            IntPtr handle = NativeMethods.LoadImage(IntPtr.Zero, iconPath, NativeMethods.IMAGE_ICON, size, size, NativeMethods.LR_LOADFROMFILE);
            if (handle != IntPtr.Zero)
            {
                _ownsIconHandle = true;
                return handle;
            }
        }

        _ownsIconHandle = false;
        return NativeMethods.LoadIcon(IntPtr.Zero, NativeMethods.IDI_APPLICATION);
    }
}
