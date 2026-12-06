using System.Runtime.InteropServices;
using Pawland.Core.Forms;
using Pawland.Native.Interop;

namespace Pawland.Native.Windowing;

/// <summary>
/// 单个显示器的几何与缩放信息。
/// <see cref="Monitor"/> 是物理范围 <c>rcMonitor</c>（含任务栏），
/// <see cref="WorkArea"/> 是可用工作区 <c>rcWork</c>（不含任务栏），吸附与钳制只用后者（ADR-0002）。
/// </summary>
/// <param name="Monitor">显示器范围 <c>rcMonitor</c>，物理像素。</param>
/// <param name="WorkArea">工作区 <c>rcWork</c>，物理像素。</param>
/// <param name="Dpi">该显示器的有效 DPI，取不到时为 96。</param>
public readonly record struct MonitorInfo(PixelRect Monitor, PixelRect WorkArea, uint Dpi)
{
    /// <summary>缩放比例，1.0 表示 100%。</summary>
    public double Scale => DpiConversion.Scale(Dpi);
}

/// <summary>
/// 显示器查询：按屏幕点或窗口句柄取所在显示器的工作区、显示器范围与 DPI。
/// 所有结果都以物理像素映射为 <see cref="PixelRect"/> / <see cref="PixelPoint"/>（ADR-0002）。
/// </summary>
public static class MonitorQuery
{
    /// <summary>主显示器信息。</summary>
    public static MonitorInfo Primary
        => Describe(WindowingInterop.MonitorFromWindow(IntPtr.Zero, WindowingInterop.MONITOR_DEFAULTTOPRIMARY), dpi: 0);

    /// <summary>主显示器工作区 <c>rcWork</c>，小猫首次出现与显示器变化时的回退落点。</summary>
    public static PixelRect PrimaryWorkArea => Primary.WorkArea;

    /// <summary>主显示器物理范围 <c>rcMonitor</c>。</summary>
    public static PixelRect PrimaryMonitorArea => Primary.Monitor;

    /// <summary>取屏幕点所在显示器（点落在显示器之间的空隙时取最近的一台）。</summary>
    /// <param name="point">屏幕物理像素坐标。</param>
    /// <returns>该显示器的几何与 DPI；查询失败时为空矩形 + 96 DPI。</returns>
    public static MonitorInfo FromPoint(PixelPoint point)
    {
        IntPtr monitor = WindowingInterop.MonitorFromPoint(
            // 用 Floor 而不是直接截断：(int)-0.4 会变成 0，把副屏左侧的负坐标错算到主屏上。
            new POINT((int)Math.Floor(point.X), (int)Math.Floor(point.Y)),
            WindowingInterop.MONITOR_DEFAULTTONEAREST);

        return Describe(monitor, dpi: 0);
    }

    /// <summary>取窗口所在显示器。</summary>
    /// <param name="handle">窗口句柄，传零表示主显示器。</param>
    /// <returns>该显示器的几何与 DPI；查询失败时为空矩形 + 96 DPI。</returns>
    public static MonitorInfo FromHandle(IntPtr handle)
    {
        IntPtr monitor = handle == IntPtr.Zero
            ? WindowingInterop.MonitorFromWindow(IntPtr.Zero, WindowingInterop.MONITOR_DEFAULTTOPRIMARY)
            : WindowingInterop.MonitorFromWindow(handle, WindowingInterop.MONITOR_DEFAULTTONEAREST);

        return Describe(monitor, handle == IntPtr.Zero ? 0u : WindowingInterop.GetDpiForWindow(handle));
    }

    /// <summary>
    /// 取窗口所在显示器的 DPI。优先 <c>GetDpiForWindow</c>，失败时按显示器取，
    /// 仍然失败则回落到 96（100% 缩放）。
    /// </summary>
    /// <param name="handle">窗口句柄，传入零表示查询主显示器。</param>
    /// <returns>有效 DPI。</returns>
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

    /// <summary>
    /// 取显示器 DPI。<c>GetDpiForMonitor</c> 返回失败 <c>HRESULT</c> 或 0 时回落到 96；
    /// 句柄无效时直接返回 96（100% 缩放）。
    /// </summary>
    /// <param name="monitor">显示器句柄 <c>HMONITOR</c>。</param>
    /// <returns>有效 DPI。</returns>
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

    /// <summary>把 <c>HMONITOR</c> 读成 <see cref="MonitorInfo"/>。</summary>
    /// <param name="monitor">显示器句柄。</param>
    /// <param name="dpi">已知 DPI，传 0 表示由本方法自行查询。</param>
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
