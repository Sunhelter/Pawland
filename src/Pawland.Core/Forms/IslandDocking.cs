namespace Pawland.Core.Forms;

/// <summary>一次停靠判定的结果：贴边停靠或留在自由位置（ADR-0002 / ADR-0006）。</summary>
/// <param name="Mode">判定后的定位方式。</param>
/// <param name="Edge">贴边时的停靠边；自由模式下保留原停靠边，便于下次恢复。</param>
/// <param name="Position">判定后的窗口左上角（物理像素），已按工作区钳制。</param>
public readonly record struct IslandDockPlacement(
    IslandPositionMode Mode,
    IslandDockEdge Edge,
    PixelPoint Position);

/// <summary>
/// 灵动岛拖拽释放后的停靠判定纯函数（ADR-0002）。输入窗口矩形与工作区，
/// 输出「贴哪条边」以及按外观与留白算出的落点；不接触窗口对象，便于单元测试。
/// </summary>
/// <remarks>
/// 判定只看窗口边到工作区边的距离，超过阈值就留在原地（自由模式），
/// 与小猫的吸附判定使用同一套 24 逻辑像素阈值；阈值由调用方按 DPI 换算成物理像素。
/// </remarks>
public static class IslandDocking
{
    /// <summary>默认停靠阈值，24 逻辑像素（ADR-0002）。</summary>
    public const double DefaultSnapThresholdDip = 24.0;

    /// <summary>
    /// 判断拖拽释放后的停靠方式与落点。
    /// </summary>
    /// <param name="windowPosition">释放时的窗口左上角（物理像素）。</param>
    /// <param name="windowSize">窗口尺寸（物理像素）。</param>
    /// <param name="workArea">窗口所在显示器的工作区 <c>rcWork</c>。</param>
    /// <param name="appearance">收起态外观形态，决定是否应用留白。</param>
    /// <param name="edgeMarginPixels">悬浮胶囊态距边留白（物理像素），附着态忽略。</param>
    /// <param name="snapThresholdPixels">停靠阈值（物理像素），必须为非负有限数。</param>
    /// <returns>
    /// 任一条边在阈值内时返回贴该边的停靠落点；否则返回自由模式与钳制后的原位置。
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="snapThresholdPixels"/> 为负数或非有限数。</exception>
    public static IslandDockPlacement Resolve(
        PixelPoint windowPosition,
        PixelSize windowSize,
        PixelRect workArea,
        IslandAppearance appearance,
        double edgeMarginPixels,
        double snapThresholdPixels)
    {
        NumericGuard.NonNegative(edgeMarginPixels, nameof(edgeMarginPixels));
        NumericGuard.NonNegative(snapThresholdPixels, nameof(snapThresholdPixels));

        PixelPoint free = WorkAreaGeometry.ClampToWorkArea(windowPosition, windowSize, workArea);

        if (workArea.IsEmpty || windowSize.IsEmpty)
        {
            return new IslandDockPlacement(IslandPositionMode.Free, IslandDockEdge.Top, free);
        }

        var candidates = new (IslandDockEdge Edge, double Distance)[4]
        {
            (IslandDockEdge.Top, Math.Abs(windowPosition.Y - workArea.Top)),
            (IslandDockEdge.Bottom, Math.Abs(workArea.Bottom - (windowPosition.Y + windowSize.Height))),
            (IslandDockEdge.Left, Math.Abs(windowPosition.X - workArea.Left)),
            (IslandDockEdge.Right, Math.Abs(workArea.Right - (windowPosition.X + windowSize.Width))),
        };

        IslandDockEdge nearest = IslandDockEdge.Top;
        double nearestDistance = double.PositiveInfinity;

        foreach ((IslandDockEdge edge, double distance) in candidates)
        {
            if (distance < nearestDistance)
            {
                nearest = edge;
                nearestDistance = distance;
            }
        }

        if (nearestDistance > snapThresholdPixels)
        {
            return new IslandDockPlacement(IslandPositionMode.Free, IslandDockEdge.Top, free);
        }

        PixelPoint docked = IslandPlacement.CapsuleFor(windowSize, workArea, nearest, appearance, edgeMarginPixels);
        return new IslandDockPlacement(IslandPositionMode.Docked, nearest, docked);
    }
}
