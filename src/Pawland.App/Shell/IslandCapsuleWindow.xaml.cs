using System.Windows;
using System.Windows.Interop;
using Pawland.Core.Capsules;
using Pawland.Core.Forms;
using Pawland.Native.Windowing;

namespace Pawland.App.Shell;

/// <summary>
/// 悬浮岛窗口
/// </summary>
internal sealed partial class IslandCapsuleWindow : Window, IIslandCapsuleHost
{
    private const double FadedOpacity = 0.28;

    private readonly CapsulePointerBridge _pointer;
    private bool _passThrough;
    private bool _faded;

    public IslandCapsuleWindow()
    {
        InitializeComponent();

        _pointer = new CapsulePointerBridge(this);
        SourceInitialized += OnSourceInitialized;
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

    // 只建句柄不显示，SourceInitialized 会装好样式。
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
        const IslandAppearance appearance = IslandAppearance.FloatingIsland;

        CapsuleContent.ApplySlots(weatherEnabled, quotaEnabled, appearance, displayMode, displayStyle, ringCount, balanceCount);

        double width = CapsuleLayout.WidthFor(appearance, weatherEnabled, quotaEnabled, displayMode, ringCount, balanceCount, displayStyle);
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

    // 系统圆角，不随停靠边变化。
    public void ApplyDockEdge(IslandDockEdge edge) => _ = edge;

    public void UpdateContent(WeatherSnapshot? weather, AiQuotaSnapshot? aiQuota, IReadOnlyList<QuotaSlotEntry> entries)
        => CapsuleContent.UpdateContent(weather, aiQuota, entries);

    public void ShowAt(PixelPoint position)
    {
        MoveTo(position);

        if (!IsVisible)
        {
            Show();
        }

        // Show 后才映射，再定位一次避免闪帧，并恢复置顶 Z 序。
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
        if (_passThrough == passThrough && _faded == faded)
        {
            return;
        }

        _passThrough = passThrough;
        _faded = faded;
        ApplyPassThroughVisual();
    }

    public void CancelPointerDrag() => _pointer.CancelDrag();

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);

        // 跨屏后物理尺寸变化，同步更新比例并通知重锚。
        UpdateScale();
        DpiChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        WindowMaterial.MakeNonActivatingToolWindow(this);
        WindowMaterial.ApplyBackdrop(this, SystemBackdropType.TransientWindow);
        WindowMaterial.ObserveTopMostLoss(this, () => TopMostLost?.Invoke(this, EventArgs.Empty));
        ApplyPassThroughVisual();
        UpdateScale();
    }

    private void ApplyPassThroughVisual()
    {
        if (Handle != IntPtr.Zero)
        {
            WindowHost.TrySetLayeredVisualState(Handle, _passThrough, _faded ? FadedOpacity : 1.0);
        }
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
