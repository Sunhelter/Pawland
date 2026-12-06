namespace Pawland.Core.Forms;

/// <summary>
/// 轮廓坐标换算：把视图输出的画布局部 DIP 轮廓换算成屏幕物理像素矩形的纯函数（ADR-0002、ADR-0003）。
/// </summary>
/// <remarks>
/// 视图只知道自己画布内的相对坐标，命中测试要的是屏幕坐标，两者的换算集中在这里，
/// 让 <c>App</c> 的窗口钩子保持一行调用，也让换算本身可以脱离窗口做单元测试。
/// 只适用于「窗口整体落在同一块显示器」的情形：跨屏混合 DPI 时窗口坐标本身由系统换算，
/// 这里按窗口当前 DPI 缩放即可，与平台层 <c>DpiConversion</c> 的局部换算口径一致。
/// </remarks>
public static class OutlineComposer
{
    /// <summary>
    /// 把局部轮廓换算到屏幕空间。
    /// </summary>
    /// <param name="localBounds">相对画布左上角的轮廓集合（DIP），允许为空。</param>
    /// <param name="windowOrigin">窗口左上角的屏幕物理像素坐标。</param>
    /// <param name="scale">窗口所在显示器的 DPI 缩放，1.0 表示 100%，必须为大于 0 的有限数。</param>
    /// <returns>屏幕空间物理像素矩形；传入空集合时返回空数组。</returns>
    public static IReadOnlyList<PixelRect> ToScreen(IReadOnlyList<PixelRect> localBounds, PixelPoint windowOrigin, double scale)
    {
        ArgumentNullException.ThrowIfNull(localBounds);
        NumericGuard.Finite(windowOrigin.X, nameof(windowOrigin));
        NumericGuard.Finite(windowOrigin.Y, nameof(windowOrigin));
        NumericGuard.Positive(scale, nameof(scale));

        if (localBounds.Count == 0)
        {
            return [];
        }

        PixelRect[] screen = new PixelRect[localBounds.Count];
        for (int i = 0; i < localBounds.Count; i++)
        {
            PixelRect local = localBounds[i];
            if (local.IsEmpty)
            {
                continue;
            }

            screen[i] = new PixelRect(
                windowOrigin.X + (local.Left * scale),
                windowOrigin.Y + (local.Top * scale),
                local.Width * scale,
                local.Height * scale);
        }

        return screen;
    }
}
