using Pawland.Core.Forms;
using Pawland.Native.Interop;

namespace Pawland.Native.Windowing;

/// <summary>
/// 指针位置查询：自绘拖拽（不使用 <c>HTCAPTION</c>，ADR-0002）与悬停判定需要屏幕物理坐标，
/// 且窗口处于 <c>WS_EX_NOACTIVATE</c> 时无法接收焦点事件，只能查询系统指针位置。
/// </summary>
public static class CursorQuery
{
    /// <summary>
    /// 获取指针当前屏幕坐标（物理像素）。
    /// </summary>
    /// <returns>查询成功时返回坐标；系统调用失败时返回 <see langword="null"/>。</returns>
    public static PixelPoint? TryGetPosition()
    {
        if (!WindowingInterop.GetCursorPos(out POINT point))
        {
            return null;
        }

        return new PixelPoint(point.X, point.Y);
    }
}
