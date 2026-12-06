using System.Windows;
using System.Windows.Interop;
using Pawland.Core.Capsules;
using Pawland.Core.Forms;
using Pawland.Native.Windowing;

namespace Pawland.App.Shell;

/// <summary>
/// 灵动岛悬浮胶囊态：固定 36px 高度、原生 Acrylic、非激活置顶（ADR-0006）。
/// </summary>
/// <remarks>
/// 只负责显示与把指针事件转成屏幕坐标上报，拖拽、停靠与展开判定都在
/// <see cref="AppShellController"/> 里，避免窗口互相引用。
/// </remarks>
internal sealed partial class IslandCapsuleWindow : Window, IIslandCapsuleHost
{
    private readonly CapsulePointerBridge _pointer;

    /// <summary>初始化悬浮胶囊态宿主窗口并绑定指针事件。</summary>
    public IslandCapsuleWindow()
    {
        InitializeComponent();

        _pointer = new CapsulePointerBridge(this);
        SourceInitialized += OnSourceInitialized;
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

        // 只建句柄、不显示：SourceInitialized 会把材质、圆角与非激活样式装好，同时拿到真实 DPI。
        _ = new WindowInteropHelper(this).EnsureHandle();
    }

    /// <inheritdoc />
    public void ApplyLayout(IslandAppearance appearance, bool weatherEnabled, bool quotaEnabled)
    {
        // 外观切换由协调器决定显示哪一块窗口；这里只保证尺寸与槽位一致。
        CapsuleContent.ApplySlots(weatherEnabled, quotaEnabled);

        double width = CapsuleLayout.WidthFor(weatherEnabled, quotaEnabled);
        if (!AreClose(Width, width))
        {
            Width = width;
        }

        double height = CapsuleLayout.HeightFor(appearance);
        if (!AreClose(Height, height))
        {
            Height = height;
        }
    }

    /// <inheritdoc />
    /// <remarks>悬浮胶囊态使用系统圆角，不随停靠边改变轮廓。</remarks>
    public void ApplyDockEdge(IslandDockEdge edge) => _ = edge;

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

        // 首次 Show 才真正映射窗口，建好后再定位一次避免在旧位置闪一帧。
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

        // 跨屏后物理尺寸变了，协调器据此重新计算居中落点。
        UpdateScale();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        WindowMaterial.MakeNonActivatingToolWindow(this);
        WindowMaterial.ApplyBackdrop(this, SystemBackdropType.TransientWindow);
        UpdateScale();
    }

    private void UpdateScale()
    {
        if (Handle != IntPtr.Zero)
        {
            Scale = DpiConversion.Scale(MonitorQuery.DpiForWindow(Handle));
        }
    }

    private static bool AreClose(double left, double right) => Math.Abs(left - right) < 0.01;
}
