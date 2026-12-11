using System.Windows;
using System.Windows.Input;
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

    IntPtr Handle { get; }

    double Scale { get; }

    double Width { get; }

    double Height { get; }

    PixelSize PhysicalSize { get; }

    // 供按 DPI 换算落点。
    void EnsureHandleCreated();

    // 不参与每帧布局。
    void ApplyLayout(
        IslandAppearance appearance,
        bool weatherEnabled,
        bool quotaEnabled,
        AiQuotaCapsuleDisplayMode displayMode,
        int ringCount,
        int balanceCount);

    void ApplyDockEdge(IslandDockEdge edge);

    void UpdateContent(WeatherSnapshot? weather, AiQuotaSnapshot? aiQuota, IReadOnlyList<QuotaSlotEntry> entries);

    void ShowAt(PixelPoint position);

    void MoveTo(PixelPoint position);

    void Hide();

    void SetGhost(bool isGhost);

    // 捕获交给小猫窗口。
    void EndDragStateSilently();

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
    }

    public event EventHandler<ShellPointerEventArgs>? Pressed;

    public event EventHandler<ShellPointerEventArgs>? Moved;

    public event EventHandler<ShellPointerEventArgs>? Released;

    public event EventHandler? Entered;

    public event EventHandler? Left;

    // 不上报释放事件。
    public void EndDragSilently() => _isDragging = false;

    public void CancelDrag()
    {
        _isDragging = false;

        if (_window.IsMouseCaptured)
        {
            _window.ReleaseMouseCapture();
        }
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (CursorQuery.TryGetPosition() is not PixelPoint pointer)
        {
            return;
        }

        // 交给 HTCAPTION 会触发 Aero Snap。
        _isDragging = _window.CaptureMouse();
        Pressed?.Invoke(this, new ShellPointerEventArgs(pointer));
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDragging || CursorQuery.TryGetPosition() is not PixelPoint pointer)
        {
            return;
        }

        Moved?.Invoke(this, new ShellPointerEventArgs(pointer));
    }

    private void OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDragging)
        {
            return;
        }

        _isDragging = false;
        _window.ReleaseMouseCapture();

        if (CursorQuery.TryGetPosition() is PixelPoint pointer)
        {
            Released?.Invoke(this, new ShellPointerEventArgs(pointer));
        }
    }

    private void OnLostMouseCapture(object sender, MouseEventArgs e)
    {
        // 捕获被抢占时按释放处理。
        if (!_isDragging)
        {
            return;
        }

        _isDragging = false;
        if (CursorQuery.TryGetPosition() is PixelPoint pointer)
        {
            Released?.Invoke(this, new ShellPointerEventArgs(pointer));
        }
    }

    private void OnMouseEnter(object sender, MouseEventArgs e) => Entered?.Invoke(this, EventArgs.Empty);

    private void OnMouseLeave(object sender, MouseEventArgs e) => Left?.Invoke(this, EventArgs.Empty);
}
