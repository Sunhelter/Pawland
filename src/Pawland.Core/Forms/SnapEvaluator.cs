namespace Pawland.Core.Forms;

/// <summary>
/// 吸附判定工作区边缘
/// </summary>
[Flags]
public enum SnapEdges
{
    None = 0,
    Top = 1 << 0,
    Left = 1 << 1,
    Right = 1 << 2,
    Bottom = 1 << 3,
    Sides = Left | Right,
    All = Top | Sides,
}

/// <summary>
/// 吸附判定参数
/// </summary>
public readonly record struct SnapOptions
{
    public const double DefaultThresholdDip = 24.0;

    public SnapOptions(SnapEdges allowedEdges, double thresholdPixels)
    {
        // NaN 会使距离比较恒为 false，在此统一拦截。
        NumericGuard.NonNegative(thresholdPixels, nameof(thresholdPixels));

        AllowedEdges = allowedEdges;
        ThresholdPixels = thresholdPixels;
    }

    public SnapEdges AllowedEdges { get; }
    public double ThresholdPixels { get; }

    public static SnapOptions Default => new(SnapEdges.All, DefaultThresholdDip);

    public static SnapOptions FromDip(SnapEdges allowedEdges, double dpiScale)
    {
        NumericGuard.Positive(dpiScale, nameof(dpiScale));
        return new SnapOptions(allowedEdges, DefaultThresholdDip * dpiScale);
    }

    public bool Allows(SnapEdges edge) => edge != SnapEdges.None && (AllowedEdges & edge) == edge;
}

/// <summary>
/// 吸附评估结果
/// </summary>
public readonly record struct SnapEvaluation(SnapEdges Edge, PixelPoint Position)
{
    public static SnapEvaluation Miss => new(SnapEdges.None, default);

    public bool IsHit => Edge != SnapEdges.None;

    // 上下边吸附切换为岛态，左右边框仅贴边对齐。
    public bool FormsIsland => Edge is SnapEdges.Top or SnapEdges.Bottom;

    public bool IsEdgeAlignment => IsHit && !FormsIsland;
}

/// <summary>
/// 工作区边缘吸附评估
/// </summary>
public static class SnapEvaluator
{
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

        // 顶边优先，四角不做特殊分支。
        if (options.Allows(SnapEdges.Top)
            && IsWithin(pointerPosition.X, workArea.Left, workArea.Right)
            && Math.Abs(pointerPosition.Y - workArea.Top) <= threshold)
        {
            PixelSize islandSize = settledSize is { IsEmpty: false } s ? s : windowBounds.Size;
            return new SnapEvaluation(SnapEdges.Top, WorkAreaGeometry.TopCenter(islandSize, workArea));
        }

        if (options.Allows(SnapEdges.Bottom)
            && IsWithin(pointerPosition.X, workArea.Left, workArea.Right)
            && Math.Abs(pointerPosition.Y - workArea.Bottom) <= threshold)
        {
            PixelSize islandSize = settledSize is { IsEmpty: false } s ? s : windowBounds.Size;
            PixelPoint target = new(workArea.CenterX - (islandSize.Width / 2.0), workArea.Bottom - islandSize.Height);

            return new SnapEvaluation(
                SnapEdges.Bottom,
                WorkAreaGeometry.ClampToWorkArea(target, islandSize, workArea));
        }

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

    private static PixelPoint AlignVertically(PixelRect windowBounds, PixelRect workArea, double targetLeft)
        => WorkAreaGeometry.ClampToWorkArea(
            new PixelPoint(targetLeft, windowBounds.Top),
            windowBounds.Size,
            workArea);

    private static bool IsWithin(double value, double start, double end) => value >= start && value <= end;
}
