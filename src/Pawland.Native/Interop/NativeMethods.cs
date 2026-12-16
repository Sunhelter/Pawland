using System.Runtime.InteropServices;

namespace Pawland.Native.Interop;

/// <summary>
/// 托盘与菜单 Win32 声明
/// </summary>
internal static partial class NativeMethods
{
    // v4 通知把事件类型放在 lParam 低 16 位：NIN_SELECT 与 NIN_KEYSELECT 等价左键，右键统一走 WM_CONTEXTMENU。
    internal const uint NIN_SELECT = 0x0400;
    internal const uint NIN_KEYSELECT = 0x0401;
    internal const uint WM_CONTEXTMENU = 0x007B;

    // Shell_NotifyIcon 的 dwMessage。
    internal const uint NIM_ADD = 0x00000000;
    internal const uint NIM_MODIFY = 0x00000001;
    internal const uint NIM_DELETE = 0x00000002;
    internal const uint NIM_SETVERSION = 0x00000004;

    // NOTIFYICONDATA.uFlags 的成员有效位；NIF_SHOWTIP 让外壳在悬停时自动弹提示，须与 v4 通知配合。
    internal const uint NIF_MESSAGE = 0x00000001;
    internal const uint NIF_ICON = 0x00000002;
    internal const uint NIF_TIP = 0x00000004;
    internal const uint NIF_SHOWTIP = 0x00000080;

    internal const uint NOTIFYICON_VERSION_4 = 4;

    // LoadImage 参数；SM_CXSMICON 为托盘实际使用的图标尺寸，跟随任务栏缩放。
    internal const uint IMAGE_ICON = 1;
    internal const uint LR_LOADFROMFILE = 0x00000010;
    internal const int SM_CXSMICON = 49;

    // IDI_APPLICATION：图标文件缺失时使用的系统默认应用图标。
    internal static readonly IntPtr IDI_APPLICATION = 32512;

    // 弹出菜单项属性。
    internal const uint MF_STRING = 0x00000000;
    internal const uint MF_SEPARATOR = 0x00000800;

    // TrackPopupMenuEx 选项：右键唤出、禁用通知、直接返回选中项 ID。
    internal const uint TPM_RIGHTBUTTON = 0x0002;
    internal const uint TPM_NONOTIFY = 0x0080;
    internal const uint TPM_RETURNCMD = 0x0100;

    // WM_NULL：托盘菜单关闭后投递，解除窗口的前台锁定状态。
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

    [LibraryImport("user32.dll", EntryPoint = "RegisterWindowMessageW", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial uint RegisterWindowMessage(string lpString);
}

/// <summary>
/// 进程宿主与打包环境 Win32 声明
/// </summary>
internal static partial class HostingInterop
{
    internal const int ERROR_SUCCESS = 0;
    internal const int ERROR_INSUFFICIENT_BUFFER = 122;
    internal const int APPMODEL_ERROR_NO_PACKAGE = 15700;

    [LibraryImport("kernel32.dll")]
    internal static partial int GetCurrentPackageFullName(ref uint packageFullNameLength, IntPtr packageFullName);
}

/// <summary>
/// DPAPI 凭据加解密声明
/// </summary>
internal static partial class CryptoInterop
{
    // CRYPTPROTECT_UI_FORBIDDEN：禁止 DPAPI 弹出界面。后台线程没有消息循环，一旦触发提示框就会永久阻塞。
    internal const uint CRYPTPROTECT_UI_FORBIDDEN = 0x1;

    [LibraryImport("crypt32.dll", EntryPoint = "CryptProtectData", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool CryptProtectData(
        ref DATA_BLOB pDataIn,
        string? szDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        out DATA_BLOB pDataOut);

    [LibraryImport("crypt32.dll", EntryPoint = "CryptUnprotectData", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool CryptUnprotectData(
        ref DATA_BLOB pDataIn,
        IntPtr ppszDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        out DATA_BLOB pDataOut);

    // 既用于 crypt32 的输出缓冲区，也用于 LocalAlloc 系列内存；传入其他来源的指针属于未定义行为。
    [LibraryImport("kernel32.dll", EntryPoint = "LocalFree")]
    internal static partial IntPtr LocalFree(IntPtr hMem);
}

/// <summary>
/// 窗口与显示器 Win32 声明
/// </summary>
internal static unsafe partial class WindowingInterop
{
    // 样式索引：GWL_STYLE 用于识别常规最大化窗口，GWL_EXSTYLE 用于读写扩展样式。
    internal const int GWL_EXSTYLE = -0x14;
    internal const int GWL_STYLE = -0x10;

    // SetWindowPos 标志位；SWP_FRAMECHANGED 在改动样式后强制重算非客户区，否则新样式不立即生效。
    internal const uint SWP_NOSIZE = 0x0001;
    internal const uint SWP_NOMOVE = 0x0002;
    internal const uint SWP_NOZORDER = 0x0004;
    internal const uint SWP_NOACTIVATE = 0x0010;
    internal const uint SWP_FRAMECHANGED = 0x0020;

    // HWND_TOPMOST / HWND_NOTOPMOST 是 Z 序锚点的特殊句柄值，不是真实窗口。
    internal static readonly IntPtr HWND_TOPMOST = -1;
    internal static readonly IntPtr HWND_NOTOPMOST = -2;

    // 显示器查找：空句柄（仅命中有效显示器）、最近一台（跨屏空隙也不返回空句柄）或主显示器。
    internal const uint MONITOR_DEFAULTTONULL = 0;
    internal const uint MONITOR_DEFAULTTOPRIMARY = 1;
    internal const uint MONITOR_DEFAULTTONEAREST = 2;

    // MDT_EFFECTIVE_DPI：按当前实际生效的缩放比例取 DPI，不做虚拟化。
    internal const int MDT_EFFECTIVE_DPI = 0;

    // DWM 属性 ID（dwmapi.h）。
    internal const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    internal const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    internal const int DWMWA_SYSTEMBACKDROP_TYPE = 38;

    // DWMWA_EXTENDED_FRAME_BOUNDS：不含 DWM 不可见边框的可视范围，用于还原真实几何。
    internal const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;

    // EVENT_SYSTEM_FOREGROUND：前台窗口变化；EVENT_OBJECT_LOCATIONCHANGE：窗口位置或尺寸变化（含同窗口进出全屏）；
    // OUTOFCONTEXT 在安装线程回调而不注入目标进程，SKIPOWNPROCESS 跳过本进程事件。
    internal const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    internal const uint EVENT_OBJECT_LOCATIONCHANGE = 0x800B;
    internal const uint WINEVENT_OUTOFCONTEXT = 0x0000;
    internal const uint WINEVENT_SKIPOWNPROCESS = 0x0002;

    internal const int WM_SETTINGCHANGE = 0x001A;
    internal const int WM_WINDOWPOSCHANGED = 0x0047;
    internal const int WM_DISPLAYCHANGE = 0x007E;
    internal const int WM_NCHITTEST = 0x0084;
    internal const int WM_INPUT = 0x00FF;
    internal const int WM_WTSSESSION_CHANGE = 0x02B1;
    internal const int WM_DPICHANGED = 0x02E0;
    internal const int WM_HOTKEY = 0x0312;

    // SetLayeredWindowAttributes 使用整体透明度位。
    internal const uint LWA_ALPHA = 0x0000_0002;

    // 原始鼠标输入设备订阅参数：HID 通用桌面鼠标，后台接收且不拦截系统输入。
    internal const ushort HID_USAGE_PAGE_GENERIC = 0x0001;
    internal const ushort HID_USAGE_GENERIC_MOUSE = 0x0002;
    internal const uint RIDEV_REMOVE = 0x0000_0001;
    internal const uint RIDEV_INPUTSINK = 0x0000_0100;

    // SystemParametersInfo 动作码，用于识别 WM_SETTINGCHANGE 中的工作区变更。
    internal const int SPI_SETWORKAREA = 0x002F;

    // 会话恢复事件码，对应解锁与本地/远程桌面重连。
    internal const int WTS_CONSOLE_CONNECT = 0x1;
    internal const int WTS_REMOTE_CONNECT = 0x3;
    internal const int WTS_SESSION_UNLOCK = 0x8;
    internal const uint NOTIFY_FOR_THIS_SESSION = 0;

    // MOD_NOREPEAT：按住热键不重复投递 WM_HOTKEY；VK_ESCAPE 为取消拖拽的按键。
    internal const uint MOD_NOREPEAT = 0x4000;
    internal const uint VK_ESCAPE = 0x1B;

    // ShowWindow 还原最小化窗口命令。
    internal const int SW_RESTORE = 9;

    // 物理鼠标主键与修饰键状态查询（兼容左右键交换）。
    internal const int SM_SWAPBUTTON = 23;
    internal const int VK_LBUTTON = 0x01;
    internal const int VK_RBUTTON = 0x02;
    internal const int VK_MENU = 0x12;

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    internal static partial IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    internal static partial IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowPos", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool RegisterRawInputDevices(ref RAWINPUTDEVICE pRawInputDevices, uint uiNumDevices, uint cbSize);

    [LibraryImport("dwmapi.dll")]
    internal static partial int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, int* pvAttribute, int cbAttribute);

    [LibraryImport("dwmapi.dll")]
    internal static partial int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

    [LibraryImport("user32.dll", EntryPoint = "MonitorFromPoint")]
    internal static partial IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [LibraryImport("user32.dll", EntryPoint = "MonitorFromWindow")]
    internal static partial IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [LibraryImport("user32.dll", EntryPoint = "GetDpiForWindow")]
    internal static partial uint GetDpiForWindow(IntPtr hwnd);

    [LibraryImport("shcore.dll")]
    internal static partial int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [LibraryImport("user32.dll", EntryPoint = "GetForegroundWindow")]
    internal static partial IntPtr GetForegroundWindow();

    [LibraryImport("user32.dll", EntryPoint = "GetWindowRect")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [LibraryImport("user32.dll", EntryPoint = "GetClassNameW")]
    internal static partial int GetClassName(IntPtr hWnd, char* lpClassName, int nMaxCount);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowThreadProcessId")]
    internal static partial uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [LibraryImport("user32.dll", EntryPoint = "SetWinEventHook", SetLastError = true)]
    internal static partial IntPtr SetWinEventHook(
        uint eventMin,
        uint eventMax,
        IntPtr hmodWinEventProc,
        delegate* unmanaged<IntPtr, uint, IntPtr, int, int, uint, uint, void> pfnWinEventProc,
        uint idProcess,
        uint idThread,
        uint dwFlags);

    [LibraryImport("user32.dll", EntryPoint = "UnhookWinEvent", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool UnhookWinEvent(IntPtr hWinEventHook);

    [LibraryImport("user32.dll", EntryPoint = "GetCursorPos", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetCursorPos(out POINT lpPoint);

    [LibraryImport("user32.dll")]
    internal static partial short GetAsyncKeyState(int vKey);

    [LibraryImport("user32.dll", EntryPoint = "RegisterHotKey", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [LibraryImport("user32.dll", EntryPoint = "UnregisterHotKey", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool UnregisterHotKey(IntPtr hWnd, int id);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool IsIconic(IntPtr hWnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SetForegroundWindow(IntPtr hWnd);

    [LibraryImport("wtsapi32.dll", EntryPoint = "WTSRegisterSessionNotification", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool WTSRegisterSessionNotification(IntPtr hWnd, uint dwFlags);

    [LibraryImport("wtsapi32.dll", EntryPoint = "WTSUnRegisterSessionNotification", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool WTSUnRegisterSessionNotification(IntPtr hWnd);
}

/// <summary>
/// 托盘图标通知结构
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

/// <summary>
/// DPAPI 数据缓冲区结构
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct DATA_BLOB
{
    internal uint cbData;
    internal IntPtr pbData;
}

/// <summary>
/// Win32 矩形结构
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct RECT
{
    internal int Left;
    internal int Top;
    internal int Right;
    internal int Bottom;
}

/// <summary>
/// Win32 坐标点结构
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct POINT
{
    internal int X;
    internal int Y;

    internal POINT(int x, int y)
    {
        X = x;
        Y = y;
    }
}

/// <summary>
/// Win32 显示器信息结构
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct MONITORINFO
{
    internal int cbSize;
    internal RECT rcMonitor;
    internal RECT rcWork;
    internal uint dwFlags;
}

/// <summary>
/// 原始输入设备登记结构
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct RAWINPUTDEVICE
{
    internal ushort usUsagePage;
    internal ushort usUsage;
    internal uint dwFlags;
    internal IntPtr hwndTarget;
}
