using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;
using Pawland.Native.Windowing;

namespace Pawland.App.Shell;

/// <summary>
/// 窗口材质与外观
/// </summary>
internal static class WindowMaterial
{
    private const string PersonalizeKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string AppsUseLightThemeValue = "AppsUseLightTheme";

    // WM_SETTINGCHANGE 中表示主题变化的分区名。
    private const string ImmersiveColorSet = "ImmersiveColorSet";

    internal static void MakeNonActivatingToolWindow(Window window)
    {
        IntPtr handle = new WindowInteropHelper(window).Handle;

        WindowHost.TryApplyNonActivatingToolWindow(handle);
        WindowHost.TrySetTopMost(handle, topMost: true);
    }

    internal static void ApplyBackdrop(Window window, SystemBackdropType backdrop)
    {
        IntPtr handle = new WindowInteropHelper(window).Handle;

        DwmWindow.TrySetBackdrop(handle, backdrop);
        DwmWindow.TrySetCornerPreference(handle, WindowCornerPreference.Round);
        DwmWindow.TrySetImmersiveDarkMode(handle, IsDarkMode());

        // 深浅色是全局设置，窗口存活期间跟着变。
        if (PresentationSource.FromVisual(window) is HwndSource source)
        {
            source.AddHook(WndProc);
        }
    }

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
            // 读取失败按浅色处理。
            return false;
        }
    }

    // 只在 lParam 指向颜色主题变化时刷新。
    private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WindowMessage.SettingChange && IsColorThemeChange(lParam))
        {
            DwmWindow.TrySetImmersiveDarkMode(hwnd, IsDarkMode());

            // 语义色自备深浅两份，需要同步替换。
            QuotaTonePalette.SyncWithSystem();
        }

        return IntPtr.Zero;
    }

    private static bool IsColorThemeChange(IntPtr lParam)
        => lParam != IntPtr.Zero && Marshal.PtrToStringUni(lParam) == ImmersiveColorSet;
}
