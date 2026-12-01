using Pawland.Core.Forms;

namespace Pawland.Native.Windowing;

/// <summary>
/// DIP ↔ 物理像素换算（ADR-0002：坐标一律用物理像素，换算集中在 <c>Pawland.Native</c>）。
/// 纯函数，不查询系统，DPI 由调用方从 <see cref="MonitorQuery"/> 取得后传入。
/// </summary>
/// <remarks>
/// 只适用于尺寸（宽、高）与<b>同一 DPI</b> 下的局部坐标。多屏混合 DPI 时，虚拟桌面全局坐标的零点
/// 不能直接乘除缩放比：跨屏坐标要先减去所在显示器的 <see cref="MonitorInfo.WorkArea"/> 原点换成局部值，
/// 换算后再加回去，否则主屏 100% + 副屏 150% 的组合会整体错位。
/// </remarks>
public static class DpiConversion
{
    /// <summary>系统默认 DPI，对应 100% 缩放。</summary>
    public const uint DefaultDpi = 96;

    /// <summary>取有效 DPI：传入 0（系统查询失败的常见返回值）时回落到 <see cref="DefaultDpi"/>。</summary>
    /// <param name="dpi">显示器或窗口的 DPI。</param>
    /// <returns>可直接参与换算的 DPI。</returns>
    public static uint Normalize(uint dpi) => dpi == 0 ? DefaultDpi : dpi;

    /// <summary>缩放比例，1.0 表示 100%。</summary>
    /// <param name="dpi">显示器或窗口的 DPI。</param>
    /// <returns>缩放比例。</returns>
    public static double Scale(uint dpi) => (double)Normalize(dpi) / DefaultDpi;

    /// <summary>把 DIP 换算为物理像素，四舍五入到最近整数，避免窗口落在半像素上。</summary>
    /// <param name="dips">DIP 值。</param>
    /// <param name="dpi">目标显示器的 DPI。</param>
    /// <returns>物理像素值。</returns>
    public static double ToPixels(double dips, uint dpi)
        => Math.Round(dips * Scale(dpi), MidpointRounding.AwayFromZero);

    /// <summary>把物理像素换算为 DIP。</summary>
    /// <param name="pixels">物理像素值。</param>
    /// <param name="dpi">来源显示器的 DPI。</param>
    /// <returns>DIP 值。</returns>
    public static double ToDips(double pixels, uint dpi) => pixels / Scale(dpi);

    /// <summary>把 DIP 矩形换算为物理像素矩形。</summary>
    /// <param name="rect">DIP 矩形。</param>
    /// <param name="dpi">目标显示器的 DPI。</param>
    /// <returns>物理像素矩形。</returns>
    public static PixelRect ToPixels(PixelRect rect, uint dpi)
        => new(ToPixels(rect.Left, dpi), ToPixels(rect.Top, dpi), ToPixels(rect.Width, dpi), ToPixels(rect.Height, dpi));

    /// <summary>把物理像素矩形换算为 DIP 矩形。</summary>
    /// <param name="rect">物理像素矩形。</param>
    /// <param name="dpi">来源显示器的 DPI。</param>
    /// <returns>DIP 矩形。</returns>
    public static PixelRect ToDips(PixelRect rect, uint dpi)
        => new(ToDips(rect.Left, dpi), ToDips(rect.Top, dpi), ToDips(rect.Width, dpi), ToDips(rect.Height, dpi));

    /// <summary>把 DIP 点换算为物理像素点。</summary>
    /// <param name="point">DIP 坐标。</param>
    /// <param name="dpi">目标显示器的 DPI。</param>
    /// <returns>物理像素坐标。</returns>
    public static PixelPoint ToPixels(PixelPoint point, uint dpi)
        => new(ToPixels(point.X, dpi), ToPixels(point.Y, dpi));

    /// <summary>把物理像素点换算为 DIP 坐标。</summary>
    /// <param name="point">物理像素坐标。</param>
    /// <param name="dpi">来源显示器的 DPI。</param>
    /// <returns>DIP 坐标。</returns>
    public static PixelPoint ToDips(PixelPoint point, uint dpi)
        => new(ToDips(point.X, dpi), ToDips(point.Y, dpi));
}
