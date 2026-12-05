using Pawland.Core.Forms;

namespace Pawland.Native.Windowing;

/// <summary><c>WM_NCHITTEST</c> 的返回值，仅保留 Pawland 用到的两项。</summary>
public enum HitTestResult
{
    /// <summary><c>HTTRANSPARENT</c>：把命中测试交给下层窗口，点击穿透（ADR-0002）。</summary>
    Transparent = -1,

    /// <summary><c>HTCLIENT</c>：落在可视轮廓内，由本窗口接收鼠标。</summary>
    Client = 1,
}

/// <summary>
/// 轮廓命中判定（ADR-0002）：以视图输出的屏幕空间包围盒集合代替逐像素 alpha 判定。
/// 全部是纯函数，可在不创建窗口的情况下验证。
/// </summary>
/// <remarks>
/// <c>HTTRANSPARENT</c> 只会将命中测试转给<b>同一线程</b>内的下层窗口，无法跨进程穿透到桌面或其他应用。
/// 因此小猫本体窗口在轮廓之外还必须保证像素 <c>alpha</c> 为 0（分层窗口由系统按 alpha 跨进程穿透），
/// 否则轮廓外的阴影等非零 alpha 区域仍会挡住下层窗口。
/// </remarks>
public static class OutlineHitTest
{
    /// <summary>
    /// 从 <c>WM_NCHITTEST</c> 的 <c>lParam</c> 解出屏幕坐标：低 16 位为 X、高 16 位为 Y，
    /// 两者都是<b>有符号</b> 16 位整数，因此副屏位于主屏左侧或上方时得到的负坐标也能正确还原。
    /// </summary>
    /// <param name="lParam">消息的 <c>lParam</c>。</param>
    /// <returns>屏幕物理坐标。</returns>
    public static PixelPoint UnpackScreenPoint(nint lParam)
    {
        // 先转成 long 再按 16 位切片：nint 为负时高位是符号扩展，右移后必须再掩码。
        long packed = lParam;
        short x = unchecked((short)(packed & 0xFFFF));
        short y = unchecked((short)((packed >> 16) & 0xFFFF));

        return new PixelPoint(x, y);
    }

    /// <summary>
    /// 将屏幕坐标打包为 <c>WM_NCHITTEST</c> 的 <c>lParam</c> 形式（低 16 位 X、高 16 位 Y），
    /// 便于模拟消息与单元测试。超出 16 位有符号范围的值会被截断。
    /// </summary>
    /// <param name="point">屏幕物理坐标。</param>
    /// <returns>打包后的 <c>lParam</c>。</returns>
    public static nint PackScreenPoint(PixelPoint point)
    {
        int x = (int)point.X;
        int y = (int)point.Y;
        int packed = ((y & 0xFFFF) << 16) | (x & 0xFFFF);

        return new nint(packed);
    }

    /// <summary>判断屏幕坐标是否落在任一可视轮廓矩形内。</summary>
    /// <param name="outline">屏幕空间的轮廓包围盒集合，右下边界不含。</param>
    /// <param name="point">屏幕物理坐标。</param>
    /// <returns>落在任一矩形内时返回 <see langword="true"/>。</returns>
    public static bool Contains(IReadOnlyList<PixelRect> outline, PixelPoint point)
    {
        ArgumentNullException.ThrowIfNull(outline);

        for (int i = 0; i < outline.Count; i++)
        {
            PixelRect rect = outline[i];
            if (rect.IsEmpty)
            {
                continue;
            }

            if (point.X >= rect.Left && point.X < rect.Right && point.Y >= rect.Top && point.Y < rect.Bottom)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>计算命中结果：轮廓内为 <see cref="HitTestResult.Client"/>，否则穿透。</summary>
    /// <param name="outline">屏幕空间的轮廓包围盒集合。</param>
    /// <param name="point">屏幕物理坐标。</param>
    /// <returns>落在轮廓内返回 <see cref="HitTestResult.Client"/>，否则返回 <see cref="HitTestResult.Transparent"/>。</returns>
    public static HitTestResult Evaluate(IReadOnlyList<PixelRect> outline, PixelPoint point)
        => Contains(outline, point) ? HitTestResult.Client : HitTestResult.Transparent;

    /// <summary>
    /// 供 <c>Pawland.App</c> 在 <c>HwndSource</c> 钩子里直接复用的薄封装：
    /// 输入 <c>WM_NCHITTEST</c> 的 <c>lParam</c>，输出可直接作为消息结果返回的值。
    /// </summary>
    /// <param name="lParam">消息的 <c>lParam</c>。</param>
    /// <param name="outline">屏幕空间的轮廓包围盒集合。</param>
    /// <returns><see cref="HitTestResult"/> 的整数值。</returns>
    public static nint EvaluateLParam(nint lParam, IReadOnlyList<PixelRect> outline)
        => (nint)unchecked((int)Evaluate(outline, UnpackScreenPoint(lParam)));
}
