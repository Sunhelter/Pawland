using Pawland.Core.Forms;

namespace Pawland.Native.Windowing;

/// <summary>WM_NCHITTEST 的返回值，仅保留 Pawland 用到的两项。</summary>
public enum HitTestResult
{
    Transparent = -1,
    Client = 1,
}

/// <summary>轮廓命中判定（ADR-0002）：以视图输出的屏幕空间包围盒代替逐像素 alpha 判定，全部是纯函数。</summary>
public static class OutlineHitTest
{
    // HTTRANSPARENT 只能穿透到同一线程内的下层窗口；跨进程穿透依赖分层窗口 alpha 为 0，轮廓外像素必须完全透明。
    public static PixelPoint UnpackScreenPoint(nint lParam)
    {
        // 先转成 long 再按 16 位切片：nint 为负时高位是符号扩展，右移后必须再掩码。
        long packed = lParam;
        short x = unchecked((short)(packed & 0xFFFF));
        short y = unchecked((short)((packed >> 16) & 0xFFFF));

        return new PixelPoint(x, y);
    }

    // 超出 16 位有符号范围的值会被截断。
    public static nint PackScreenPoint(PixelPoint point)
    {
        int x = (int)point.X;
        int y = (int)point.Y;
        int packed = ((y & 0xFFFF) << 16) | (x & 0xFFFF);

        return new nint(packed);
    }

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

    public static HitTestResult Evaluate(IReadOnlyList<PixelRect> outline, PixelPoint point)
        => Contains(outline, point) ? HitTestResult.Client : HitTestResult.Transparent;

    // 供 HwndSource 钩子直接复用：输入 lParam，输出可原样作为消息结果返回。
    public static nint EvaluateLParam(nint lParam, IReadOnlyList<PixelRect> outline)
        => (nint)unchecked((int)Evaluate(outline, UnpackScreenPoint(lParam)));
}
