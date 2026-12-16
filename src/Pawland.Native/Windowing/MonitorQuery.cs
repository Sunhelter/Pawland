using System.Runtime.InteropServices;
using Pawland.Core.Forms;
using Pawland.Native.Interop;

namespace Pawland.Native.Windowing;

/// <summary>
/// Win32 矩形转换工具
/// </summary>
internal static class RectAdapter
{
    internal static PixelRect ToPixelRect(RECT rect)
        => new(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
}

/// <summary>
/// DIP 与物理像素换算
/// </summary>
public static class DpiConversion
{
    // 只适用于尺寸与同一 DPI 下的局部坐标：跨屏全局坐标须先减去所在显示器原点再换算，否则混合 DPI 会整体错位。
    public const uint DefaultDpi = 96;

    public static uint Normalize(uint dpi) => dpi == 0 ? DefaultDpi : dpi;

    public static double Scale(uint dpi) => (double)Normalize(dpi) / DefaultDpi;

    // 四舍五入至最近整数，避免窗口落在半像素上。
    public static double ToPixels(double dips, uint dpi)
        => Math.Round(dips * Scale(dpi), MidpointRounding.AwayFromZero);

    public static double ToDips(double pixels, uint dpi) => pixels / Scale(dpi);

    public static PixelRect ToPixels(PixelRect rect, uint dpi)
        => new(ToPixels(rect.Left, dpi), ToPixels(rect.Top, dpi), ToPixels(rect.Width, dpi), ToPixels(rect.Height, dpi));

    public static PixelRect ToDips(PixelRect rect, uint dpi)
        => new(ToDips(rect.Left, dpi), ToDips(rect.Top, dpi), ToDips(rect.Width, dpi), ToDips(rect.Height, dpi));

    public static PixelPoint ToPixels(PixelPoint point, uint dpi)
        => new(ToPixels(point.X, dpi), ToPixels(point.Y, dpi));

    public static PixelPoint ToDips(PixelPoint point, uint dpi)
        => new(ToDips(point.X, dpi), ToDips(point.Y, dpi));
}

/// <summary>
/// 系统指针位置查询
/// </summary>
public static class CursorQuery
{
    public static PixelPoint? TryGetPosition()
    {
        if (!WindowingInterop.GetCursorPos(out POINT point))
        {
            return null;
        }

        return new PixelPoint(point.X, point.Y);
    }

    /// <summary>
    /// 检查物理鼠标主键是否仍处于按下状态
    /// </summary>
    public static bool IsPrimaryButtonDown()
    {
        int button = NativeMethods.GetSystemMetrics(WindowingInterop.SM_SWAPBUTTON) != 0
            ? WindowingInterop.VK_RBUTTON
            : WindowingInterop.VK_LBUTTON;

        return (WindowingInterop.GetAsyncKeyState(button) & 0x8000) != 0;
    }

    /// <summary>
    /// 检查 Alt 修饰键是否处于按下状态
    /// </summary>
    public static bool IsAltDown()
        => (WindowingInterop.GetAsyncKeyState(WindowingInterop.VK_MENU) & 0x8000) != 0;
}

/// <summary>
/// 显示器几何与缩放信息
/// </summary>
public readonly record struct MonitorInfo(PixelRect Monitor, PixelRect WorkArea, uint Dpi)
{
    public double Scale => DpiConversion.Scale(Dpi);
}

/// <summary>
/// 显示器工作区与 DPI 查询
/// </summary>
public static class MonitorQuery
{
    public static MonitorInfo Primary
        => Describe(WindowingInterop.MonitorFromWindow(IntPtr.Zero, WindowingInterop.MONITOR_DEFAULTTOPRIMARY), dpi: 0);

    // 首次出现与显示器变化时的回退工作区。
    public static PixelRect PrimaryWorkArea => Primary.WorkArea;

    public static PixelRect PrimaryMonitorArea => Primary.Monitor;

    /// <summary>
    /// 精确查询坐标所在显示器，未命中时返回 false
    /// </summary>
    public static bool TryFromPoint(PixelPoint point, out MonitorInfo monitor)
    {
        if (!double.IsFinite(point.X) || !double.IsFinite(point.Y))
        {
            monitor = default;
            return false;
        }

        double floorX = Math.Floor(point.X);
        double floorY = Math.Floor(point.Y);
        if (floorX < int.MinValue || floorX > int.MaxValue || floorY < int.MinValue || floorY > int.MaxValue)
        {
            monitor = default;
            return false;
        }

        // 用 Floor 而不是直接截断：(int)-0.4 会变成 0，把副屏左侧的负坐标错算到主屏上。
        IntPtr handle = WindowingInterop.MonitorFromPoint(
            new POINT((int)floorX, (int)floorY),
            WindowingInterop.MONITOR_DEFAULTTONULL);

        if (handle == IntPtr.Zero)
        {
            monitor = default;
            return false;
        }

        monitor = Describe(handle, dpi: 0);
        if (monitor.WorkArea.IsEmpty)
        {
            monitor = default;
            return false;
        }

        return true;
    }

    public static MonitorInfo FromPoint(PixelPoint point)
    {
        if (!double.IsFinite(point.X) || !double.IsFinite(point.Y))
        {
            return Primary;
        }

        double floorX = Math.Clamp(Math.Floor(point.X), int.MinValue, int.MaxValue);
        double floorY = Math.Clamp(Math.Floor(point.Y), int.MinValue, int.MaxValue);

        IntPtr monitor = WindowingInterop.MonitorFromPoint(
            // 用 Floor 而不是直接截断：(int)-0.4 会变成 0，把副屏左侧的负坐标错算到主屏上。
            new POINT((int)floorX, (int)floorY),
            WindowingInterop.MONITOR_DEFAULTTONEAREST);

        return Describe(monitor, dpi: 0);
    }

    public static MonitorInfo FromHandle(IntPtr handle)
    {
        IntPtr monitor = handle == IntPtr.Zero
            ? WindowingInterop.MonitorFromWindow(IntPtr.Zero, WindowingInterop.MONITOR_DEFAULTTOPRIMARY)
            : WindowingInterop.MonitorFromWindow(handle, WindowingInterop.MONITOR_DEFAULTTONEAREST);

        return Describe(monitor, handle == IntPtr.Zero ? 0u : WindowingInterop.GetDpiForWindow(handle));
    }

    public static uint DpiForWindow(IntPtr handle)
    {
        if (handle == IntPtr.Zero)
        {
            return DpiForMonitor(WindowingInterop.MonitorFromWindow(
                IntPtr.Zero,
                WindowingInterop.MONITOR_DEFAULTTOPRIMARY));
        }

        uint dpi = WindowingInterop.GetDpiForWindow(handle);
        if (dpi != 0)
        {
            return dpi;
        }

        return DpiForMonitor(WindowingInterop.MonitorFromWindow(
            handle,
            WindowingInterop.MONITOR_DEFAULTTONEAREST));
    }

    public static uint DpiForMonitor(IntPtr monitor)
    {
        if (monitor == IntPtr.Zero)
        {
            return DpiConversion.DefaultDpi;
        }

        if (WindowingInterop.GetDpiForMonitor(monitor, WindowingInterop.MDT_EFFECTIVE_DPI, out uint dpiX, out _) == 0
            && dpiX != 0)
        {
            return dpiX;
        }

        return DpiConversion.DefaultDpi;
    }

    private static MonitorInfo Describe(IntPtr monitor, uint dpi)
    {
        // cbSize 必须等于结构体实际字节数，否则 GetMonitorInfoW 直接返回失败。
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };

        if (monitor == IntPtr.Zero || !WindowingInterop.GetMonitorInfo(monitor, ref info))
        {
            return new MonitorInfo(PixelRect.Empty, PixelRect.Empty, DpiConversion.Normalize(dpi));
        }

        uint effectiveDpi = DpiConversion.Normalize(dpi == 0 ? DpiForMonitor(monitor) : dpi);

        return new MonitorInfo(RectAdapter.ToPixelRect(info.rcMonitor), RectAdapter.ToPixelRect(info.rcWork), effectiveDpi);
    }
}
