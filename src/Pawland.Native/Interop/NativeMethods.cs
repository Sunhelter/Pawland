using System.Runtime.InteropServices;

namespace Pawland.Native.Interop;

/// <summary>
/// 托盘图标所需的 Win32 声明。只保留当前用到的成员，新增 API 时按用途追加并注明常量含义。
/// </summary>
internal static partial class NativeMethods
{
    /// <summary>托盘回调消息编码：v4 通知将事件类型置于 <c>lParam</c> 低 16 位。</summary>
    internal const uint NIN_SELECT = 0x0400;

    /// <summary>键盘选中图标，与左键点击同样处理。</summary>
    internal const uint NIN_KEYSELECT = 0x0401;

    /// <summary>右键菜单请求（v4 通知下取代 WM_RBUTTONUP）。</summary>
    internal const uint WM_CONTEXTMENU = 0x007B;

    // Shell_NotifyIcon 的 dwMessage。
    internal const uint NIM_ADD = 0x00000000;
    internal const uint NIM_MODIFY = 0x00000001;
    internal const uint NIM_DELETE = 0x00000002;
    internal const uint NIM_SETVERSION = 0x00000004;

    // NOTIFYICONDATA.uFlags：成员有效位。
    internal const uint NIF_MESSAGE = 0x00000001;
    internal const uint NIF_ICON = 0x00000002;
    internal const uint NIF_TIP = 0x00000004;

    /// <summary>提示文本由外壳在悬停时自动弹出（需配合 v4 通知）。</summary>
    internal const uint NIF_SHOWTIP = 0x00000080;

    /// <summary>v4 通知：回调携带事件类型与屏幕锚点，右键由 WM_CONTEXTMENU 处理。</summary>
    internal const uint NOTIFYICON_VERSION_4 = 4;

    // LoadImage 参数。
    internal const uint IMAGE_ICON = 1;
    internal const uint LR_LOADFROMFILE = 0x00000010;

    /// <summary>系统小图标尺寸，托盘图标使用该尺寸以匹配任务栏缩放。</summary>
    internal const int SM_CXSMICON = 49;

    /// <summary>系统默认应用图标（IDI_APPLICATION），图标文件缺失时使用。</summary>
    internal static readonly IntPtr IDI_APPLICATION = 32512;

    // 弹出菜单项属性。
    internal const uint MF_STRING = 0x00000000;
    internal const uint MF_SEPARATOR = 0x00000800;

    // TrackPopupMenuEx 选项：右键唤出、禁用通知、直接返回选中项 ID。
    internal const uint TPM_RIGHTBUTTON = 0x0002;
    internal const uint TPM_NONOTIFY = 0x0080;
    internal const uint TPM_RETURNCMD = 0x0100;

    /// <summary><c>WM_NULL</c>：空消息，关闭托盘菜单后投递以解除窗口前台状态（MSDN 推荐做法）。</summary>
    internal const uint WM_NULL = 0x0000;

    [LibraryImport("shell32.dll", EntryPoint = "Shell_NotifyIconW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool Shell_NotifyIcon(uint dwMessage, ref NOTIFYICONDATAW lpData);

    [LibraryImport("user32.dll", EntryPoint = "CreatePopupMenu")]
    internal static partial IntPtr CreatePopupMenu();

    [LibraryImport("user32.dll", EntryPoint = "AppendMenuW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool AppendMenu(IntPtr hMenu, uint uFlags, nuint uIDNewItem, string? lpNewItem);

    [LibraryImport("user32.dll", EntryPoint = "TrackPopupMenuEx")]
    internal static partial int TrackPopupMenuEx(IntPtr hMenu, uint fuFlags, int x, int y, IntPtr hwnd, IntPtr lptpm);

    [LibraryImport("user32.dll", EntryPoint = "DestroyMenu")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool DestroyMenu(IntPtr hMenu);

    [LibraryImport("user32.dll", EntryPoint = "SetForegroundWindow")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SetForegroundWindow(IntPtr hWnd);

    [LibraryImport("user32.dll", EntryPoint = "PostMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [LibraryImport("user32.dll", EntryPoint = "LoadImageW", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial IntPtr LoadImage(IntPtr hInst, string name, uint type, int cx, int cy, uint fuLoad);

    [LibraryImport("user32.dll", EntryPoint = "LoadIconW")]
    internal static partial IntPtr LoadIcon(IntPtr hInstance, IntPtr lpIconName);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool DestroyIcon(IntPtr hIcon);

    [LibraryImport("user32.dll")]
    internal static partial int GetSystemMetrics(int nIndex);

    /// <summary>注册系统广播消息（托盘图标用 <c>TaskbarCreated</c> 判断资源管理器重启）。</summary>
    [LibraryImport("user32.dll", EntryPoint = "RegisterWindowMessageW", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial uint RegisterWindowMessage(string lpString);
}

/// <summary>
/// NOTIFYICONDATAW（x64，976 字节）。字段顺序必须与 shellapi.h 一致，否则外壳读到错误偏移。
/// </summary>
[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal unsafe struct NOTIFYICONDATAW
{
    internal uint cbSize;
    internal IntPtr hWnd;
    internal uint uID;
    internal uint uFlags;
    internal uint uCallbackMessage;
    internal IntPtr hIcon;
    internal fixed char szTip[128];
    internal uint dwState;
    internal uint dwStateMask;
    internal fixed char szInfo[256];
    internal uint uVersion;
    internal fixed char szInfoTitle[64];
    internal uint dwInfoFlags;
    internal Guid guidItem;
    internal IntPtr hBalloonIcon;
}
