namespace Pawland.Core.Forms;

/// <summary>
/// 工作区几何纯函数：边界钳制与默认落点。全部以物理像素工作，不接触任何窗口对象。
/// </summary>
public static class WorkAreaGeometry
{
    /// <summary>
    /// 把窗口左上角钳制到工作区内，保证窗口整体不越界。
    /// 窗口比工作区还大时（例如任务栏挤压、竖屏小工作区）退化为贴左上边界，不做压缩。
    /// </summary>
    /// <param name="position">待钳制的窗口左上角。</param>
    /// <param name="windowSize">窗口尺寸。</param>
    /// <param name="workArea">显示器工作区 <c>rcWork</c>。</param>
    /// <returns>钳制后的窗口左上角；工作区或尺寸无效时原样返回。</returns>
    public static PixelPoint ClampToWorkArea(PixelPoint position, PixelSize windowSize, PixelRect workArea)
    {
        NumericGuard.Finite(position.X, nameof(position));
        NumericGuard.Finite(position.Y, nameof(position));

        if (workArea.IsEmpty || windowSize.IsEmpty)
        {
            return position;
        }

        return new PixelPoint(
            ClampAxis(position.X, windowSize.Width, workArea.Left, workArea.Right),
            ClampAxis(position.Y, windowSize.Height, workArea.Top, workArea.Bottom));
    }

    /// <summary>
    /// 计算自由态的默认落点：工作区右下角（ADR-0002 中首次启动与显示器变化回退的位置）。
    /// 调用方应传入主屏的 <c>rcWork</c>。
    /// </summary>
    /// <param name="windowSize">窗口尺寸。</param>
    /// <param name="workArea">显示器工作区 <c>rcWork</c>。</param>
    /// <param name="marginPixels">距右边与下边的留白，物理像素，默认贴边。</param>
    /// <returns>窗口左上角坐标，已按工作区钳制。</returns>
    public static PixelPoint DefaultFreePosition(PixelSize windowSize, PixelRect workArea, double marginPixels = 0.0)
    {
        NumericGuard.NonNegative(marginPixels, nameof(marginPixels));

        var bottomRight = new PixelPoint(
            workArea.Right - windowSize.Width - marginPixels,
            workArea.Bottom - windowSize.Height - marginPixels);

        return ClampToWorkArea(bottomRight, windowSize, workArea);
    }

    /// <summary>单轴钳制：窗口在该轴上可取的起点范围是 <c>[areaStart, areaEnd - extent]</c>。</summary>
    /// <param name="value">待钳制的坐标。</param>
    /// <param name="extent">窗口在该轴上的长度。</param>
    /// <param name="areaStart">工作区在该轴上的起点。</param>
    /// <param name="areaEnd">工作区在该轴上的终点（不含）。</param>
    private static double ClampAxis(double value, double extent, double areaStart, double areaEnd)
    {
        double maxStart = areaEnd - extent;

        // 窗口比工作区还长时 maxStart 会小于 areaStart，直接贴起点，避免 Math.Clamp 抛异常。
        return maxStart < areaStart ? areaStart : Math.Clamp(value, areaStart, maxStart);
    }
}
