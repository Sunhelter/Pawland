using Pawland.Native.Interop;

namespace Pawland.Native.Tray;

/// <summary>
/// 任务栏通知区域图标（<c>Shell_NotifyIcon</c> 的薄封装）。图标本身不创建窗口：
/// 点击与菜单请求投递到构造时传入的窗口句柄，由该窗口在自己的窗口过程里调用
/// <see cref="ProcessCallback"/> 转交，事件由此抛出。见 ADR-0004。
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private const uint IconId = 1;

    private readonly IntPtr _ownerHwnd;
    private readonly uint _callbackMessage;
    private readonly uint _taskbarCreatedMessage;

    private IntPtr _iconHandle;
    private bool _ownsIconHandle;
    private string _toolTip;

    /// <summary>调用方是否要求图标常驻。与 <see cref="_visible"/> 分开，登记失败后仍能重试。</summary>
    private bool _shouldBeVisible;

    /// <summary>图标当前是否已在外壳登记成功。</summary>
    private bool _visible;

    private bool _disposed;

    /// <summary>
    /// 创建托盘图标对象，并立即按 <paramref name="iconPath"/> 加载图标（文件缺失时退化为系统默认图标）。
    /// 图标在调用 <see cref="Show"/> 之前不会出现在任务栏。
    /// </summary>
    /// <param name="ownerHwnd">承接图标回调的窗口句柄，不能为零。</param>
    /// <param name="callbackMessage">图标回调消息号，窗口过程据此识别托盘消息（建议取 <c>WM_APP + n</c>）。</param>
    /// <param name="iconPath">图标文件路径；为空或不存在时使用系统默认图标。</param>
    /// <param name="toolTip">悬停提示文本，超过 127 字符会被截断。</param>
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

    /// <summary>左键点击（含键盘选中）或右键菜单请求时触发。</summary>
    public event EventHandler<TrayIconClickEventArgs>? Clicked;

    /// <summary>
    /// 资源管理器重启后广播的消息号（<c>TaskbarCreated</c>）。宿主窗口收到该消息时应调用 <see cref="Refresh"/>。
    /// </summary>
    public uint TaskbarCreatedMessage => _taskbarCreatedMessage;

    /// <summary>通知区域是否已登记本图标。</summary>
    public bool IsVisible => _visible;

    /// <summary>将图标添加到通知区域；已添加时直接返回成功。</summary>
    /// <returns>登记成功返回 <see langword="true"/>；外壳不可用（例如资源管理器重启中）返回 <see langword="false"/>。</returns>
    public bool Show()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        _shouldBeVisible = true;
        return TryRegister();
    }

    /// <summary>
    /// 资源管理器重启后重新登记图标。只要调用方仍在要求常驻就重试，
    /// 因此首次登记失败（登录瞬间、外壳未就绪）之后的下一次广播仍能补上。
    /// </summary>
    public void Refresh()
    {
        if (_disposed || !_shouldBeVisible)
        {
            return;
        }

        if (_visible)
        {
            // 外壳已丢失图标，先清除本地登记状态再重新注册，避免 NIM_ADD 因重复登记而失败。
            NOTIFYICONDATAW stale = CreateData(0);
            NativeMethods.Shell_NotifyIcon(NativeMethods.NIM_DELETE, ref stale);
            _visible = false;
        }

        TryRegister();
    }

    /// <summary>更新悬停提示文本；图标未登记时仅保存文本供后续生效。</summary>
    /// <param name="toolTip">新的悬停提示文本，超过 127 字符会被截断。</param>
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

    /// <summary>解析图标回调消息并抛出 <see cref="Clicked"/>。由宿主窗口在窗口过程中调用。</summary>
    /// <param name="wParam">窗口过程收到的 wParam（v4 通知下低 16 位为 X、高 16 位为 Y）。</param>
    /// <param name="lParam">窗口过程收到的 lParam（低 16 位为通知事件类型）。</param>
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

    /// <summary>从通知区域移除图标并释放 HICON。</summary>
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

        // 局部结构体的固定缓冲区已固定，可直接取指针写入提示文本。
        string tipText = _toolTip.Length <= 127 ? _toolTip : _toolTip[..127];
        var buffer = new Span<char>(data.szTip, 128);
        buffer.Clear();
        tipText.AsSpan().CopyTo(buffer);

        return data;
    }

    /// <summary>向外壳登记图标；已登记时直接返回成功。</summary>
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

        // 切到 v4 通知，回调才会携带屏幕锚点并用 WM_CONTEXTMENU 表示右键；
        // 失败时图标仍在，只是退化为旧版消息，无需回滚。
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
