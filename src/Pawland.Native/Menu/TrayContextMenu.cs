using Pawland.Native.Interop;

namespace Pawland.Native.Menu;

/// <summary>托盘右键菜单（原生 TrackPopupMenuEx），文案与业务语义全部由调用方传入（ADR-0004）。</summary>
public sealed class TrayContextMenu : IDisposable
{
    private readonly IntPtr _handle;
    private uint _nextCommandId = 1;
    private bool _disposed;

    public TrayContextMenu()
    {
        _handle = NativeMethods.CreatePopupMenu();
        if (_handle == IntPtr.Zero)
        {
            throw new InvalidOperationException("创建弹出菜单失败。");
        }
    }

    // 命令 ID 从 1 递增，与 Show 的返回值比较即可判断选中项；0 保留给「取消」。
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

    // 内嵌 & 必须双写，否则会被 Win32 菜单当成助记符前缀。
    internal static string EscapeMnemonic(string? text)
    {
        return (text ?? string.Empty).Replace("&", "&&", StringComparison.Ordinal);
    }

    public void AddSeparator()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!NativeMethods.AppendMenu(_handle, NativeMethods.MF_SEPARATOR, 0, null))
        {
            throw new InvalidOperationException("追加分隔线失败。");
        }
    }

    public uint Show(IntPtr ownerHwnd, int screenX, int screenY)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (ownerHwnd == IntPtr.Zero)
        {
            throw new ArgumentException("承接菜单消息的窗口句柄不能为零。", nameof(ownerHwnd));
        }

        // 先把宿主窗口设为前台，菜单才会在点击外部时自动关闭；关闭后补一条 WM_NULL 解除前台锁定状态。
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
