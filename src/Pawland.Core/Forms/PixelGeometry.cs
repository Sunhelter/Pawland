namespace Pawland.Core.Forms;

/// <summary>平台无关的物理像素坐标点，原点为主显示器左上角（ADR-0002：坐标一律用物理像素）。</summary>
/// <param name="X">水平坐标。</param>
/// <param name="Y">垂直坐标，向下为正。</param>
public readonly record struct PixelPoint(double X, double Y);

/// <summary>平台无关的物理像素尺寸。</summary>
/// <param name="Width">宽度。</param>
/// <param name="Height">高度。</param>
public readonly record struct PixelSize(double Width, double Height)
{
    /// <summary>宽或高不为正。</summary>
    public bool IsEmpty => Width <= 0.0 || Height <= 0.0;
}

/// <summary>
/// 平台无关的物理像素矩形，锚定显示器工作区 <c>rcWork</c> 而非 <c>rcMonitor</c>，
/// 以免小猫压到任务栏或被自动隐藏的任务栏顶开（ADR-0002）。
/// </summary>
/// <param name="Left">左边界。</param>
/// <param name="Top">上边界。</param>
/// <param name="Width">宽度。</param>
/// <param name="Height">高度。</param>
public readonly record struct PixelRect(double Left, double Top, double Width, double Height)
{
    /// <summary>空矩形。</summary>
    public static PixelRect Empty => default;

    /// <summary>右边界（不含）。</summary>
    public double Right => Left + Width;

    /// <summary>下边界（不含）。</summary>
    public double Bottom => Top + Height;

    /// <summary>水平中轴，用于顶边吸附时的居中计算。</summary>
    public double CenterX => Left + (Width / 2.0);

    /// <summary>宽或高不为正。</summary>
    public bool IsEmpty => Width <= 0.0 || Height <= 0.0;

    /// <summary>尺寸部分。</summary>
    public PixelSize Size => new(Width, Height);

    /// <summary>左上角坐标。</summary>
    public PixelPoint TopLeft => new(Left, Top);
}
