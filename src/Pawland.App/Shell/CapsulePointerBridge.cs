using System.Windows;
using System.Windows.Input;
using Pawland.Core.Forms;
using Pawland.Native.Windowing;

namespace Pawland.App.Shell;

/// <summary>
/// 收起态窗口的指针桥：把拖拽、悬停与捕获丢失统一转成屏幕物理像素事件，
/// 两种外观形态（Acrylic 胶囊与分层附着）共用同一套交互代码。
/// </summary>
/// <remarks>
/// 指针坐标取自系统而不是 WPF 事件参数：窗口不激活且拖拽要跨屏，
/// 系统指针位置是唯一的物理像素基准（ADR-0002）。
/// </remarks>
internal sealed class CapsulePointerBridge
{
    private readonly Window _window;
    private bool _isDragging;

    /// <summary>初始化指针桥并挂接窗口鼠标与捕获事件。</summary>
    /// <param name="window">承载内容的窗口。</param>
    public CapsulePointerBridge(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        _window = window;
        _window.MouseLeftButtonDown += OnMouseLeftButtonDown;
        _window.MouseMove += OnMouseMove;
        _window.MouseLeftButtonUp += OnMouseLeftButtonUp;
        _window.LostMouseCapture += OnLostMouseCapture;
        _window.MouseEnter += OnMouseEnter;
        _window.MouseLeave += OnMouseLeave;
    }

    /// <summary>鼠标左键按下并开始拖拽时触发。</summary>
    public event EventHandler<ShellPointerEventArgs>? Pressed;

    /// <summary>拖拽期间鼠标移动时触发。</summary>
    public event EventHandler<ShellPointerEventArgs>? Moved;

    /// <summary>指针释放（含捕获意外丢失）。</summary>
    public event EventHandler<ShellPointerEventArgs>? Released;

    /// <summary>鼠标移入窗口时触发。</summary>
    public event EventHandler? Entered;

    /// <summary>鼠标移出窗口时触发。</summary>
    public event EventHandler? Left;

    /// <summary>静默结束拖拽状态，不上报释放事件。</summary>
    public void EndDragSilently() => _isDragging = false;

    /// <summary>取消拖拽并释放鼠标捕获。</summary>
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

        // 自绘拖拽：交给系统 HTCAPTION 会触发 Aero Snap，拖到顶边直接最大化（ADR-0002）。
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
        // 鼠标捕获被其他窗口抢占（例如热键弹窗）时按释放处理，避免拖拽状态未复位。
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
