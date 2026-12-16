using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Pawland.Core.Capsules;
using Pawland.Core.Forms;
using Pawland.Native.Windowing;

namespace Pawland.App.Shell;

/// <summary>
/// 刘海附着态窗口
/// </summary>
internal sealed partial class IslandNotchWindow : Window, IIslandCapsuleHost
{
    private const double FadedOpacity = 0.28;
    private static readonly Duration FadeDuration = new(TimeSpan.FromMilliseconds(120));

    private readonly CapsulePointerBridge _pointer;
    private IslandDockEdge _dockEdge = IslandDockEdge.Top;
    private bool _passThrough;
    private bool _faded;

    public IslandNotchWindow()
    {
        InitializeComponent();

        _pointer = new CapsulePointerBridge(this);
        SourceInitialized += OnSourceInitialized;
        SizeChanged += (_, _) => RebuildSurface();
    }

    public event EventHandler<ShellPointerEventArgs>? PointerPressed
    {
        add => _pointer.Pressed += value;
        remove => _pointer.Pressed -= value;
    }

    public event EventHandler<ShellPointerEventArgs>? PointerMoved
    {
        add => _pointer.Moved += value;
        remove => _pointer.Moved -= value;
    }

    public event EventHandler<ShellPointerEventArgs>? PointerReleased
    {
        add => _pointer.Released += value;
        remove => _pointer.Released -= value;
    }

    public event EventHandler? PointerEntered
    {
        add => _pointer.Entered += value;
        remove => _pointer.Entered -= value;
    }

    public event EventHandler? PointerLeft
    {
        add => _pointer.Left += value;
        remove => _pointer.Left -= value;
    }

    public new event EventHandler? DpiChanged;

    public event EventHandler? TopMostLost;

    public IntPtr Handle => new WindowInteropHelper(this).Handle;

    public double Scale { get; private set; } = 1.0;

    public PixelSize PhysicalSize => new(Width * Scale, Height * Scale);

    // 只建句柄不显示。
    public void EnsureHandleCreated()
    {
        if (Handle != IntPtr.Zero)
        {
            return;
        }

        _ = new WindowInteropHelper(this).EnsureHandle();
    }

    public void ApplyLayout(
        bool weatherEnabled,
        bool quotaEnabled,
        AiQuotaCapsuleDisplayMode displayMode,
        AiQuotaDisplayStyle displayStyle,
        int ringCount,
        int balanceCount)
    {
        const IslandAppearance appearance = IslandAppearance.NotchAttached;

        CapsuleContent.ApplySlots(weatherEnabled, quotaEnabled, appearance, displayMode, displayStyle, ringCount, balanceCount);

        bool resized = false;
        double width = CapsuleLayout.WidthFor(appearance, weatherEnabled, quotaEnabled, displayMode, ringCount, balanceCount, displayStyle);
        if (Math.Abs(Width - width) >= 0.01)
        {
            Width = width;
            resized = true;
        }

        double height = CapsuleLayout.HeightFor(appearance);
        if (Math.Abs(Height - height) >= 0.01)
        {
            Height = height;
            resized = true;
        }

        if (!resized)
        {
            RebuildSurface();
        }
    }

    public void ApplyDockEdge(IslandDockEdge edge)
    {
        if (_dockEdge == edge)
        {
            return;
        }

        _dockEdge = edge;
        RebuildSurface();
    }

    public void UpdateContent(WeatherSnapshot? weather, AiQuotaSnapshot? aiQuota, IReadOnlyList<QuotaSlotEntry> entries)
        => CapsuleContent.UpdateContent(weather, aiQuota, entries);

    public void ShowAt(PixelPoint position)
    {
        MoveTo(position);

        if (!IsVisible)
        {
            Show();
        }

        // 再定位一次避免闪帧，并恢复置顶 Z 序。
        MoveTo(position);
        EnsureTopMost();
    }

    public void MoveTo(PixelPoint position)
    {
        if (Handle != IntPtr.Zero)
        {
            WindowHost.TryMoveTo(Handle, position);
        }
    }

    public void EnsureTopMost()
    {
        if (Handle != IntPtr.Zero)
        {
            WindowHost.TrySetTopMost(Handle, topMost: true);
        }
    }

    public void SetPassThroughVisual(bool passThrough, bool faded)
    {
        if (_passThrough != passThrough)
        {
            _passThrough = passThrough;
            if (Handle != IntPtr.Zero)
            {
                WindowHost.TrySetClickThrough(Handle, passThrough);
            }
        }

        if (_faded != faded)
        {
            _faded = faded;
            AnimateFade(faded);
        }
    }

    public void CancelPointerDrag() => _pointer.CancelDrag();

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);

        // 跨屏后物理尺寸与矢量轮廓变化。
        UpdateScale();
        RebuildSurface();
        DpiChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        // 分层窗口与原生 Acrylic 互斥。
        WindowMaterial.MakeNonActivatingToolWindow(this);
        WindowMaterial.ObserveTopMostLoss(this, () => TopMostLost?.Invoke(this, EventArgs.Empty));
        if (_passThrough)
        {
            WindowHost.TrySetClickThrough(Handle, enabled: true);
        }

        UpdateScale();
        RebuildSurface();
    }

    private void AnimateFade(bool faded)
    {
        var animation = new DoubleAnimation(faded ? FadedOpacity : 1.0, FadeDuration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        RootGrid.BeginAnimation(OpacityProperty, animation);
    }

    // 按尺寸与停靠边重建填充与描边两条轮廓。
    private void RebuildSurface()
    {
        if (ActualWidth <= 0.0 || ActualHeight <= 0.0)
        {
            return;
        }

        SurfacePath.Data = NotchGeometry.CreateFill(ActualWidth, ActualHeight, _dockEdge);
        OutlinePath.Data = NotchGeometry.CreateOutline(ActualWidth, ActualHeight, _dockEdge);
    }

    private void UpdateScale()
    {
        if (Handle != IntPtr.Zero)
        {
            Scale = DpiConversion.Scale(MonitorQuery.DpiForWindow(Handle));
        }
    }
}

/// <summary>
/// 刘海轮廓
/// </summary>
internal static class NotchGeometry
{
    // 外轮廓圆角半径。
    private const double CornerRadius = 8.0;

    // 反向圆角半径，两侧各占 8 px。
    private const double FlareRadius = 8.0;

    // 圆弧采样步数：8 px 半径下每段弦的偏差不足 0.03 px。
    private const int ArcSteps = 12;

    /// <summary>
    /// 生成闭合填充轮廓
    /// </summary>
    public static Geometry CreateFill(double width, double height, IslandDockEdge edge)
        => Build(width, height, edge, closed: true);

    /// <summary>
    /// 生成仅含非贴边外轮廓的描边路径
    /// </summary>
    public static Geometry CreateOutline(double width, double height, IslandDockEdge edge)
        => Build(width, height, edge, closed: false);

    private static Geometry Build(double width, double height, IslandDockEdge edge, bool closed)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 1.0 || height <= 1.0)
        {
            return Geometry.Empty;
        }

        bool horizontal = edge is IslandDockEdge.Top or IslandDockEdge.Bottom;
        double localWidth = horizontal ? width : height;
        double localHeight = horizontal ? height : width;

        double cr = Math.Min(CornerRadius, Math.Min(localWidth, localHeight) / 2.0);
        double fr = Math.Min(FlareRadius, Math.Min(localWidth / 2.0, localHeight / 2.0));

        var local = new List<Point>(96);

        // 贴边一侧从翼部外梢起笔：外凹弧的圆心落在贴边线上的角点，
        // 弧线因此同时与屏幕边缘和侧面相切，两侧由此平滑张成翼部。
        local.Add(new Point(0.0, 0.0));
        AppendArc(local, 0.0, fr, fr, 270.0, 360.0);

        // 主体左侧竖边，收到底部的常规圆角。
        local.Add(new Point(fr, localHeight - cr));
        AppendArc(local, fr + cr, localHeight - cr, cr, 180.0, 90.0);

        // 底边与右侧常规圆角。
        local.Add(new Point(localWidth - fr - cr, localHeight));
        AppendArc(local, localWidth - fr - cr, localHeight - cr, cr, 90.0, 0.0);

        // 主体右侧竖边，再沿右外凹弧回到贴边线。
        local.Add(new Point(localWidth - fr, fr));
        AppendArc(local, localWidth, fr, fr, 180.0, 270.0);

        var geometry = new StreamGeometry();
        using (StreamGeometryContext context = geometry.Open())
        {
            context.BeginFigure(Map(local[0], width, height, edge), isFilled: closed, isClosed: closed);

            var rest = new Point[local.Count - 1];
            for (int index = 1; index < local.Count; index++)
            {
                rest[index - 1] = Map(local[index], width, height, edge);
            }

            context.PolyLineTo(rest, isStroked: true, isSmoothJoin: true);
        }

        geometry.Freeze();
        return geometry;
    }

    // 映射到实际停靠边。
    private static Point Map(Point point, double width, double height, IslandDockEdge edge) => edge switch
    {
        // 局部宽度等于窗口高度，局部 u 沿左边缘向下。
        IslandDockEdge.Left => new Point(point.Y, point.X),
        IslandDockEdge.Right => new Point(width - point.Y, point.X),
        IslandDockEdge.Bottom => new Point(width - point.X, height - point.Y),
        _ => point,
    };

    // 采样圆弧，不重复起点。
    // 角度 0 度为 3 点方向、顺时针增大。
    private static void AppendArc(
        List<Point> points,
        double centerX,
        double centerY,
        double radius,
        double startDegrees,
        double endDegrees)
    {
        for (int step = 1; step <= ArcSteps; step++)
        {
            double degrees = startDegrees + ((endDegrees - startDegrees) * step / ArcSteps);
            double radians = degrees * Math.PI / 180.0;

            points.Add(new Point(
                centerX + (radius * Math.Cos(radians)),
                centerY + (radius * Math.Sin(radians))));
        }
    }
}
