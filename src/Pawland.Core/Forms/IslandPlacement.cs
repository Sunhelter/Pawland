namespace Pawland.Core.Forms;

/// <summary>
/// 灵动岛外观形态
/// </summary>
public enum IslandAppearance
{
    FloatingIsland = 0,
    NotchAttached = 1,
}

/// <summary>
/// 灵动岛定位方式
/// </summary>
public enum IslandPositionMode
{
    Docked = 0,
    Free = 1,
}

/// <summary>
/// 灵动岛停靠边缘
/// </summary>
public enum IslandDockEdge
{
    Top = 0,
    Bottom = 1,
    Left = 2,
    Right = 3,
}

/// <summary>
/// 展开卡片弹出方向
/// </summary>
public enum FlyoutDirection
{
    Down = 0,
    Up = 1,
    Right = 2,
    Left = 3,
}

/// <summary>
/// 展开卡片落点
/// </summary>
public readonly record struct FlyoutPlacement(FlyoutDirection Direction, PixelPoint Position);

/// <summary>
/// 灵动岛停靠判定结果
/// </summary>
public readonly record struct IslandDockPlacement(
    IslandPositionMode Mode,
    IslandDockEdge Edge,
    PixelPoint Position);

/// <summary>
/// 灵动岛停靠判定
/// </summary>
public static class IslandDocking
{
    public const double DefaultSnapThresholdDip = 25.0;

    public static IslandDockPlacement Resolve(
        PixelPoint windowPosition,
        PixelSize windowSize,
        PixelRect workArea,
        double snapThresholdPixels,
        PixelSize? dockedSize = null,
        bool centerAlongEdge = true)
    {
        NumericGuard.NonNegative(snapThresholdPixels, nameof(snapThresholdPixels));

        PixelPoint free = WorkAreaGeometry.ClampToWorkArea(windowPosition, windowSize, workArea);

        if (workArea.IsEmpty || windowSize.IsEmpty)
        {
            return new IslandDockPlacement(IslandPositionMode.Free, IslandDockEdge.Top, free);
        }

        double topDistance = Math.Abs(windowPosition.Y - workArea.Top);
        double bottomDistance = Math.Abs(workArea.Bottom - (windowPosition.Y + windowSize.Height));

        // 竖排形态未设计前仅吸附工作区顶边与底边，避免拖到左右侧边吸成横条。
        IslandDockEdge nearest = topDistance <= bottomDistance ? IslandDockEdge.Top : IslandDockEdge.Bottom;
        double nearestDistance = Math.Min(topDistance, bottomDistance);

        if (nearestDistance > snapThresholdPixels)
        {
            return new IslandDockPlacement(IslandPositionMode.Free, IslandDockEdge.Top, free);
        }

        // 进入贴边阈值即切换为刘海形态；居中模式固定水平居中，自由移动保留当前水平位置。
        PixelSize targetSize = dockedSize is { IsEmpty: false } s ? s : windowSize;
        PixelPoint docked = centerAlongEdge
            ? IslandPlacement.CapsuleFor(targetSize, workArea, nearest, IslandAppearance.NotchAttached, 0.0)
            : IslandPlacement.FlushAlongHorizontalEdge(windowPosition, windowSize, targetSize, workArea, nearest);
        return new IslandDockPlacement(IslandPositionMode.Docked, nearest, docked);
    }
}

/// <summary>
/// 灵动岛与展开卡片定位
/// </summary>
public static class IslandPlacement
{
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

    /// <summary>
    /// 按外观与停靠边计算灵动岛落点
    /// </summary>
    public static PixelPoint CapsuleFor(
        PixelSize capsuleSize,
        PixelRect workArea,
        IslandDockEdge edge,
        IslandAppearance appearance,
        double edgeMarginPixels)
    {
        NumericGuard.NonNegative(edgeMarginPixels, nameof(edgeMarginPixels));

        // 附着态固定 0 px 平齐贴边。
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
    /// 按中心对齐换算切换形态后的自由位置
    /// </summary>
    public static PixelPoint SwitchSizeCentered(
        PixelPoint currentPosition,
        PixelSize currentSize,
        PixelSize targetSize,
        PixelRect workArea)
    {
        double x = currentPosition.X + ((currentSize.Width - targetSize.Width) / 2.0);
        double y = currentPosition.Y + ((currentSize.Height - targetSize.Height) / 2.0);
        return WorkAreaGeometry.ClampToWorkArea(new PixelPoint(x, y), targetSize, workArea);
    }

    /// <summary>
    /// 保持当前水平位置并平齐贴紧顶边或底边
    /// </summary>
    public static PixelPoint FlushAlongHorizontalEdge(
        PixelPoint currentPosition,
        PixelSize currentSize,
        PixelSize targetSize,
        PixelRect workArea,
        IslandDockEdge edge)
    {
        double x = currentPosition.X + ((currentSize.Width - targetSize.Width) / 2.0);
        double y = edge == IslandDockEdge.Bottom ? workArea.Bottom - targetSize.Height : workArea.Top;
        return WorkAreaGeometry.ClampToWorkArea(new PixelPoint(x, y), targetSize, workArea);
    }

    /// <summary>
    /// 计算展开卡片弹出方向与落点
    /// </summary>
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

        List<FlyoutDirection> ordered = DirectionsByPreference(dockEdge, capsuleBounds, workArea, space);
        FlyoutDirection direction = ordered.FirstOrDefault(
            candidate => space[candidate] >= RequiredExtent(candidate, flyoutSize),
            ordered[0]);

        PixelPoint position = Offset(capsuleBounds, flyoutSize, direction, gapPixels);
        return new FlyoutPlacement(direction, WorkAreaGeometry.ClampToWorkArea(position, flyoutSize, workArea));
    }

    private static List<FlyoutDirection> DirectionsByPreference(
        IslandDockEdge? dockEdge,
        PixelRect capsuleBounds,
        PixelRect workArea,
        Dictionary<FlyoutDirection, double> space)
    {
        // 自由位置按屏幕上下半区决定默认展开方向：上半屏向下、下半屏向上。
        FlyoutDirection preferred = dockEdge switch
        {
            IslandDockEdge.Top => FlyoutDirection.Down,
            IslandDockEdge.Bottom => FlyoutDirection.Up,
            IslandDockEdge.Left => FlyoutDirection.Right,
            IslandDockEdge.Right => FlyoutDirection.Left,
            _ => capsuleBounds.CenterY <= workArea.CenterY ? FlyoutDirection.Down : FlyoutDirection.Up,
        };

        List<FlyoutDirection> directions = new(4) { preferred };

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
