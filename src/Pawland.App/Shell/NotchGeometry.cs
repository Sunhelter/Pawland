using System.Windows;
using System.Windows.Media;
using Pawland.Core.Forms;

namespace Pawland.App.Shell;

/// <summary>
/// 物理刘海附着态的自绘轮廓（ADR-0006）：贴边一侧用反向圆角融入工作区边缘，
/// 另一侧用常规圆角收边，随上 / 下 / 左 / 右停靠边自动翻转。
/// </summary>
/// <remarks>
/// 反向圆角无法用 <c>SetWindowRgn</c> 表达（没有抗锯齿），所以这里在分层透明窗口里画矢量
/// <see cref="Path"/>。圆弧按点采样成折线而不是 <c>ArcTo</c>：坐标全部显式算出来，
/// 四个方向的翻转不会因为扫掠方向写反而画成凹向错误的一侧。
/// </remarks>
internal static class NotchGeometry
{
    /// <summary>远离屏幕一侧的常规圆角半径（DIP），与设计稿的 rounded-b-lg 对齐。</summary>
    private const double CornerRadius = 8.0;

    /// <summary>与屏幕边缘衔接处的反向圆角半径（DIP），即设计稿里向两侧各延伸的 14px。</summary>
    private const double FlareRadius = 14.0;

    /// <summary>每段圆弧的采样步数，10 段在 36–40px 高度内已经看不出折线。</summary>
    private const int ArcSteps = 10;

    /// <summary>
    /// 按停靠边生成轮廓。
    /// </summary>
    /// <param name="width">窗口宽度（DIP）。</param>
    /// <param name="height">窗口高度（DIP）。</param>
    /// <param name="edge">贴住的停靠边。</param>
    /// <returns>已冻结的闭合轮廓；尺寸无效时为空几何。</returns>
    public static Geometry Create(double width, double height, IslandDockEdge edge)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 1.0 || height <= 1.0)
        {
            return Geometry.Empty;
        }

        bool horizontal = edge is IslandDockEdge.Top or IslandDockEdge.Bottom;
        double localWidth = horizontal ? width : height;
        double localHeight = horizontal ? height : width;

        double cr = Math.Min(CornerRadius, Math.Min(localWidth, localHeight) / 2.0);
        double fr = Math.Min(FlareRadius, Math.Min(localWidth / 2.0, localHeight / 2.0));

        var local = new List<Point>(64);

        // 贴边一侧平齐且满宽：左右两端各用一段反向圆角从屏幕边缘收进主体侧面，
        // 圆心落在贴边线上（fr, 0），弧线朝窗口角点方向鼓起，看起来就是设计稿里向外延伸的 14px 衔接。
        local.Add(new Point(0.0, 0.0));
        AppendArc(local, fr, 0.0, fr, 180.0, 90.0);

        // 主体左侧竖边，收到底部的常规圆角。
        local.Add(new Point(fr, localHeight - cr));
        AppendArc(local, fr + cr, localHeight - cr, cr, 180.0, 90.0);

        // 底边与右侧常规圆角。
        local.Add(new Point(localWidth - fr - cr, localHeight));
        AppendArc(local, localWidth - fr - cr, localHeight - cr, cr, 90.0, 0.0);

        // 主体右侧竖边，再沿右上反向圆角回到贴边线右端。
        local.Add(new Point(localWidth - fr, fr));
        AppendArc(local, localWidth - fr, 0.0, fr, 90.0, 0.0);

        var geometry = new StreamGeometry();
        using (StreamGeometryContext context = geometry.Open())
        {
            context.BeginFigure(Map(local[0], width, height, edge), isFilled: true, isClosed: true);

            var rest = new Point[local.Count - 1];
            for (int index = 1; index < local.Count; index++)
            {
                rest[index - 1] = Map(local[index], width, height, edge);
            }

            context.PolyLineTo(rest, isStroked: true, isSmoothJoin: true);
        }

        geometry.Freeze();
        return geometry;
    }

    /// <summary>把「贴上边」坐标系里的点映射到实际停靠边。</summary>
    /// <param name="point">局部坐标。</param>
    /// <param name="width">窗口宽度。</param>
    /// <param name="height">窗口高度。</param>
    /// <param name="edge">停靠边。</param>
    private static Point Map(Point point, double width, double height, IslandDockEdge edge) => edge switch
    {
        // 局部宽度等于窗口高度，局部 u 沿左边缘向下。
        IslandDockEdge.Left => new Point(point.Y, point.X),
        IslandDockEdge.Right => new Point(width - point.Y, point.X),
        IslandDockEdge.Bottom => new Point(width - point.X, height - point.Y),
        _ => point,
    };

    /// <summary>
    /// 从 <paramref name="startDegrees"/> 沿角度到 <paramref name="endDegrees"/> 采样一段圆弧
    /// （不重复起点，由调用方决定是否先加直边端点）。
    /// </summary>
    /// <param name="points">目标点列表。</param>
    /// <param name="centerX">圆心 X。</param>
    /// <param name="centerY">圆心 Y。</param>
    /// <param name="radius">半径。</param>
    /// <param name="startDegrees">起始角度，0 度为 3 点方向、顺时针增大。</param>
    /// <param name="endDegrees">结束角度。</param>
    private static void AppendArc(
        List<Point> points,
        double centerX,
        double centerY,
        double radius,
        double startDegrees,
        double endDegrees)
    {
        for (int step = 1; step <= ArcSteps; step++)
        {
            double degrees = startDegrees + ((endDegrees - startDegrees) * step / ArcSteps);
            double radians = degrees * Math.PI / 180.0;

            points.Add(new Point(
                centerX + (radius * Math.Cos(radians)),
                centerY + (radius * Math.Sin(radians))));
        }
    }
}
