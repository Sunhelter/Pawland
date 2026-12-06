using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Pawland.Core.Capsules;
using Pawland.Core.Forms;
using Pawland.Native.Windowing;

namespace Pawland.App.Shell;

/// <summary>
/// 灵动岛物理刘海附着态：固定 40px 高度、分层透明宿主、矢量自绘背景（ADR-0006）。
/// </summary>
/// <remarks>
/// <para>分层透明窗口与 Windows 11 原生 Acrylic 互斥，所以这里不申请 DWM 材质：
/// 背景由 <see cref="NotchGeometry"/> 生成的高不透明度轮廓完全承担，深浅色跟随主题语义资源。</para>
/// <para>指针、拖拽与停靠判定与悬浮胶囊态共用同一套桥接与协调器逻辑。</para>
/// </remarks>
internal sealed partial class IslandNotchWindow : Window, IIslandCapsuleHost
{
    private readonly CapsulePointerBridge _pointer;
    private IslandDockEdge _dockEdge = IslandDockEdge.Top;

    /// <summary>初始化物理刘海附着态宿主窗口并绑定指针事件。</summary>
    public IslandNotchWindow()
    {
        InitializeComponent();

        _pointer = new CapsulePointerBridge(this);
        SourceInitialized += OnSourceInitialized;
        SizeChanged += (_, _) => RebuildSurface();
    }

    /// <inheritdoc />
    public event EventHandler<ShellPointerEventArgs>? PointerPressed
    {
        add => _pointer.Pressed += value;
        remove => _pointer.Pressed -= value;
    }

    /// <inheritdoc />
    public event EventHandler<ShellPointerEventArgs>? PointerMoved
    {
        add => _pointer.Moved += value;
        remove => _pointer.Moved -= value;
    }

    /// <inheritdoc />
    public event EventHandler<ShellPointerEventArgs>? PointerReleased
    {
        add => _pointer.Released += value;
        remove => _pointer.Released -= value;
    }

    /// <inheritdoc />
    public event EventHandler? PointerEntered
    {
        add => _pointer.Entered += value;
        remove => _pointer.Entered -= value;
    }

    /// <inheritdoc />
    public event EventHandler? PointerLeft
    {
        add => _pointer.Left += value;
        remove => _pointer.Left -= value;
    }

    /// <inheritdoc />
    public IntPtr Handle => new WindowInteropHelper(this).Handle;

    /// <inheritdoc />
    public double Scale { get; private set; } = 1.0;

    /// <inheritdoc />
    public PixelSize PhysicalSize => new(Width * Scale, Height * Scale);

    /// <inheritdoc />
    public void EnsureHandleCreated()
    {
        if (Handle != IntPtr.Zero)
        {
            return;
        }

        _ = new WindowInteropHelper(this).EnsureHandle();
    }

    /// <inheritdoc />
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

    /// <inheritdoc />
    public void ApplyDockEdge(IslandDockEdge edge)
    {
        if (_dockEdge == edge)
        {
            return;
        }

        _dockEdge = edge;
        RebuildSurface();
    }

    /// <inheritdoc />
    public void UpdateContent(WeatherSnapshot? weather, AiQuotaSnapshot? aiQuota)
        => CapsuleContent.UpdateContent(weather, aiQuota);

    /// <inheritdoc />
    public void ShowAt(PixelPoint position)
    {
        MoveTo(position);

        if (!IsVisible)
        {
            Show();
        }

        MoveTo(position);
    }

    /// <inheritdoc />
    public void MoveTo(PixelPoint position)
    {
        if (Handle != IntPtr.Zero)
        {
            WindowHost.TryMoveTo(Handle, position);
        }
    }

    /// <inheritdoc />
    public void SetGhost(bool isGhost) => CapsuleContent.SetGhost(isGhost);

    /// <inheritdoc />
    public void EndDragStateSilently() => _pointer.EndDragSilently();

    /// <inheritdoc />
    public void CancelPointerDrag() => _pointer.CancelDrag();

    /// <inheritdoc />
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        UpdateScale();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        WindowMaterial.MakeNonActivatingToolWindow(this);
        UpdateScale();
        EnsureSurfaceBrush();
        RebuildSurface();
    }

    /// <summary>按当前尺寸与停靠边重建轮廓。</summary>
    private void RebuildSurface()
    {
        if (ActualWidth <= 0.0 || ActualHeight <= 0.0)
        {
            return;
        }

        SurfacePath.Data = NotchGeometry.Create(ActualWidth, ActualHeight, _dockEdge);
    }

    /// <summary>
    /// 实体感背景层优先取系统中性色；旧系统缺少该语义资源时退回卡片底色，
    /// 仍不硬编码深浅色值。
    /// </summary>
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
