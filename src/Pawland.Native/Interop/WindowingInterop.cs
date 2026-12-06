using System.Runtime.InteropServices;

namespace Pawland.Native.Interop;

/// <summary>
/// 窗口宿主所需的 Win32 / DWM / 外壳声明。托盘图标相关的声明见 <see cref="NativeMethods"/>，
/// 这里只保留窗口样式、DWM 材质、显示器查询、全屏探测与前景窗口钩子用到的成员。
/// 全部使用 <c>LibraryImport</c> 源生成，不引入 <c>DllImport</c>。
/// </summary>
internal static unsafe partial class WindowingInterop
{
    /// <summary>索引扩展样式 <c>GWL_EXSTYLE</c>。</summary>
    internal const int GWL_EXSTYLE = -0x14;

    /// <summary>索引基本样式 <c>GWL_STYLE</c>，用于识别带标题栏与可调边框的最大化窗口。</summary>
    internal const int GWL_STYLE = -0x10;

    // SetWindowPos 标志位。
    internal const uint SWP_NOSIZE = 0x0001;
    internal const uint SWP_NOMOVE = 0x0002;
    internal const uint SWP_NOZORDER = 0x0004;
    internal const uint SWP_NOACTIVATE = 0x0010;

    /// <summary>应用新的窗口样式后强制重算非客户区，样式才会立即生效。</summary>
    internal const uint SWP_FRAMECHANGED = 0x0020;

    /// <summary><c>HWND_TOPMOST</c>：置顶窗口的 Z 序锚点，为特殊句柄值而非真实窗口。</summary>
    internal static readonly IntPtr HWND_TOPMOST = -1;

    /// <summary><c>HWND_NOTOPMOST</c>：取消置顶的 Z 序锚点。</summary>
    internal static readonly IntPtr HWND_NOTOPMOST = -2;

    /// <summary>取离指定屏幕点最近的显示器（跨屏空隙也不返回空句柄）。</summary>
    internal const uint MONITOR_DEFAULTTONEAREST = 2;

    /// <summary>取主显示器，用于句柄为空时。</summary>
    internal const uint MONITOR_DEFAULTTOPRIMARY = 1;

    /// <summary>按当前实际生效的缩放比例取 DPI，不做虚拟化。</summary>
    internal const int MDT_EFFECTIVE_DPI = 0;

    /// <summary>请求 DWM 按深浅色模式绘制窗口边框（<c>dwmapi.h</c>）。</summary>
    internal const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

    /// <summary>设置窗口圆角偏好（<c>dwmapi.h</c>）。</summary>
    internal const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;

    /// <summary>设置窗口系统背景材质类型（<c>dwmapi.h</c>）。</summary>
    internal const int DWMWA_SYSTEMBACKDROP_TYPE = 38;

    /// <summary>
    /// <c>DWMWA_EXTENDED_FRAME_BOUNDS</c>：不含 DWM 不可见边框的窗口可视范围，用于还原真实几何。
    /// </summary>
    internal const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;

    /// <summary><c>EVENT_SYSTEM_FOREGROUND</c>：前台窗口发生变化。</summary>
    internal const uint EVENT_SYSTEM_FOREGROUND = 0x0003;

    /// <summary>在安装钩子的线程上回调，不注入目标进程。</summary>
    internal const uint WINEVENT_OUTOFCONTEXT = 0x0000;

    /// <summary>跳过本进程产生的事件，避免自绘窗口切换时自我触发。</summary>
    internal const uint WINEVENT_SKIPOWNPROCESS = 0x0002;

    /// <summary><c>WM_NCHITTEST</c>：命中测试，<c>lParam</c> 为屏幕坐标。</summary>
    internal const int WM_NCHITTEST = 0x0084;

    /// <summary><c>WM_HOTKEY</c>：<c>RegisterHotKey</c> 注册的热键被按下。</summary>
    internal const int WM_HOTKEY = 0x0312;

    /// <summary><c>WM_SETTINGCHANGE</c>：系统设置变化（深浅色模式、主题色等），用于同步 DWM 材质。</summary>
    internal const int WM_SETTINGCHANGE = 0x001A;

    /// <summary><c>MOD_NOREPEAT</c>：按住热键不重复投递 <c>WM_HOTKEY</c>。</summary>
    internal const uint MOD_NOREPEAT = 0x4000;

    /// <summary><c>VK_ESCAPE</c>：取消拖拽用的按键。</summary>
    internal const uint VK_ESCAPE = 0x1B;

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    internal static partial IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    internal static partial IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowPos", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    /// <summary>设置 DWM 窗口属性。<paramref name="pvAttribute"/> 指向属性值，长度由 <paramref name="cbAttribute"/> 指定。</summary>
    /// <returns>标准 <c>HRESULT</c>，<c>S_OK</c> 为 0；旧版系统对未知属性返回失败码。</returns>
    [LibraryImport("dwmapi.dll")]
    internal static partial int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, int* pvAttribute, int cbAttribute);

    /// <summary>读取 DWM 窗口属性，<paramref name="pvAttribute"/> 由运行库按结构体封送。</summary>
    /// <returns>标准 <c>HRESULT</c>；旧版系统对未知属性返回失败码。</returns>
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

    /// <summary>按显示器获取 DPI。返回 <c>HRESULT</c>，调用失败时不得使用输出值。</summary>
    [LibraryImport("shcore.dll")]
    internal static partial int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [LibraryImport("user32.dll", EntryPoint = "GetForegroundWindow")]
    internal static partial IntPtr GetForegroundWindow();

    [LibraryImport("user32.dll", EntryPoint = "GetWindowRect")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    /// <summary>读取窗口类名；缓冲区不足时截断并保证以空字符结尾，返回写入的字符数（不含结尾空字符），失败时返回 0。</summary>
    [LibraryImport("user32.dll", EntryPoint = "GetClassNameW")]
    internal static partial int GetClassName(IntPtr hWnd, char* lpClassName, int nMaxCount);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowThreadProcessId")]
    internal static partial uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    /// <summary>注册全系统范围事件钩子，<paramref name="pfnWinEventProc"/> 为回调函数指针。</summary>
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

    /// <summary>取指针当前位置（屏幕物理像素）。窗口未被激活时同样可用，供自绘拖拽使用。</summary>
    [LibraryImport("user32.dll", EntryPoint = "GetCursorPos", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetCursorPos(out POINT lpPoint);

    /// <summary>
    /// 注册系统级热键：按下时向 <paramref name="hWnd"/> 投递 <c>WM_HOTKEY</c>，不要求窗口在前台或获得焦点。
    /// </summary>
    [LibraryImport("user32.dll", EntryPoint = "RegisterHotKey", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [LibraryImport("user32.dll", EntryPoint = "UnregisterHotKey", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool UnregisterHotKey(IntPtr hWnd, int id);
}

/// <summary>Win32 <c>RECT</c>：左闭右开，右下边界为不含。</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct RECT
{
    internal int Left;
    internal int Top;
    internal int Right;
    internal int Bottom;
}

/// <summary>Win32 <c>POINT</c>，屏幕坐标可为负（多屏左侧或上方显示器）。</summary>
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

/// <summary>Win32 <c>MONITORINFO</c>：显示器范围 <c>rcMonitor</c> 与工作区 <c>rcWork</c>。</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct MONITORINFO
{
    internal int cbSize;
    internal RECT rcMonitor;
    internal RECT rcWork;
    internal uint dwFlags;
}
