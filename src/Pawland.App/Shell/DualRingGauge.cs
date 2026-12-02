using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Pawland.Core.Capsules;

namespace Pawland.App.Shell;

/// <summary>
/// 双层运动圆环：外环表示 5 小时 / 滚动窗口，内环表示每周窗口（ADR-0007）。
/// </summary>
/// <remarks>
/// <para>用 <see cref="DrawingContext"/> 画两段圆弧而不是堆进度条，卡片高度才能压在 440px 以内。
/// 数值变化用有限时长的 <see cref="DoubleAnimation"/> 驱动，动画结束后不再有帧回调，
/// 符合 AGENTS.md「静止零功耗」。</para>
/// <para>两环都按<b>已用比例</b>着色：已用 &lt; 80% 绿、80%–99% 黄、≥ 100% 红，
/// 与设置页的横向进度条共用 <see cref="QuotaUsage"/> 的口径，且不跟随系统强调色。</para>
/// </remarks>
internal sealed class DualRingGauge : FrameworkElement
{
    /// <summary>刻度动画时长。</summary>
    private static readonly Duration AnimationDuration = new(TimeSpan.FromMilliseconds(420));

    /// <summary>两环之间的间距（与线宽同量级，保证视觉可分）。</summary>
    private const double RingGapRatio = 0.55;

    /// <summary>外环已用百分比（0 到 100）。</summary>
    public static readonly DependencyProperty OuterPercentProperty = DependencyProperty.Register(
        nameof(OuterPercent),
        typeof(double),
        typeof(DualRingGauge),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender, OnOuterPercentChanged));

    /// <summary>内环已用百分比（0 到 100）。</summary>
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

    /// <summary>资源字典缺失时的兜底色值（取浅色档位），只在异常路径用到。</summary>
    private static readonly Brush SuccessFallback = Freeze(new SolidColorBrush(Color.FromRgb(0x10, 0x7C, 0x10)));

    private static readonly Brush CautionFallback = Freeze(new SolidColorBrush(Color.FromRgb(0xEA, 0xB3, 0x08)));

    private static readonly Brush CriticalFallback = Freeze(new SolidColorBrush(Color.FromRgb(0xBA, 0x1A, 0x1A)));

    /// <summary>外环已用百分比（0 到 100）。</summary>
    public double OuterPercent
    {
        get => (double)GetValue(OuterPercentProperty);
        set => SetValue(OuterPercentProperty, value);
    }

    /// <summary>内环已用百分比（0 到 100）。</summary>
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

        if (HasOuter)
        {
            Brush outerBrush = ResolveFill(QuotaUsage.FromUsed(OuterPercent));
            drawingContext.DrawEllipse(null, BuildTrackPen(ResolveTrack(outerBrush), thickness), center, outerRadius, outerRadius);
            DrawArc(drawingContext, center, outerRadius, OuterDisplay, outerBrush, thickness);
        }

        double innerRadius = outerRadius - thickness - (thickness * RingGapRatio);
        if (!HasInner || innerRadius <= 0.0)
        {
            return;
        }

        Brush innerBrush = ResolveFill(QuotaUsage.FromUsed(InnerPercent));
        drawingContext.DrawEllipse(null, BuildTrackPen(ResolveTrack(innerBrush), thickness), center, innerRadius, innerRadius);
        DrawArc(drawingContext, center, innerRadius, InnerDisplay, innerBrush, thickness * 0.85);
    }

    /// <summary>按档位取填充画刷：优先取资源字典里的语义色，缺失时退到浅色档位。</summary>
    /// <param name="tone">额度档位。</param>
    /// <returns>绿 / 黄 / 红画刷。</returns>
    private Brush ResolveFill(QuotaUsageTone tone)
    {
        if (TryFindResource(QuotaTonePalette.FillBrushKey(tone)) is Brush brush)
        {
            return brush;
        }

        return tone switch
        {
            QuotaUsageTone.Caution => CautionFallback,
            QuotaUsageTone.Critical => CriticalFallback,
            _ => SuccessFallback,
        };
    }

    /// <summary>轨道取填充色的低透明度版本，视觉上与设计稿的 18%–22% 描边一致。</summary>
    /// <param name="fill">该环的填充画刷。</param>
    /// <returns>同色系的浅色轨道画刷。</returns>
    private static Brush ResolveTrack(Brush fill)
    {
        if (fill is SolidColorBrush solid)
        {
            var track = new SolidColorBrush(Color.FromArgb(46, solid.Color.R, solid.Color.G, solid.Color.B));
            track.Freeze();
            return track;
        }

        return fill;
    }

    private static Pen BuildTrackPen(Brush brush, double thickness)
    {
        var pen = new Pen(brush, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        FreezeIfPossible(pen);
        return pen;
    }

    /// <summary>从 12 点方向顺时针画一段圆弧。</summary>
    /// <param name="drawingContext">绘制上下文。</param>
    /// <param name="center">圆心。</param>
    /// <param name="radius">半径。</param>
    /// <param name="percent">已用百分比，0 到 100。</param>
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
