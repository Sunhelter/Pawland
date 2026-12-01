using Pawland.Core.Forms;
using Pawland.Native.Interop;

namespace Pawland.Native.Windowing;

/// <summary>Win32 <c>RECT</c> 与 <see cref="PixelRect"/> 之间的转换，避免各处重复拼宽度与高度。</summary>
internal static class RectAdapter
{
    /// <summary>转为物理像素矩形。Win32 矩形右下边界不含，正好与 <see cref="PixelRect"/> 的语义一致。</summary>
    /// <param name="rect">Win32 矩形。</param>
    internal static PixelRect ToPixelRect(RECT rect)
        => new(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
}
