namespace Pawland.Core.Forms;

/// <summary>
/// 吸附评估纯函数：不接触窗口对象，只做几何判定，便于单元测试（ADR-0002）。
/// </summary>
/// <remarks>
/// <para>当前只支持顶边成岛：顶边命中即返回可成岛的吸附点，左右边框只做贴边对齐、不换形态，
/// 四角不做特殊处理（顶边优先）。后续扩展边缘适配时只改这里的判定，
/// 状态机与视图不动。</para>
/// <para>判定基于窗口矩形而非单点：窗口跟着指针走，用窗口边界到工作区边界的直线距离衡量，
/// 与用户看到的「边缘贴合程度」一致。</para>
/// </remarks>
public static class SnapEvaluator
{
    /// <summary>
    /// 评估给定窗口位置是否命中吸附边缘。
    /// </summary>
    /// <param name="windowBounds">窗口当前物理像素矩形。</param>
    /// <param name="workArea">所在显示器的工作区 <c>rcWork</c>。</param>
    /// <param name="options">允许的边缘集合与阈值。</param>
    /// <returns>
    /// 命中时给出边缘与吸附后的窗口左上角；未命中时返回 <see cref="SnapEvaluation.Miss"/>。
    /// 顶边吸附点水平居中于工作区中轴，并保证不超出左右边界。
    /// </returns>
    public static SnapEvaluation Evaluate(PixelRect windowBounds, PixelRect workArea, SnapOptions options)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(options.ThresholdPixels);

        if (workArea.IsEmpty || windowBounds.IsEmpty)
        {
            return SnapEvaluation.Miss;
        }

        double threshold = options.ThresholdPixels;

        // 顶边优先：四角不做单独处理，先把顶边吸附点算掉。
        if (options.Allows(SnapEdges.Top) && Math.Abs(windowBounds.Top - workArea.Top) <= threshold)
        {
            double centeredLeft = workArea.CenterX - (windowBounds.Width / 2.0);
            double x = WorkAreaGeometry.ClampToWorkArea(
                new PixelPoint(centeredLeft, workArea.Top),
                windowBounds.Size,
                workArea).X;

            return new SnapEvaluation(SnapEdges.Top, new PixelPoint(x, workArea.Top));
        }

        // 左右边框只贴边对齐，纵向位置保持并钳制在工作区内。
        if (options.Allows(SnapEdges.Left) && Math.Abs(windowBounds.Left - workArea.Left) <= threshold)
        {
            return new SnapEvaluation(SnapEdges.Left, AlignVertically(windowBounds, workArea, workArea.Left));
        }

        if (options.Allows(SnapEdges.Right) && Math.Abs(windowBounds.Right - workArea.Right) <= threshold)
        {
            return new SnapEvaluation(
                SnapEdges.Right,
                AlignVertically(windowBounds, workArea, workArea.Right - windowBounds.Width));
        }

        return SnapEvaluation.Miss;
    }

    /// <summary>贴边对齐时保留纵向位置，只做工作区内钳制。</summary>
    /// <param name="windowBounds">窗口当前矩形。</param>
    /// <param name="workArea">工作区。</param>
    /// <param name="targetLeft">对齐后的水平位置。</param>
    private static PixelPoint AlignVertically(PixelRect windowBounds, PixelRect workArea, double targetLeft)
        => WorkAreaGeometry.ClampToWorkArea(
            new PixelPoint(targetLeft, windowBounds.Top),
            windowBounds.Size,
            workArea);
}
