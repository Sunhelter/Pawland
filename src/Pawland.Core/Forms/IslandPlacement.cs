namespace Pawland.Core.Forms;

/// <summary>灵动岛收起态的两种外观形态（ADR-0006）。</summary>
public enum IslandAppearance
{
    /// <summary>悬浮胶囊态：原生 Acrylic，距工作区边缘保留可配置留白。</summary>
    FloatingCapsule = 0,

    /// <summary>物理刘海附着态：平齐贴紧工作区边缘，反向圆角随停靠边翻转。</summary>
    NotchAttached = 1,
}

/// <summary>灵动岛定位方式（ADR-0002、ADR-0006）。</summary>
public enum IslandPositionMode
{
    Docked = 0,
    Free = 1,
}

/// <summary>灵动岛停靠的工作区边缘（ADR-0002、ADR-0006）。</summary>
public enum IslandDockEdge
{
    Top = 0,
    Bottom = 1,
    Left = 2,
    Right = 3,
}

/// <summary>展开态 Flyout 相对收起态胶囊的弹出方向（ADR-0006）。</summary>
public enum FlyoutDirection
{
    Down = 0,
    Up = 1,
    Right = 2,
    Left = 3,
}

/// <summary>展开态 Flyout 的弹出方向与物理像素落点。</summary>
public readonly record struct FlyoutPlacement(FlyoutDirection Direction, PixelPoint Position);

/// <summary>灵动岛拖拽释放后的停靠判定结果（ADR-0002、ADR-0006）。</summary>
public readonly record struct IslandDockPlacement(
    IslandPositionMode Mode,
    IslandDockEdge Edge,
    PixelPoint Position);

/// <summary>
/// 灵动岛拖拽释放后的停靠判定纯函数（ADR-0002）：比较窗口边缘与工作区边缘距离，
/// 超过阈值则留在钳制后的自由位置。
/// </summary>
public static class IslandDocking
{
    /// <summary>默认停靠阈值，24 逻辑像素（ADR-0002）。</summary>
    public const double DefaultSnapThresholdDip = 24.0;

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

        (IslandDockEdge Edge, double Distance)[] candidates =
        [
            (IslandDockEdge.Top, Math.Abs(windowPosition.Y - workArea.Top)),
            (IslandDockEdge.Bottom, Math.Abs(workArea.Bottom - (windowPosition.Y + windowSize.Height))),
            (IslandDockEdge.Left, Math.Abs(windowPosition.X - workArea.Left)),
            (IslandDockEdge.Right, Math.Abs(workArea.Right - (windowPosition.X + windowSize.Width))),
        ];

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

/// <summary>
/// 灵动岛收起态胶囊与展开态 Flyout 的位置摆放纯函数（ADR-0006）：
/// 仅计算物理像素坐标，不修改固定窗口尺寸。
/// </summary>
public static class IslandPlacement
{
    /// <summary>胶囊与 Flyout 之间的默认留白（8 逻辑像素）。</summary>
    public const double DefaultFlyoutGapDip = 8.0;

    public static PixelPoint CapsuleTopCenter(PixelSize capsuleSize, PixelRect workArea)
        => WorkAreaGeometry.TopCenter(capsuleSize, workArea);

    public static PixelPoint FlyoutBelow(PixelRect capsuleBounds, PixelSize flyoutSize, PixelRect workArea, double gapPixels)
    {
        NumericGuard.NonNegative(gapPixels, nameof(gapPixels));

        if (capsuleBounds.IsEmpty)
        {
            return WorkAreaGeometry.TopCenter(flyoutSize, workArea);
        }

        PixelPoint centered = new(
            capsuleBounds.CenterX - (flyoutSize.Width / 2.0),
            capsuleBounds.Bottom + gapPixels);

        return WorkAreaGeometry.ClampToWorkArea(centered, flyoutSize, workArea);
    }

    /// <summary>按外观、停靠边与留白计算胶囊落点；附着态固定 0 px 平齐贴边。</summary>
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

    /// <summary>计算 Flyout 弹出方向与钳制后的落点：优先沿停靠边向外弹出，空间不足时改选剩余空间最大方向。</summary>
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

        Dictionary<FlyoutDirection, double> space = new()
        {
            [FlyoutDirection.Down] = workArea.Bottom - capsuleBounds.Bottom - gapPixels,
            [FlyoutDirection.Up] = capsuleBounds.Top - workArea.Top - gapPixels,
            [FlyoutDirection.Right] = workArea.Right - capsuleBounds.Right - gapPixels,
            [FlyoutDirection.Left] = capsuleBounds.Left - workArea.Left - gapPixels,
        };

        List<FlyoutDirection> ordered = DirectionsByPreference(dockEdge, space);
        FlyoutDirection direction = ordered.FirstOrDefault(
            candidate => space[candidate] >= RequiredExtent(candidate, flyoutSize),
            ordered[0]);

        PixelPoint position = Offset(capsuleBounds, flyoutSize, direction, gapPixels);
        return new FlyoutPlacement(direction, WorkAreaGeometry.ClampToWorkArea(position, flyoutSize, workArea));
    }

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

        List<FlyoutDirection> directions = new(4);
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

    private static double RequiredExtent(FlyoutDirection direction, PixelSize flyoutSize)
        => direction is FlyoutDirection.Down or FlyoutDirection.Up ? flyoutSize.Height : flyoutSize.Width;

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
