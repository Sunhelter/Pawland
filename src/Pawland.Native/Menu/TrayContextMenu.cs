using Pawland.Native.Interop;

namespace Pawland.Native.Menu;

/// <summary>
/// 托盘右键菜单（原生 <c>TrackPopupMenuEx</c>）。菜单由系统绘制与调度，外点关闭、键盘导航都由系统处理；
/// 文案由调用方传入，本类型不含业务语义。见 ADR-0004。
/// </summary>
public sealed class TrayContextMenu : IDisposable
{
    private readonly IntPtr _handle;
    private uint _nextCommandId = 1;
    private bool _disposed;

    /// <summary>创建原生弹出菜单。</summary>
    public TrayContextMenu()
    {
        _handle = NativeMethods.CreatePopupMenu();
        if (_handle == IntPtr.Zero)
        {
            throw new InvalidOperationException("创建弹出菜单失败。");
        }
    }

    /// <summary>追加一个可点击项。</summary>
    /// <param name="text">菜单项文案；其中的 <c>&amp;</c> 会按 Win32 菜单规则转义，不会变成助记符。</param>
    /// <returns>该项的命令 ID，<see cref="Show"/> 返回相同值时表示选中了它。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> 为 <see langword="null"/>。</exception>
    public uint AddItem(string text)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(text);

        uint commandId = _nextCommandId++;
        string escaped = EscapeMnemonic(text);
        if (!NativeMethods.AppendMenu(_handle, NativeMethods.MF_STRING, commandId, escaped))
        {
            throw new InvalidOperationException($"追加菜单项「{text}」失败。");
        }

        return commandId;
    }

    /// <summary>
    /// 将文案中的 <c>&amp;</c> 双写，避免被 Win32 菜单解析为助记符前缀。
    /// </summary>
    /// <param name="text">原始菜单项文案，可以为 <see langword="null"/>。</param>
    /// <returns>可直接传给 <c>AppendMenu</c> 的文案。</returns>
    internal static string EscapeMnemonic(string? text)
    {
        return (text ?? string.Empty).Replace("&", "&&", StringComparison.Ordinal);
    }

    /// <summary>追加一条分隔线。</summary>
    public void AddSeparator()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!NativeMethods.AppendMenu(_handle, NativeMethods.MF_SEPARATOR, 0, null))
        {
            throw new InvalidOperationException("追加分隔线失败。");
        }
    }

    /// <summary>
    /// 在屏幕坐标处弹出菜单并等待选择。
    /// </summary>
    /// <param name="ownerHwnd">承接菜单消息的窗口句柄，通常是托盘消息窗口。</param>
    /// <param name="screenX">屏幕坐标 X（物理像素，与托盘回调给出的锚点一致）。</param>
    /// <param name="screenY">屏幕坐标 Y（物理像素）。</param>
    /// <returns>选中项的命令 ID；取消菜单时返回 0。</returns>
    public uint Show(IntPtr ownerHwnd, int screenX, int screenY)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (ownerHwnd == IntPtr.Zero)
        {
            throw new ArgumentException("承接菜单消息的窗口句柄不能为零。", nameof(ownerHwnd));
        }

        // 先将宿主窗口设为前台，菜单才会在点击菜单外部时自动关闭；
        // 关闭后补一条 WM_NULL，解除前台锁留下的状态（MSDN 托盘菜单标准做法）。
        NativeMethods.SetForegroundWindow(ownerHwnd);
        int command = NativeMethods.TrackPopupMenuEx(
            _handle,
            NativeMethods.TPM_RIGHTBUTTON | NativeMethods.TPM_RETURNCMD | NativeMethods.TPM_NONOTIFY,
            screenX,
            screenY,
            ownerHwnd,
            IntPtr.Zero);
        NativeMethods.PostMessage(ownerHwnd, NativeMethods.WM_NULL, IntPtr.Zero, IntPtr.Zero);

        return command > 0 ? (uint)command : 0u;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        NativeMethods.DestroyMenu(_handle);
        _disposed = true;
    }
}
