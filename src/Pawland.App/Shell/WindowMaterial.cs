using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;
using Pawland.Native.Windowing;

namespace Pawland.App.Shell;

/// <summary>
/// 窗口材质与外观：把 ADR-0006 的约定落到具体窗口上——标准窗口用 Mica，
/// 灵动岛与展开卡片用 Acrylic，两者都跟随系统深浅色模式。
/// </summary>
/// <remarks>
/// 系统不支持对应材质时（Windows 10 等旧系统）<see cref="DwmWindow"/> 只返回 <see langword="false"/>，
/// 这里不额外写兼容层：窗口背景保持透明或实色，由系统自行回退。
/// </remarks>
internal static class WindowMaterial
{
    private const string PersonalizeKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string AppsUseLightThemeValue = "AppsUseLightTheme";

    /// <summary>系统广播 <c>WM_SETTINGCHANGE</c> 里表示深浅色/主题色变化的分区名。</summary>
    private const string ImmersiveColorSet = "ImmersiveColorSet";

    /// <summary>
    /// 把窗口设置为不抢焦点的工具窗：<c>WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW</c> 并且置顶。
    /// </summary>
    /// <param name="window">已创建原生句柄的窗口，应在 <c>SourceInitialized</c> 中调用。</param>
    internal static void MakeNonActivatingToolWindow(Window window)
    {
        IntPtr handle = new WindowInteropHelper(window).Handle;

        WindowHost.TryApplyNonActivatingToolWindow(handle);
        WindowHost.TrySetTopMost(handle, topMost: true);
    }

    /// <summary>应用沉浸式深色模式与原生圆角，并订阅系统设置变化保持同步。</summary>
    /// <param name="window">已创建原生句柄的窗口。</param>
    /// <param name="backdrop">背景材质：设置窗口用 Mica，灵动岛用 Acrylic。</param>
    internal static void ApplyBackdrop(Window window, SystemBackdropType backdrop)
    {
        IntPtr handle = new WindowInteropHelper(window).Handle;

        DwmWindow.TrySetBackdrop(handle, backdrop);
        DwmWindow.TrySetCornerPreference(handle, WindowCornerPreference.Round);
        DwmWindow.TrySetImmersiveDarkMode(handle, IsDarkMode());

        // 深浅色切换是全局设置变化，窗口只要还活着就应该跟着变。
        if (PresentationSource.FromVisual(window) is HwndSource source)
        {
            source.AddHook(WndProc);
        }
    }

    /// <summary>系统当前是否使用深色模式；无法读取设置时按浅色处理。</summary>
    /// <returns>深色模式返回 <see langword="true"/>。</returns>
    internal static bool IsDarkMode()
    {
        try
        {
            object? value = Registry.GetValue(
                $@"HKEY_CURRENT_USER\{PersonalizeKeyPath}",
                AppsUseLightThemeValue,
                defaultValue: 1);

            return value is int light && light == 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // 注册表被策略锁定等异常不影响窗口显示，按浅色模式继续。
            return false;
        }
    }

    /// <summary>
    /// 监听 <c>WM_SETTINGCHANGE</c>，把 DWM 的深色模式开关同步到当前系统设置。
    /// 只在 <c>lParam</c> 指向 <c>ImmersiveColorSet</c>（深浅色/主题色变化）时刷新：
    /// 环境变量、区域设置等无关广播同样会进入这条消息，没必要每次都查注册表并调 DWM。
    /// </summary>
    private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WindowMessage.SettingChange && IsColorThemeChange(lParam))
        {
            DwmWindow.TrySetImmersiveDarkMode(hwnd, IsDarkMode());

            // 额度的三档语义色是自备的深浅色色值，不跟系统主题字典，需要同步换一份。
            QuotaTonePalette.SyncWithSystem();
        }

        return IntPtr.Zero;
    }

    /// <summary>判断 <c>WM_SETTINGCHANGE</c> 的 <paramref name="lParam"/> 是否指向颜色主题相关的变化。</summary>
    /// <param name="lParam">消息的 <c>lParam</c>，可能为 0 或指向以 <c>\0</c> 结尾的 UTF-16 字符串。</param>
    private static bool IsColorThemeChange(IntPtr lParam)
        => lParam != IntPtr.Zero && Marshal.PtrToStringUni(lParam) == ImmersiveColorSet;
}
