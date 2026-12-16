using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Pawland.Core.Capsules;
using Pawland.Core.Forms;
using Pawland.Native.Windowing;

namespace Pawland.App.Shell;

/// <summary>
/// 收起态宿主契约
/// </summary>
internal interface IIslandCapsuleHost
{
    event EventHandler<ShellPointerEventArgs>? PointerPressed;

    event EventHandler<ShellPointerEventArgs>? PointerMoved;

    // 含捕获意外丢失。
    event EventHandler<ShellPointerEventArgs>? PointerReleased;

    event EventHandler? PointerEntered;

    event EventHandler? PointerLeft;

    event EventHandler? DpiChanged;

    event EventHandler? TopMostLost;

    IntPtr Handle { get; }

    double Scale { get; }

    double Width { get; }

    double Height { get; }

    PixelSize PhysicalSize { get; }

    // 供按 DPI 换算落点。
    void EnsureHandleCreated();

    // 不参与每帧布局。
    void ApplyLayout(
        bool weatherEnabled,
        bool quotaEnabled,
        AiQuotaCapsuleDisplayMode displayMode,
        AiQuotaDisplayStyle displayStyle,
        int ringCount,
        int balanceCount);

    void ApplyDockEdge(IslandDockEdge edge);

    void UpdateContent(WeatherSnapshot? weather, AiQuotaSnapshot? aiQuota, IReadOnlyList<QuotaSlotEntry> entries);

    void ShowAt(PixelPoint position);

    void MoveTo(PixelPoint position);

    void EnsureTopMost();

    void SetPassThroughVisual(bool passThrough, bool faded);

    void Hide();

    void CancelPointerDrag();
}

/// <summary>
/// 指针事件参数
/// </summary>
internal sealed class ShellPointerEventArgs : EventArgs
{
    public ShellPointerEventArgs(PixelPoint pointer) => Pointer = pointer;

    public PixelPoint Pointer { get; }
}

/// <summary>
/// 指针桥
/// </summary>
internal sealed class CapsulePointerBridge
{
    private readonly Window _window;
    private bool _isDragging;
    private PixelPoint _lastPointer;

    public CapsulePointerBridge(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        // 坐标取自系统指针：窗口不激活且拖拽跨屏。
        _window = window;
        _window.MouseLeftButtonDown += OnMouseLeftButtonDown;
        _window.MouseMove += OnMouseMove;
        _window.MouseLeftButtonUp += OnMouseLeftButtonUp;
        _window.LostMouseCapture += OnLostMouseCapture;
        _window.MouseEnter += OnMouseEnter;
        _window.MouseLeave += OnMouseLeave;
        _window.Closed += OnWindowClosed;
    }

    public event EventHandler<ShellPointerEventArgs>? Pressed;

    public event EventHandler<ShellPointerEventArgs>? Moved;

    public event EventHandler<ShellPointerEventArgs>? Released;

    public event EventHandler? Entered;

    public event EventHandler? Left;

    public void CancelDrag() => StopDragSession();

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (CursorQuery.TryGetPosition() is not PixelPoint pointer)
        {
            return;
        }

        if (_isDragging)
        {
            StopDragSession();
        }

        // 非激活窗口在预览窗弹出或跨应用拖拽时可能丢失 WPF 捕获，按物理按键状态驱动跟手位移。
        _isDragging = true;
        _lastPointer = pointer;
        _ = _window.CaptureMouse();
        CompositionTarget.Rendering += OnDragFrame;

        Pressed?.Invoke(this, new ShellPointerEventArgs(pointer));
    }

    private void OnMouseMove(object sender, MouseEventArgs e) => TrackPointer();

    private void OnDragFrame(object? sender, EventArgs e) => TrackPointer();

    private void OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isDragging)
        {
            FinishDrag();
        }
    }

    private void OnLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_isDragging && !CursorQuery.IsPrimaryButtonDown())
        {
            FinishDrag();
        }
    }

    private void TrackPointer()
    {
        if (!_isDragging)
        {
            return;
        }

        if (!CursorQuery.IsPrimaryButtonDown())
        {
            FinishDrag();
            return;
        }

        if (CursorQuery.TryGetPosition() is PixelPoint pointer && pointer != _lastPointer)
        {
            _lastPointer = pointer;
            Moved?.Invoke(this, new ShellPointerEventArgs(pointer));
        }
    }

    private void FinishDrag()
    {
        StopDragSession();

        PixelPoint pointer = CursorQuery.TryGetPosition() ?? _lastPointer;
        Released?.Invoke(this, new ShellPointerEventArgs(pointer));
    }

    private void StopDragSession()
    {
        _isDragging = false;
        CompositionTarget.Rendering -= OnDragFrame;

        if (_window.IsMouseCaptured)
        {
            _window.ReleaseMouseCapture();
        }
    }

    private void OnMouseEnter(object sender, MouseEventArgs e) => Entered?.Invoke(this, EventArgs.Empty);

    private void OnMouseLeave(object sender, MouseEventArgs e) => Left?.Invoke(this, EventArgs.Empty);

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        StopDragSession();

        _window.MouseLeftButtonDown -= OnMouseLeftButtonDown;
        _window.MouseMove -= OnMouseMove;
        _window.MouseLeftButtonUp -= OnMouseLeftButtonUp;
        _window.LostMouseCapture -= OnLostMouseCapture;
        _window.MouseEnter -= OnMouseEnter;
        _window.MouseLeave -= OnMouseLeave;
        _window.Closed -= OnWindowClosed;
    }
}
