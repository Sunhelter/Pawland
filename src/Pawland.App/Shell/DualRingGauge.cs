using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Pawland.App.Shell;

/// <summary>
/// 双层运动圆环：外环表示 5 小时 / 滚动窗口，内环表示每周窗口（ADR-0007）。
/// </summary>
/// <remarks>
/// <para>用 <see cref="DrawingContext"/> 画两段圆弧而不是堆进度条，卡片高度才能压在 440px 以内。
/// 数值变化用有限时长的 <see cref="DoubleAnimation"/> 驱动，动画结束后不再有帧回调，
/// 符合 AGENTS.md「静止零功耗」。</para>
/// <para>内环颜色按剩余比例走绿 / 琥珀 / 红语义色，外环由调用方传入系统强调色画刷。</para>
/// </remarks>
internal sealed class DualRingGauge : FrameworkElement
{
    /// <summary>刻度动画时长。</summary>
    private static readonly Duration AnimationDuration = new(TimeSpan.FromMilliseconds(420));

    /// <summary>低于该剩余比例视为告急（红）。</summary>
    private const double CriticalThreshold = 20.0;

    /// <summary>低于该剩余比例视为注意（琥珀）。</summary>
    private const double CautionThreshold = 50.0;

    /// <summary>两环之间的间距（与线宽同量级，保证视觉可分）。</summary>
    private const double RingGapRatio = 0.55;

    /// <summary>外环剩余百分比（0 到 100）。</summary>
    public static readonly DependencyProperty OuterPercentProperty = DependencyProperty.Register(
        nameof(OuterPercent),
        typeof(double),
        typeof(DualRingGauge),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender, OnOuterPercentChanged));

    /// <summary>内环剩余百分比（0 到 100）。</summary>
    public static readonly DependencyProperty InnerPercentProperty = DependencyProperty.Register(
        nameof(InnerPercent),
        typeof(double),
        typeof(DualRingGauge),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender, OnInnerPercentChanged));

    /// <summary>是否绘制外环。</summary>
    public static readonly DependencyProperty HasOuterProperty = DependencyProperty.Register(
        nameof(HasOuter),
        typeof(bool),
        typeof(DualRingGauge),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>是否绘制内环。</summary>
    public static readonly DependencyProperty HasInnerProperty = DependencyProperty.Register(
        nameof(HasInner),
        typeof(bool),
        typeof(DualRingGauge),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>环的线宽（DIP）。</summary>
    public static readonly DependencyProperty RingThicknessProperty = DependencyProperty.Register(
        nameof(RingThickness),
        typeof(double),
        typeof(DualRingGauge),
        new FrameworkPropertyMetadata(5.0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>外环画刷，默认继承系统强调色。</summary>
    public static readonly DependencyProperty OuterBrushProperty = DependencyProperty.Register(
        nameof(OuterBrush),
        typeof(Brush),
        typeof(DualRingGauge),
        new FrameworkPropertyMetadata(Brushes.DodgerBlue, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>轨道画刷。</summary>
    public static readonly DependencyProperty TrackBrushProperty = DependencyProperty.Register(
        nameof(TrackBrush),
        typeof(Brush),
        typeof(DualRingGauge),
        new FrameworkPropertyMetadata(
            new SolidColorBrush(Color.FromArgb(46, 128, 128, 128)),
            FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>动画中的外环数值；<see cref="OnRender"/> 只读它。</summary>
    private static readonly DependencyProperty OuterDisplayProperty = DependencyProperty.Register(
        nameof(OuterDisplay),
        typeof(double),
        typeof(DualRingGauge),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>动画中的内环数值。</summary>
    private static readonly DependencyProperty InnerDisplayProperty = DependencyProperty.Register(
        nameof(InnerDisplay),
        typeof(double),
        typeof(DualRingGauge),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>绿 / 琥珀 / 红语义色，深浅色主题下都保持可读。</summary>
    private static readonly Brush SuccessBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x10, 0x89, 0x3E)));

    private static readonly Brush CautionBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xC1, 0x8A, 0x00)));

    private static readonly Brush CriticalBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xC4, 0x2B, 0x1C)));

    /// <summary>外环剩余百分比（0 到 100）。</summary>
    public double OuterPercent
    {
        get => (double)GetValue(OuterPercentProperty);
        set => SetValue(OuterPercentProperty, value);
    }

    /// <summary>内环剩余百分比（0 到 100）。</summary>
    public double InnerPercent
    {
        get => (double)GetValue(InnerPercentProperty);
        set => SetValue(InnerPercentProperty, value);
    }

    /// <summary>是否绘制外环。</summary>
    public bool HasOuter
    {
        get => (bool)GetValue(HasOuterProperty);
        set => SetValue(HasOuterProperty, value);
    }

    /// <summary>是否绘制内环。</summary>
    public bool HasInner
    {
        get => (bool)GetValue(HasInnerProperty);
        set => SetValue(HasInnerProperty, value);
    }

    /// <summary>环的线宽（DIP）。</summary>
    public double RingThickness
    {
        get => (double)GetValue(RingThicknessProperty);
        set => SetValue(RingThicknessProperty, value);
    }

    /// <summary>外环画刷。</summary>
    public Brush OuterBrush
    {
        get => (Brush)GetValue(OuterBrushProperty);
        set => SetValue(OuterBrushProperty, value);
    }

    /// <summary>轨道画刷。</summary>
    public Brush TrackBrush
    {
        get => (Brush)GetValue(TrackBrushProperty);
        set => SetValue(TrackBrushProperty, value);
    }

    private double OuterDisplay
    {
        get => (double)GetValue(OuterDisplayProperty);
        set => SetValue(OuterDisplayProperty, value);
    }

    private double InnerDisplay
    {
        get => (double)GetValue(InnerDisplayProperty);
        set => SetValue(InnerDisplayProperty, value);
    }

    /// <inheritdoc />
    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);

        double size = Math.Min(ActualWidth, ActualHeight);
        double thickness = Math.Clamp(RingThickness, 1.0, size / 6.0);
        double outerRadius = (size - thickness) / 2.0;

        if (outerRadius <= 0.0)
        {
            return;
        }

        var center = new Point(ActualWidth / 2.0, ActualHeight / 2.0);
        var trackPen = new Pen(TrackBrush, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        FreezeIfPossible(trackPen);

        if (HasOuter)
        {
            drawingContext.DrawEllipse(null, trackPen, center, outerRadius, outerRadius);
            DrawArc(drawingContext, center, outerRadius, OuterDisplay, OuterBrush, thickness);
        }

        double innerRadius = outerRadius - thickness - (thickness * RingGapRatio);
        if (!HasInner || innerRadius <= 0.0)
        {
            return;
        }

        drawingContext.DrawEllipse(null, trackPen, center, innerRadius, innerRadius);
        DrawArc(drawingContext, center, innerRadius, InnerDisplay, ToneBrush(InnerPercent), thickness * 0.85);
    }

    /// <summary>按剩余比例取语义色。</summary>
    /// <param name="percent">剩余百分比。</param>
    /// <returns>绿 / 琥珀 / 红三档语义色。</returns>
    internal static Brush ToneBrush(double percent) => percent switch
    {
        < CriticalThreshold => CriticalBrush,
        < CautionThreshold => CautionBrush,
        _ => SuccessBrush,
    };

    /// <summary>从 12 点方向顺时针画一段圆弧。</summary>
    /// <param name="drawingContext">绘制上下文。</param>
    /// <param name="center">圆心。</param>
    /// <param name="radius">半径。</param>
    /// <param name="percent">剩余百分比，0 到 100。</param>
    /// <param name="brush">圆弧颜色。</param>
    /// <param name="thickness">线宽。</param>
    private static void DrawArc(
        DrawingContext drawingContext,
        Point center,
        double radius,
        double percent,
        Brush brush,
        double thickness)
    {
        double clamped = Math.Clamp(double.IsFinite(percent) ? percent : 0.0, 0.0, 100.0);
        if (clamped <= 0.01)
        {
            return;
        }

        var pen = new Pen(brush, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        FreezeIfPossible(pen);

        if (clamped >= 99.99)
        {
            drawingContext.DrawEllipse(null, pen, center, radius, radius);
            return;
        }

        double sweep = clamped / 100.0 * 360.0;
        Point start = PointOnCircle(center, radius, -90.0);
        Point end = PointOnCircle(center, radius, -90.0 + sweep);

        var geometry = new StreamGeometry();
        using (StreamGeometryContext context = geometry.Open())
        {
            context.BeginFigure(start, isFilled: false, isClosed: false);
            context.ArcTo(
                end,
                new Size(radius, radius),
                rotationAngle: 0.0,
                isLargeArc: sweep > 180.0,
                SweepDirection.Clockwise,
                isStroked: true,
                isSmoothJoin: false);
        }

        geometry.Freeze();
        drawingContext.DrawGeometry(null, pen, geometry);
    }

    /// <summary>取圆上某个角度（0 度为 3 点方向、顺时针增大）上的点。</summary>
    /// <param name="center">圆心。</param>
    /// <param name="radius">半径。</param>
    /// <param name="degrees">角度。</param>
    private static Point PointOnCircle(Point center, double radius, double degrees)
    {
        double radians = degrees * Math.PI / 180.0;
        return new Point(center.X + (radius * Math.Cos(radians)), center.Y + (radius * Math.Sin(radians)));
    }

    /// <summary>
    /// 能冻结就冻结：外环画刷来自主题动态资源，可能带有动画或数据绑定而无法冻结，
    /// 直接 <see cref="Freezable.Freeze()"/> 会抛 <see cref="InvalidOperationException"/> 把整次渲染打断。
    /// </summary>
    /// <param name="freezable">待尝试冻结的画笔或画刷。</param>
    private static void FreezeIfPossible(Freezable freezable)
    {
        if (freezable.CanFreeze)
        {
            freezable.Freeze();
        }
    }

    private static SolidColorBrush Freeze(SolidColorBrush brush)
    {
        brush.Freeze();
        return brush;
    }

    private static void OnOuterPercentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var gauge = (DualRingGauge)d;
        gauge.Animate(OuterDisplayProperty, (double)e.NewValue);
    }

    private static void OnInnerPercentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var gauge = (DualRingGauge)d;
        gauge.Animate(InnerDisplayProperty, (double)e.NewValue);
    }

    /// <summary>把显示值动画到目标值；未加载时直接落到目标，避免首次出现时从 0 扫一遍。</summary>
    /// <param name="property">要动画的显示值属性。</param>
    /// <param name="target">目标百分比。</param>
    private void Animate(DependencyProperty property, double target)
    {
        double clamped = Math.Clamp(double.IsFinite(target) ? target : 0.0, 0.0, 100.0);

        if (!IsLoaded)
        {
            SetValue(property, clamped);
            return;
        }

        // 从当前显示值续接：先固化动画结果，再从它出发，避免每次刷新都从 0 重新扫一遍。
        double current = (double)GetValue(property);
        BeginAnimation(property, null);
        SetValue(property, current);

        var animation = new DoubleAnimation(current, clamped, AnimationDuration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };

        BeginAnimation(property, animation);
    }
}
