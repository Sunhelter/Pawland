namespace Pawland.Core.Forms;

/// <summary>平台无关的物理像素坐标点，原点为主显示器左上角（ADR-0002）。</summary>
public readonly record struct PixelPoint(double X, double Y);

/// <summary>平台无关的物理像素尺寸。</summary>
public readonly record struct PixelSize(double Width, double Height)
{
    public bool IsEmpty => Width <= 0.0 || Height <= 0.0;
}

/// <summary>
/// 平台无关的物理像素矩形，锚定显示器工作区 <c>rcWork</c> 而非 <c>rcMonitor</c>，
/// 避免与任务栏或自动隐藏任务栏重叠（ADR-0002）。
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

    /// <summary>判断两个矩形是否存在面积大于零的重叠区域（空矩形恒为不重叠）。</summary>
    public bool IntersectsWith(PixelRect other)
        => !IsEmpty
            && !other.IsEmpty
            && Left < other.Right
            && other.Left < Right
            && Top < other.Bottom
            && other.Top < Bottom;
}

/// <summary>工作区几何纯函数：以物理像素执行边界钳制与默认落点计算。</summary>
public static class WorkAreaGeometry
{
    /// <summary>将窗口左上角钳制到工作区内；窗口大于工作区时退化为贴左上边界。</summary>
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

    /// <summary>计算自由态默认落点（工作区右下角，ADR-0002）。</summary>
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

    /// <summary>计算贴合工作区顶边的水平居中落点（ADR-0006）。</summary>
    public static PixelPoint TopCenter(PixelSize windowSize, PixelRect workArea)
        => ClampToWorkArea(new PixelPoint(workArea.CenterX - (windowSize.Width / 2.0), workArea.Top), windowSize, workArea);

    private static double ClampAxis(double value, double extent, double areaStart, double areaEnd)
    {
        double maxStart = areaEnd - extent;

        // 窗口超出工作区跨度时 maxStart < areaStart，直接贴起点避免 Math.Clamp 抛异常。
        return maxStart < areaStart ? areaStart : Math.Clamp(value, areaStart, maxStart);
    }
}

/// <summary>将视图画布局部 DIP 轮廓换算为屏幕物理像素矩形的纯函数（ADR-0002、ADR-0003）。</summary>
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
