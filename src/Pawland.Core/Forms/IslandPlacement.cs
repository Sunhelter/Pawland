namespace Pawland.Core.Forms;

/// <summary>
/// 灵动岛两块窗口的摆放纯函数：收起态胶囊贴工作区顶边居中，展开态 Flyout 卡片在胶囊正下方（ADR-0006）。
/// </summary>
/// <remarks>
/// 收起与展开各用一块固定尺寸的窗口，展开只是显隐与淡入，不做尺寸过渡，
/// 因此这里只算位置、不算尺寸（AGENTS.md 禁止每帧改窗口尺寸）。
/// 全部输入输出都是物理像素，DIP 换算由平台层完成（ADR-0002）。
/// </remarks>
public static class IslandPlacement
{
    /// <summary>胶囊与 Flyout 之间的默认留白，8 逻辑像素（Fluent 2 的 8px 网格）。</summary>
    public const double DefaultFlyoutGapDip = 8.0;

    /// <summary>
    /// 收起态胶囊的落点：贴合工作区 <c>rcWork</c> 顶边并水平居中。
    /// </summary>
    /// <param name="capsuleSize">胶囊尺寸（物理像素）。</param>
    /// <param name="workArea">目标显示器的工作区 <c>rcWork</c>。</param>
    /// <returns>胶囊窗口左上角，已按工作区钳制。</returns>
    public static PixelPoint CapsuleTopCenter(PixelSize capsuleSize, PixelRect workArea)
        => WorkAreaGeometry.TopCenter(capsuleSize, workArea);

    /// <summary>
    /// 展开态 Flyout 的落点：与胶囊同轴居中，纵向紧贴胶囊下沿留出 <paramref name="gapPixels"/>。
    /// </summary>
    /// <param name="capsuleBounds">胶囊当前矩形（物理像素）。</param>
    /// <param name="flyoutSize">Flyout 尺寸（物理像素）。</param>
    /// <param name="workArea">胶囊所在显示器的工作区，用于钳制，避免卡片落到任务栏下方或屏幕外。</param>
    /// <param name="gapPixels">
    /// 胶囊与卡片的纵向间距（物理像素）。调用方按 DPI 把 8 逻辑像素换算后传入。
    /// </param>
    /// <returns>Flyout 窗口左上角，已按工作区钳制。</returns>
    public static PixelPoint FlyoutBelow(PixelRect capsuleBounds, PixelSize flyoutSize, PixelRect workArea, double gapPixels)
    {
        NumericGuard.NonNegative(gapPixels, nameof(gapPixels));

        if (capsuleBounds.IsEmpty)
        {
            return WorkAreaGeometry.TopCenter(flyoutSize, workArea);
        }

        var centered = new PixelPoint(
            capsuleBounds.CenterX - (flyoutSize.Width / 2.0),
            capsuleBounds.Bottom + gapPixels);

        return WorkAreaGeometry.ClampToWorkArea(centered, flyoutSize, workArea);
    }

    /// <summary>
    /// 按收起态外观、停靠边与留白计算胶囊落点（ADR-0002 / ADR-0006 变更记录）。
    /// 悬浮胶囊态应用 <paramref name="edgeMarginPixels"/>，物理刘海附着态固定 0px 平齐贴边。
    /// 水平边居中，垂直边按工作区中轴居中，最终一律钳制在 <c>rcWork</c> 内。
    /// </summary>
    /// <param name="capsuleSize">胶囊尺寸（物理像素）。</param>
    /// <param name="workArea">目标显示器的工作区 <c>rcWork</c>。</param>
    /// <param name="edge">停靠边。</param>
    /// <param name="appearance">收起态外观形态。</param>
    /// <param name="edgeMarginPixels">悬浮胶囊态距边的留白（物理像素），由调用方按 DPI 换算。</param>
    /// <returns>胶囊窗口左上角；工作区或尺寸为空时原样返回计算值。</returns>
    public static PixelPoint CapsuleFor(
        PixelSize capsuleSize,
        PixelRect workArea,
        IslandDockEdge edge,
        IslandAppearance appearance,
        double edgeMarginPixels)
    {
        NumericGuard.NonNegative(edgeMarginPixels, nameof(edgeMarginPixels));

        double margin = appearance == IslandAppearance.NotchAttached ? 0.0 : edgeMarginPixels;

        PixelPoint target = edge switch
        {
            IslandDockEdge.Bottom => new PixelPoint(
                workArea.CenterX - (capsuleSize.Width / 2.0),
                workArea.Bottom - capsuleSize.Height - margin),
            IslandDockEdge.Left => new PixelPoint(
                workArea.Left + margin,
                workArea.CenterY - (capsuleSize.Height / 2.0)),
            IslandDockEdge.Right => new PixelPoint(
                workArea.Right - capsuleSize.Width - margin,
                workArea.CenterY - (capsuleSize.Height / 2.0)),
            _ => new PixelPoint(
                workArea.CenterX - (capsuleSize.Width / 2.0),
                workArea.Top + margin),
        };

        return WorkAreaGeometry.ClampToWorkArea(target, capsuleSize, workArea);
    }

    /// <summary>
    /// 计算展开态 Flyout 的弹出方向与落点：优先沿停靠边向外弹出，空间不足时按工作区剩余空间改向，
    /// 始终钳制在 <c>rcWork</c> 内（ADR-0006 变更记录）。
    /// </summary>
    /// <param name="capsuleBounds">胶囊当前矩形（物理像素）。</param>
    /// <param name="flyoutSize">Flyout 尺寸（物理像素）。</param>
    /// <param name="workArea">胶囊所在显示器的工作区 <c>rcWork</c>。</param>
    /// <param name="gapPixels">胶囊与卡片的间距（物理像素）。</param>
    /// <param name="dockEdge">当前停靠边；为 <see langword="null"/> 时纯按剩余空间选方向。</param>
    /// <returns>弹出方向与窗口左上角。</returns>
    public static FlyoutPlacement ResolveFlyout(
        PixelRect capsuleBounds,
        PixelSize flyoutSize,
        PixelRect workArea,
        double gapPixels,
        IslandDockEdge? dockEdge = null)
    {
        NumericGuard.NonNegative(gapPixels, nameof(gapPixels));

        if (capsuleBounds.IsEmpty || workArea.IsEmpty || flyoutSize.IsEmpty)
        {
            return new FlyoutPlacement(FlyoutDirection.Down, WorkAreaGeometry.TopCenter(flyoutSize, workArea));
        }

        var space = new Dictionary<FlyoutDirection, double>
        {
            [FlyoutDirection.Down] = workArea.Bottom - capsuleBounds.Bottom - gapPixels,
            [FlyoutDirection.Up] = capsuleBounds.Top - workArea.Top - gapPixels,
            [FlyoutDirection.Right] = workArea.Right - capsuleBounds.Right - gapPixels,
            [FlyoutDirection.Left] = capsuleBounds.Left - workArea.Left - gapPixels,
        };

        var ordered = DirectionsByPreference(dockEdge, space);

        FlyoutDirection direction = ordered.FirstOrDefault(
            candidate => space[candidate] >= RequiredExtent(candidate, flyoutSize),
            ordered[0]);

        PixelPoint position = Offset(capsuleBounds, flyoutSize, direction, gapPixels);
        return new FlyoutPlacement(direction, WorkAreaGeometry.ClampToWorkArea(position, flyoutSize, workArea));
    }

    /// <summary>按停靠边优先、其余方向按剩余空间从大到小排序。</summary>
    /// <param name="dockEdge">停靠边，可以为 <see langword="null"/>。</param>
    /// <param name="space">各方向的可用空间。</param>
    private static List<FlyoutDirection> DirectionsByPreference(
        IslandDockEdge? dockEdge,
        Dictionary<FlyoutDirection, double> space)
    {
        FlyoutDirection? preferred = dockEdge switch
        {
            IslandDockEdge.Top => FlyoutDirection.Down,
            IslandDockEdge.Bottom => FlyoutDirection.Up,
            IslandDockEdge.Left => FlyoutDirection.Right,
            IslandDockEdge.Right => FlyoutDirection.Left,
            _ => null,
        };

        var directions = new List<FlyoutDirection>(4);
        if (preferred is FlyoutDirection first)
        {
            directions.Add(first);
        }

        directions.AddRange(
            Enum.GetValues<FlyoutDirection>()
                .Where(item => item != preferred)
                .OrderByDescending(item => space[item]));

        return directions;
    }

    /// <summary>取某个方向需要的卡片跨度。</summary>
    /// <param name="direction">弹出方向。</param>
    /// <param name="flyoutSize">卡片尺寸。</param>
    private static double RequiredExtent(FlyoutDirection direction, PixelSize flyoutSize)
        => direction is FlyoutDirection.Down or FlyoutDirection.Up ? flyoutSize.Height : flyoutSize.Width;

    /// <summary>按方向算出卡片的理想左上角（尚未钳制）。</summary>
    /// <param name="capsule">胶囊矩形。</param>
    /// <param name="flyoutSize">卡片尺寸。</param>
    /// <param name="direction">弹出方向。</param>
    /// <param name="gap">间距。</param>
    private static PixelPoint Offset(
        PixelRect capsule,
        PixelSize flyoutSize,
        FlyoutDirection direction,
        double gap) => direction switch
    {
        FlyoutDirection.Up => new PixelPoint(
            capsule.CenterX - (flyoutSize.Width / 2.0),
            capsule.Top - gap - flyoutSize.Height),
        FlyoutDirection.Right => new PixelPoint(
            capsule.Right + gap,
            capsule.CenterY - (flyoutSize.Height / 2.0)),
        FlyoutDirection.Left => new PixelPoint(
            capsule.Left - gap - flyoutSize.Width,
            capsule.CenterY - (flyoutSize.Height / 2.0)),
        _ => new PixelPoint(
            capsule.CenterX - (flyoutSize.Width / 2.0),
            capsule.Bottom + gap),
    };

}
