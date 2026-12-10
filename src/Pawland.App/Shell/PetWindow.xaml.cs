using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Pawland.Core.Forms;
using Pawland.Native.Windowing;
using Pawland.Pet;

namespace Pawland.App.Shell;

/// <summary>
/// 小猫窗口
/// </summary>
internal sealed partial class PetWindow : Window
{
    private readonly IPetViewHost _view;
    private bool _isDragging;

    public PetWindow(IPetViewHost view)
    {
        ArgumentNullException.ThrowIfNull(view);

        _view = view;

        InitializeComponent();

        Width = view.CanvasSize.Width;
        Height = view.CanvasSize.Height;
        PetHost.Content = view.Visual;

        SourceInitialized += OnSourceInitialized;
        MouseLeftButtonDown += OnMouseLeftButtonDown;
        MouseMove += OnMouseMove;
        MouseLeftButtonUp += OnMouseLeftButtonUp;
        LostMouseCapture += OnLostMouseCapture;
    }

    public event EventHandler<ShellPointerEventArgs>? PointerPressed;

    public event EventHandler<ShellPointerEventArgs>? PointerMoved;

    public event EventHandler<ShellPointerEventArgs>? PointerReleased;

    public IntPtr Handle => new WindowInteropHelper(this).Handle;

    public PixelPoint Origin { get; private set; }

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

    public void ShowAt(PixelPoint position)
    {
        MoveTo(position);

        if (!IsVisible)
        {
            Show();
        }

        MoveTo(position);
    }

    public void MoveTo(PixelPoint position)
    {
        Origin = position;

        if (Handle != IntPtr.Zero)
        {
            WindowHost.TryMoveTo(Handle, position);
        }
    }

    public void RefreshScale()
    {
        if (Handle != IntPtr.Zero)
        {
            Scale = DpiConversion.Scale(MonitorQuery.DpiForWindow(Handle));
        }
    }

    // 接管指针捕获。
    public bool BeginPointerDrag() => _isDragging = CaptureMouse();

    public void CancelPointerDrag()
    {
        _isDragging = false;

        if (IsMouseCaptured)
        {
            ReleaseMouseCapture();
        }
    }

    // 断开视图引用，释放几何与画刷缓存。
    public void ReleaseView() => PetHost.Content = null;

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);

        RefreshScale();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        // 异形轮廓必须用分层窗口，透明像素才能穿透。
        WindowMaterial.MakeNonActivatingToolWindow(this);
        RefreshScale();

        // 轮廓外交还给下层窗口。
        if (PresentationSource.FromVisual(this) is HwndSource source)
        {
            source.AddHook(WndProc);
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WindowMessage.HitTest)
        {
            return IntPtr.Zero;
        }

        IReadOnlyList<PixelRect> outline = OutlineComposer.ToScreen(_view.GetOutlineBounds(), Origin, Scale);

        handled = true;
        return OutlineHitTest.EvaluateLParam(lParam, outline);
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (CursorQuery.TryGetPosition() is not PixelPoint pointer)
        {
            return;
        }

        _isDragging = CaptureMouse();
        PointerPressed?.Invoke(this, new ShellPointerEventArgs(pointer));
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDragging || CursorQuery.TryGetPosition() is not PixelPoint pointer)
        {
            return;
        }

        PointerMoved?.Invoke(this, new ShellPointerEventArgs(pointer));
    }

    private void OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDragging)
        {
            return;
        }

        _isDragging = false;
        ReleaseMouseCapture();

        if (CursorQuery.TryGetPosition() is PixelPoint pointer)
        {
            PointerReleased?.Invoke(this, new ShellPointerEventArgs(pointer));
        }
    }

    private void OnLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (!_isDragging)
        {
            return;
        }

        _isDragging = false;
        if (CursorQuery.TryGetPosition() is PixelPoint pointer)
        {
            PointerReleased?.Invoke(this, new ShellPointerEventArgs(pointer));
        }
    }
}
