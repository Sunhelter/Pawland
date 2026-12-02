namespace Pawland.Core.Forms;

/// <summary>
/// 吸附评估纯函数：不接触窗口对象，只做几何判定，便于单元测试（ADR-0002）。
/// </summary>
/// <remarks>
/// <para>上下边命中都返回可成岛的吸附点，左右边框只做贴边对齐、不换形态；
/// 四角不做特殊处理（顶边优先）。扩展边缘适配时只改这里的判定，状态机与视图不动。</para>
/// <para><b>命中判定看指针，落点计算看窗口。</b>ADR-0002 约定输入指针物理坐标，这里照此实现：
/// 拖拽时用户可能抓住窗口中部或偏下位置，指针拖到屏幕顶边时窗口上沿早已是负坐标，
/// 若改用窗口边缘距离判定，指针明明贴着顶边却会因为越界太远而判为未命中。
/// 窗口矩形只用于在命中后算出吸附落点（居中、贴边、纵向保持）。</para>
/// <para>只能传入指针当前所在显示器的工作区：判定只检查主轴距离，另一轴用工作区范围做交集约束，
/// 并不处理多显示器之间的重叠关系。</para>
/// </remarks>
public static class SnapEvaluator
{
    /// <summary>
    /// 评估指针位置是否命中吸附边缘。
    /// </summary>
    /// <param name="pointerPosition">指针当前位置（物理像素），释放点即以此为准。</param>
    /// <param name="windowBounds">被拖拽窗口的当前物理像素矩形，用于计算吸附落点。</param>
    /// <param name="workArea">指针所在显示器的工作区 <c>rcWork</c>。</param>
    /// <param name="options">允许的边缘集合与阈值。</param>
    /// <param name="settledSize">
    /// 吸附完成后窗口的尺寸。顶边成岛后承载的是灵动岛窗口，与小猫本体窗口尺寸不同（ADR-0006），
    /// 传入它可以让落点按岛窗宽度居中；省略或为空尺寸时按 <paramref name="windowBounds"/> 的尺寸居中。
    /// </param>
    /// <returns>
    /// 命中时给出边缘与吸附后的窗口左上角；未命中时返回 <see cref="SnapEvaluation.Miss"/>。
    /// 顶边吸附点水平居中于工作区中轴，并保证不超出左右边界。
    /// </returns>
    public static SnapEvaluation Evaluate(
        PixelPoint pointerPosition,
        PixelRect windowBounds,
        PixelRect workArea,
        SnapOptions options,
        PixelSize? settledSize = null)
    {
        NumericGuard.Finite(pointerPosition.X, nameof(pointerPosition));
        NumericGuard.Finite(pointerPosition.Y, nameof(pointerPosition));

        if (workArea.IsEmpty || windowBounds.IsEmpty)
        {
            return SnapEvaluation.Miss;
        }

        double threshold = options.ThresholdPixels;

        // 顶边优先：四角不做单独处理，先把顶边吸附点算掉。
        if (options.Allows(SnapEdges.Top)
            && IsWithin(pointerPosition.X, workArea.Left, workArea.Right)
            && Math.Abs(pointerPosition.Y - workArea.Top) <= threshold)
        {
            PixelSize islandSize = settledSize is { IsEmpty: false } s ? s : windowBounds.Size;
            double centeredLeft = workArea.CenterX - (islandSize.Width / 2.0);
            double x = WorkAreaGeometry.ClampToWorkArea(
                new PixelPoint(centeredLeft, workArea.Top),
                islandSize,
                workArea).X;

            return new SnapEvaluation(SnapEdges.Top, new PixelPoint(x, workArea.Top));
        }

        // 下边同样可以成岛：水平居中，纵向贴工作区下沿（避让任务栏，锚定 rcWork）。
        if (options.Allows(SnapEdges.Bottom)
            && IsWithin(pointerPosition.X, workArea.Left, workArea.Right)
            && Math.Abs(pointerPosition.Y - workArea.Bottom) <= threshold)
        {
            PixelSize islandSize = settledSize is { IsEmpty: false } s ? s : windowBounds.Size;
            var target = new PixelPoint(workArea.CenterX - (islandSize.Width / 2.0), workArea.Bottom - islandSize.Height);

            return new SnapEvaluation(
                SnapEdges.Bottom,
                WorkAreaGeometry.ClampToWorkArea(target, islandSize, workArea));
        }

        // 左右边框只贴边对齐：纵向位置保持并钳制在工作区内，窗口尺寸不变。
        if (options.Allows(SnapEdges.Left)
            && IsWithin(pointerPosition.Y, workArea.Top, workArea.Bottom)
            && Math.Abs(pointerPosition.X - workArea.Left) <= threshold)
        {
            return new SnapEvaluation(SnapEdges.Left, AlignVertically(windowBounds, workArea, workArea.Left));
        }

        if (options.Allows(SnapEdges.Right)
            && IsWithin(pointerPosition.Y, workArea.Top, workArea.Bottom)
            && Math.Abs(pointerPosition.X - workArea.Right) <= threshold)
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

    /// <summary>判断坐标是否落在闭区间内，用作跨轴交集约束。</summary>
    /// <param name="value">待判断的坐标。</param>
    /// <param name="start">区间起点（含）。</param>
    /// <param name="end">区间终点（含）。</param>
    private static bool IsWithin(double value, double start, double end) => value >= start && value <= end;
}
