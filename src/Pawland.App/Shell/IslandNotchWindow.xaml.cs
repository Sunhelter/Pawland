using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Pawland.Core.Capsules;
using Pawland.Core.Forms;
using Pawland.Native.Windowing;

namespace Pawland.App.Shell;

/// <summary>
/// 刘海附着态窗口
/// </summary>
internal sealed partial class IslandNotchWindow : Window, IIslandCapsuleHost
{
    private readonly CapsulePointerBridge _pointer;
    private IslandDockEdge _dockEdge = IslandDockEdge.Top;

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

    public void ApplyLayout(IslandAppearance appearance, bool weatherEnabled, bool quotaEnabled)
    {
        CapsuleContent.ApplySlots(weatherEnabled, quotaEnabled);

        double width = CapsuleLayout.WidthFor(weatherEnabled, quotaEnabled);
        if (Math.Abs(Width - width) >= 0.01)
        {
            Width = width;
        }

        double height = CapsuleLayout.HeightFor(appearance);
        if (Math.Abs(Height - height) >= 0.01)
        {
            Height = height;
        }

        RebuildSurface();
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

    public void UpdateContent(WeatherSnapshot? weather, AiQuotaSnapshot? aiQuota)
        => CapsuleContent.UpdateContent(weather, aiQuota);

    public void ShowAt(PixelPoint position)
    {
        MoveTo(position);

        if (!IsVisible)
        {
            Show();
        }

        // 再定位一次避免闪帧。
        MoveTo(position);
    }

    public void MoveTo(PixelPoint position)
    {
        if (Handle != IntPtr.Zero)
        {
            WindowHost.TryMoveTo(Handle, position);
        }
    }

    public void SetGhost(bool isGhost) => CapsuleContent.SetGhost(isGhost);

    public void EndDragStateSilently() => _pointer.EndDragSilently();

    public void CancelPointerDrag() => _pointer.CancelDrag();

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);

        // 跨屏后物理尺寸变化。
        UpdateScale();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        // 分层窗口与原生 Acrylic 互斥。
        WindowMaterial.MakeNonActivatingToolWindow(this);
        UpdateScale();
        EnsureSurfaceBrush();
        RebuildSurface();
    }

    // 按尺寸与停靠边重建轮廓。
    private void RebuildSurface()
    {
        if (ActualWidth <= 0.0 || ActualHeight <= 0.0)
        {
            return;
        }

        SurfacePath.Data = NotchGeometry.Create(ActualWidth, ActualHeight, _dockEdge);
    }

    // 优先取系统中性色，不硬编码色值。
    private void EnsureSurfaceBrush()
    {
        if (SurfacePath.Fill is not null)
        {
            return;
        }

        if (TryFindResource("CardBackgroundFillColorDefaultBrush") is Brush fallback)
        {
            SurfacePath.Fill = fallback;
        }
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
    // 常规圆角半径。
    private const double CornerRadius = 8.0;

    // 反向圆角半径，向两侧各延伸 14px。
    private const double FlareRadius = 14.0;

    // 圆弧采样步数。
    private const int ArcSteps = 10;

    // 反向圆角用折线采样画 Path。
    public static Geometry Create(double width, double height, IslandDockEdge edge)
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

        var local = new List<Point>(64);

        // 贴边一侧平齐，两端反向圆角从屏幕边缘收进侧面。
        local.Add(new Point(0.0, 0.0));
        AppendArc(local, fr, 0.0, fr, 180.0, 90.0);

        // 主体左侧竖边，收到底部的常规圆角。
        local.Add(new Point(fr, localHeight - cr));
        AppendArc(local, fr + cr, localHeight - cr, cr, 180.0, 90.0);

        // 底边与右侧常规圆角。
        local.Add(new Point(localWidth - fr - cr, localHeight));
        AppendArc(local, localWidth - fr - cr, localHeight - cr, cr, 90.0, 0.0);

        // 主体右侧竖边，再沿右上反向圆角回到贴边线右端。
        local.Add(new Point(localWidth - fr, fr));
        AppendArc(local, localWidth - fr, 0.0, fr, 90.0, 0.0);

        var geometry = new StreamGeometry();
        using (StreamGeometryContext context = geometry.Open())
        {
            context.BeginFigure(Map(local[0], width, height, edge), isFilled: true, isClosed: true);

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
