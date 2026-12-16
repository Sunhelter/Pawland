using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;
using Pawland.Core.Forms;
using Pawland.Core.Settings;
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

    private static AppThemeMode _themeMode = AppThemeMode.System;

    internal static void MakeNonActivatingToolWindow(Window window)
    {
        IntPtr handle = new WindowInteropHelper(window).Handle;

        WindowHost.TryApplyNonActivatingToolWindow(handle);
        WindowHost.TrySetTopMost(handle, topMost: true);
    }

    internal static void ObserveTopMostLoss(Window window, Action onTopMostLost)
    {
        if (PresentationSource.FromVisual(window) is not HwndSource source)
        {
            return;
        }

        HwndSourceHook hook = (IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
        {
            if (msg == WindowMessage.WindowPosChanged
                && window.IsVisible
                && WindowHost.TryGetExtendedStyle(hwnd, out int exStyle)
                && !ExtendedWindowStyle.HasTopMost(exStyle))
            {
                onTopMostLost();
            }

            return IntPtr.Zero;
        };

        source.AddHook(hook);
        window.Closed += (_, _) =>
        {
            if (!source.IsDisposed)
            {
                source.RemoveHook(hook);
            }
        };
    }

    internal static void ApplyBackdrop(Window window, SystemBackdropType backdrop)
    {
        IntPtr handle = new WindowInteropHelper(window).Handle;

        DwmWindow.TrySetBackdrop(handle, backdrop);
        DwmWindow.TrySetCornerPreference(handle, WindowCornerPreference.Round);
        DwmWindow.TrySetImmersiveDarkMode(handle, IsDarkMode());

        // 仅在跟随系统模式下响应系统颜色切换，关闭窗口时及时摘除钩子。
        if (PresentationSource.FromVisual(window) is HwndSource source)
        {
            source.AddHook(WndProc);
            window.Closed += (_, _) =>
            {
                if (!source.IsDisposed)
                {
                    source.RemoveHook(WndProc);
                }
            };
        }
    }

    /// <summary>
    /// 统一应用外观主题模式并同步全部窗口与调色板
    /// </summary>
    internal static void ApplyTheme(AppThemeMode mode)
    {
        AppThemeMode normalized = Enum.IsDefined(mode) ? mode : AppThemeMode.System;
        _themeMode = normalized;

        if (Application.Current is { } app)
        {
            ThemeMode target = ToWpfThemeMode(normalized);
            if (app.ThemeMode != target)
            {
                app.ThemeMode = target;
            }
        }

        SyncThemeVisuals();
    }

    internal static bool IsDarkMode() => _themeMode switch
    {
        AppThemeMode.Light => false,
        AppThemeMode.Dark => true,
        _ => IsSystemDarkMode(),
    };

    internal static PixelRect BuildPhysicalBounds(PixelPoint position, double widthDip, double heightDip, uint dpi)
    {
        double scale = DpiConversion.Scale(DpiConversion.Normalize(dpi));
        return new PixelRect(position.X, position.Y, widthDip * scale, heightDip * scale);
    }

    internal static bool MatchesPhysicalBounds(IntPtr handle, PixelRect expected)
    {
        if (!WindowHost.TryGetWindowRect(handle, out PixelRect actual))
        {
            return false;
        }

        double expectedLeft = Math.Round(expected.Left, MidpointRounding.AwayFromZero);
        double expectedTop = Math.Round(expected.Top, MidpointRounding.AwayFromZero);
        double expectedWidth = Math.Round(expected.Width, MidpointRounding.AwayFromZero);
        double expectedHeight = Math.Round(expected.Height, MidpointRounding.AwayFromZero);

        return Math.Abs(actual.Left - expectedLeft) <= 1.0
            && Math.Abs(actual.Top - expectedTop) <= 1.0
            && Math.Abs(actual.Width - expectedWidth) <= 1.0
            && Math.Abs(actual.Height - expectedHeight) <= 1.0;
    }

    private static void SyncThemeVisuals()
    {
        bool dark = IsDarkMode();
        RefreshAllWindowsDwmDarkMode(dark);
        QuotaTonePalette.Apply(dark);
    }

    private static void RefreshAllWindowsDwmDarkMode(bool dark)
    {
        if (Application.Current is not { } app)
        {
            return;
        }

        foreach (Window window in app.Windows)
        {
            IntPtr handle = new WindowInteropHelper(window).Handle;
            if (handle != IntPtr.Zero)
            {
                DwmWindow.TrySetImmersiveDarkMode(handle, dark);
            }
        }
    }

    private static ThemeMode ToWpfThemeMode(AppThemeMode mode) => mode switch
    {
        AppThemeMode.Light => ThemeMode.Light,
        AppThemeMode.Dark => ThemeMode.Dark,
        _ => ThemeMode.System,
    };

    private static bool IsSystemDarkMode()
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
            if (_themeMode == AppThemeMode.System)
            {
                SyncThemeVisuals();
            }
            else
            {
                // 固定浅色或深色时保持当前窗口的 DWM 明暗属性，不被系统主题反向覆盖。
                DwmWindow.TrySetImmersiveDarkMode(hwnd, IsDarkMode());
            }
        }

        return IntPtr.Zero;
    }

    private static bool IsColorThemeChange(IntPtr lParam)
        => lParam != IntPtr.Zero && Marshal.PtrToStringUni(lParam) == ImmersiveColorSet;
}
