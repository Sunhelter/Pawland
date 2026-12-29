using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Pawland.Core.Capsules;

namespace Pawland.App.Shell;

/// <summary>
/// 双环额度圆环
/// </summary>
internal sealed class DualRingGauge : FrameworkElement
{
    private static readonly Duration AnimationDuration = new(TimeSpan.FromMilliseconds(420));

    // 两环间距，与线宽同量级。
    private const double RingGapRatio = 0.55;

    private const string PaceTickBrushKey = "QuotaPaceTickBrush";

    public static readonly DependencyProperty OuterPercentProperty = Register(
        nameof(OuterPercent),
        0.0,
        OnOuterPercentChanged);

    public static readonly DependencyProperty InnerPercentProperty = Register(
        nameof(InnerPercent),
        0.0,
        OnInnerPercentChanged);

    public static readonly DependencyProperty HasOuterProperty = Register(nameof(HasOuter), true);

    public static readonly DependencyProperty HasInnerProperty = Register(nameof(HasInner), true);

    public static readonly DependencyProperty RingThicknessProperty = Register(nameof(RingThickness), 5.0);

    // 周期已流逝比例，空值表示缺少重置时刻而不绘制刻度。
    public static readonly DependencyProperty OuterPacePercentProperty = DependencyProperty.Register(
        nameof(OuterPacePercent),
        typeof(double?),
        typeof(DualRingGauge),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty InnerPacePercentProperty = DependencyProperty.Register(
        nameof(InnerPacePercent),
        typeof(double?),
        typeof(DualRingGauge),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty OuterColorRoleProperty = DependencyProperty.Register(
        nameof(OuterColorRole),
        typeof(QuotaRingColorRole),
        typeof(DualRingGauge),
        new FrameworkPropertyMetadata(QuotaRingColorRole.Semantic, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty InnerColorRoleProperty = DependencyProperty.Register(
        nameof(InnerColorRole),
        typeof(QuotaRingColorRole),
        typeof(DualRingGauge),
        new FrameworkPropertyMetadata(QuotaRingColorRole.Semantic, FrameworkPropertyMetadataOptions.AffectsRender));

    // OnRender 只读动画中的数值。
    private static readonly DependencyProperty OuterDisplayProperty = RegisterDouble(nameof(OuterDisplay));

    private static readonly DependencyProperty InnerDisplayProperty = RegisterDouble(nameof(InnerDisplay));

    // 资源缺失时的回退色。
    private static readonly Brush SuccessFallback = Freeze(new SolidColorBrush(Color.FromRgb(0x10, 0x7C, 0x10)));

    private static readonly Brush CautionFallback = Freeze(new SolidColorBrush(Color.FromRgb(0xEA, 0xB3, 0x08)));

    private static readonly Brush CriticalFallback = Freeze(new SolidColorBrush(Color.FromRgb(0xBA, 0x1A, 0x1A)));

    private static readonly Brush InfoFallback = Freeze(new SolidColorBrush(Color.FromRgb(0x00, 0x67, 0xC0)));

    private static readonly Brush PaceTickFallback = Freeze(new SolidColorBrush(Color.FromArgb(0x8C, 0x80, 0x80, 0x80)));

    public double OuterPercent
    {
        get => (double)GetValue(OuterPercentProperty);
        set => SetValue(OuterPercentProperty, value);
    }

    public double InnerPercent
    {
        get => (double)GetValue(InnerPercentProperty);
        set => SetValue(InnerPercentProperty, value);
    }

    public bool HasOuter
    {
        get => (bool)GetValue(HasOuterProperty);
        set => SetValue(HasOuterProperty, value);
    }

    public bool HasInner
    {
        get => (bool)GetValue(HasInnerProperty);
        set => SetValue(HasInnerProperty, value);
    }

    public double RingThickness
    {
        get => (double)GetValue(RingThicknessProperty);
        set => SetValue(RingThicknessProperty, value);
    }

    public double? OuterPacePercent
    {
        get => (double?)GetValue(OuterPacePercentProperty);
        set => SetValue(OuterPacePercentProperty, value);
    }

    public double? InnerPacePercent
    {
        get => (double?)GetValue(InnerPacePercentProperty);
        set => SetValue(InnerPacePercentProperty, value);
    }

    public QuotaRingColorRole OuterColorRole
    {
        get => (QuotaRingColorRole)GetValue(OuterColorRoleProperty);
        set => SetValue(OuterColorRoleProperty, value);
    }

    public QuotaRingColorRole InnerColorRole
    {
        get => (QuotaRingColorRole)GetValue(InnerColorRoleProperty);
        set => SetValue(InnerColorRoleProperty, value);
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

    // 画圆弧而非进度条，控制卡片高度。
    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);

        double size = Math.Min(ActualWidth, ActualHeight);
        if (!double.IsFinite(size) || size < 6.0)
        {
            return;
        }

        double requestedThickness = double.IsFinite(RingThickness) ? RingThickness : 2.6;
        double thickness = Math.Clamp(requestedThickness, 1.0, size / 6.0);
        double outerRadius = (size - thickness) / 2.0;

        if (outerRadius <= 0.0)
        {
            return;
        }

        var center = new Point(ActualWidth / 2.0, ActualHeight / 2.0);

        if (HasOuter)
        {
            Brush outerBrush = ResolveRoleBrush(OuterColorRole, OuterPercent);
            drawingContext.DrawEllipse(null, RoundPen(ResolveTrack(outerBrush), thickness), center, outerRadius, outerRadius);
            DrawArc(drawingContext, center, outerRadius, OuterDisplay, outerBrush, thickness);
            DrawPaceTick(drawingContext, center, outerRadius, OuterPacePercent, thickness);
        }

        double innerRadius = outerRadius - thickness - (thickness * RingGapRatio);
        if (!HasInner || innerRadius <= 0.0)
        {
            return;
        }

        double innerThickness = thickness * 0.85;
        Brush innerBrush = ResolveRoleBrush(InnerColorRole, InnerPercent);
        drawingContext.DrawEllipse(null, RoundPen(ResolveTrack(innerBrush), innerThickness), center, innerRadius, innerRadius);
        DrawArc(drawingContext, center, innerRadius, InnerDisplay, innerBrush, innerThickness);
        DrawPaceTick(drawingContext, center, innerRadius, InnerPacePercent, innerThickness);
    }

    // 按着色角色动态查资源，保证深浅色切换时即时重绘。
    private Brush ResolveRoleBrush(QuotaRingColorRole role, double percent) => role switch
    {
        QuotaRingColorRole.Caution => TryFindResource(QuotaTonePalette.FillBrushKey(QuotaUsageTone.Caution)) is Brush caution
            ? caution
            : CautionFallback,
        QuotaRingColorRole.Info => TryFindResource(QuotaTonePalette.InfoFillBrushKey) is Brush info
            ? info
            : InfoFallback,
        _ => ResolveFill(QuotaUsage.FromUsed(percent)),
    };

    // 优先取语义色，缺失回退。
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

    // 轨道取填充色的低透明度版本。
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

    // 从 12 点方向顺时针。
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

        Pen pen = RoundPen(brush, thickness);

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

    // 时间刻度跨骑在圆环上，按周期已流逝比例定位。
    private void DrawPaceTick(
        DrawingContext drawingContext,
        Point center,
        double radius,
        double? pacePercent,
        double thickness)
    {
        if (pacePercent is not double pace || !double.IsFinite(pace))
        {
            return;
        }

        double angle = Math.Clamp(pace, 0.0, 100.0) / 100.0 * 360.0;
        double inner = Math.Max(radius - (thickness * 0.8), 0.0);
        double outer = radius + (thickness * 0.8);

        Pen pen = RoundPen(ResolvePaceTick(), Math.Max(thickness * 0.4, 1.0));
        drawingContext.DrawLine(
            pen,
            PointOnCircle(center, inner, -90.0 + angle),
            PointOnCircle(center, outer, -90.0 + angle));
    }

    private Brush ResolvePaceTick()
        => TryFindResource(PaceTickBrushKey) is Brush brush ? brush : PaceTickFallback;

    private static Pen RoundPen(Brush brush, double thickness)
    {
        var pen = new Pen(brush, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        FreezeIfPossible(pen);
        return pen;
    }

    // 0 度为 3 点方向。
    private static Point PointOnCircle(Point center, double radius, double degrees)
    {
        double radians = degrees * Math.PI / 180.0;
        return new Point(center.X + (radius * Math.Cos(radians)), center.Y + (radius * Math.Sin(radians)));
    }

    // 主题画刷可能无法冻结，Freeze 会抛异常打断渲染。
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

    private static DependencyProperty Register(
        string name,
        object defaultValue,
        PropertyChangedCallback? changed = null)
        => DependencyProperty.Register(
            name,
            defaultValue.GetType(),
            typeof(DualRingGauge),
            new FrameworkPropertyMetadata(defaultValue, FrameworkPropertyMetadataOptions.AffectsRender, changed));

    private static DependencyProperty RegisterDouble(string name)
        => Register(name, 0.0);

    private static void OnOuterPercentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((DualRingGauge)d).Animate(OuterDisplayProperty, (double)e.NewValue);

    private static void OnInnerPercentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((DualRingGauge)d).Animate(InnerDisplayProperty, (double)e.NewValue);

    // 未加载时直接落到目标。
    private void Animate(DependencyProperty property, double target)
    {
        double clamped = Math.Clamp(double.IsFinite(target) ? target : 0.0, 0.0, 100.0);

        if (!IsLoaded)
        {
            SetValue(property, clamped);
            return;
        }

        // 从当前显示值续接。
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
