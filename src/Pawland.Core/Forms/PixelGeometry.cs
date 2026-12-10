namespace Pawland.Core.Forms;

/// <summary>
/// 物理像素坐标点
/// </summary>
public readonly record struct PixelPoint(double X, double Y);

/// <summary>
/// 物理像素尺寸
/// </summary>
public readonly record struct PixelSize(double Width, double Height)
{
    public bool IsEmpty => Width <= 0.0 || Height <= 0.0;
}

/// <summary>
/// 物理像素矩形
/// </summary>
public readonly record struct PixelRect(double Left, double Top, double Width, double Height)
{
    public static PixelRect Empty => default;

    public double Right => Left + Width;
    public double Bottom => Top + Height;
    public double CenterX => Left + (Width / 2.0);
    public double CenterY => Top + (Height / 2.0);
    public bool IsEmpty => Width <= 0.0 || Height <= 0.0;
    public PixelSize Size => new(Width, Height);
    public PixelPoint TopLeft => new(Left, Top);
    public PixelPoint BottomRight => new(Right, Bottom);

    public bool IntersectsWith(PixelRect other)
        => !IsEmpty
            && !other.IsEmpty
            && Left < other.Right
            && other.Left < Right
            && Top < other.Bottom
            && other.Top < Bottom;
}

/// <summary>
/// 工作区几何钳制与落点
/// </summary>
public static class WorkAreaGeometry
{
    /// <summary>
    /// 钳制窗口左上角到工作区
    /// </summary>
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
    /// 计算自由态默认右下角落点
    /// </summary>
    public static PixelPoint DefaultFreePosition(PixelSize windowSize, PixelRect workArea, double marginPixels = 0.0)
    {
        NumericGuard.NonNegative(marginPixels, nameof(marginPixels));

        var bottomRight = new PixelPoint(
            workArea.Right - windowSize.Width - marginPixels,
            workArea.Bottom - windowSize.Height - marginPixels);

        return ClampToWorkArea(bottomRight, windowSize, workArea);
    }

    public static bool FitsWithin(
        PixelPoint position,
        PixelSize windowSize,
        PixelRect workArea,
        double tolerancePixels = 1.0)
    {
        NumericGuard.Finite(position.X, nameof(position));
        NumericGuard.Finite(position.Y, nameof(position));
        NumericGuard.NonNegative(tolerancePixels, nameof(tolerancePixels));

        if (workArea.IsEmpty || windowSize.IsEmpty)
        {
            return false;
        }

        return position.X >= workArea.Left - tolerancePixels
            && position.Y >= workArea.Top - tolerancePixels
            && position.X + windowSize.Width <= workArea.Right + tolerancePixels
            && position.Y + windowSize.Height <= workArea.Bottom + tolerancePixels;
    }

    /// <summary>
    /// 计算顶边水平居中落点
    /// </summary>
    public static PixelPoint TopCenter(PixelSize windowSize, PixelRect workArea)
        => ClampToWorkArea(new PixelPoint(workArea.CenterX - (windowSize.Width / 2.0), workArea.Top), windowSize, workArea);

    private static double ClampAxis(double value, double extent, double areaStart, double areaEnd)
    {
        double maxStart = areaEnd - extent;

        // 窗口超出工作区跨度时 maxStart < areaStart，直接贴起点避免 Math.Clamp 抛异常。
        return maxStart < areaStart ? areaStart : Math.Clamp(value, areaStart, maxStart);
    }
}

/// <summary>
/// 轮廓坐标屏幕换算
/// </summary>
public static class OutlineComposer
{
    public static IReadOnlyList<PixelRect> ToScreen(IReadOnlyList<PixelRect> localBounds, PixelPoint windowOrigin, double scale)
    {
        ArgumentNullException.ThrowIfNull(localBounds);
        NumericGuard.Finite(windowOrigin.X, nameof(windowOrigin));
        NumericGuard.Finite(windowOrigin.Y, nameof(windowOrigin));
        NumericGuard.Positive(scale, nameof(scale));

        if (localBounds.Count == 0)
        {
            return [];
        }

        PixelRect[] screen = new PixelRect[localBounds.Count];
        for (int i = 0; i < localBounds.Count; i++)
        {
            PixelRect local = localBounds[i];
            if (local.IsEmpty)
            {
                continue;
            }

            screen[i] = new PixelRect(
                windowOrigin.X + (local.Left * scale),
                windowOrigin.Y + (local.Top * scale),
                local.Width * scale,
                local.Height * scale);
        }

        return screen;
    }
}
