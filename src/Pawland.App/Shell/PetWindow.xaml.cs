using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Pawland.Core.Forms;
using Pawland.Native.Windowing;
using Pawland.Pet;

namespace Pawland.App.Shell;

/// <summary>
/// 小猫本体宿主窗口：异形透明分层窗口 + 轮廓包围盒穿透（ADR-0002、ADR-0006）。
/// </summary>
/// <remarks>
/// <para>小猫属于异形轮廓（含耳朵与尾巴镂空），因此这里用 <c>AllowsTransparency="True"</c> 的分层窗口，
/// 而不是灵动岛那种原生 Acrylic 窗口：分层窗口的像素 alpha 为 0 的区域可以跨进程穿透到桌面。</para>
/// <para><c>WM_NCHITTEST</c> 只做本线程内的兜底：轮廓外返回 <c>HTTRANSPARENT</c>，
/// 真正的跨进程穿透靠透明像素，两者都要满足（见 <see cref="OutlineHitTest"/> 的说明）。</para>
/// </remarks>
internal sealed partial class PetWindow : Window
{
    private readonly IPetViewHost _view;
    private bool _isDragging;

    /// <param name="view">小猫视图，窗口只依赖契约，不接触绘制类型（ADR-0003）。</param>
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

    /// <summary>指针在小猫上按下。</summary>
    public event EventHandler<ShellPointerEventArgs>? PointerPressed;

    /// <summary>拖拽中指针移动。</summary>
    public event EventHandler<ShellPointerEventArgs>? PointerMoved;

    /// <summary>指针释放（含捕获意外丢失）。</summary>
    public event EventHandler<ShellPointerEventArgs>? PointerReleased;

    /// <summary>窗口原生句柄，未初始化时为 <see cref="IntPtr.Zero"/>。</summary>
    public IntPtr Handle => new WindowInteropHelper(this).Handle;

    /// <summary>窗口左上角的屏幕物理像素坐标，由协调器在每次移动后同步。</summary>
    public PixelPoint Origin { get; private set; }

    /// <summary>当前显示器 DPI 缩放。</summary>
    public double Scale { get; private set; } = 1.0;

    /// <summary>窗口的物理像素尺寸，用于吸附判定与默认落点计算。</summary>
    public PixelSize PhysicalSize => new(Width * Scale, Height * Scale);

    /// <summary>
    /// 提前建好原生句柄：窗口物理尺寸与穿透轮廓都依赖显示器 DPI，句柄未创建时拿不到真实缩放。
    /// </summary>
    public void EnsureHandleCreated()
    {
        if (Handle != IntPtr.Zero)
        {
            return;
        }

        // 离屏显示一次，让 SourceInitialized 装好非激活样式与命中测试钩子，随后立即隐藏。
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -32000;
        Top = -32000;
        Show();
        Hide();
    }

    /// <summary>把小猫移到屏幕物理像素位置并显示；已在显示时只移动。</summary>
    /// <param name="position">窗口左上角（物理像素）。</param>
    public void ShowAt(PixelPoint position)
    {
        MoveTo(position);
        if (!IsVisible)
        {
            Show();
        }

        MoveTo(position);
    }

    /// <summary>按物理像素移动窗口并记录当前原点，不改尺寸（AGENTS.md 红线）。</summary>
    /// <param name="position">窗口左上角（物理像素）。</param>
    public void MoveTo(PixelPoint position)
    {
        Origin = position;

        if (Handle != IntPtr.Zero)
        {
            WindowHost.TryMoveTo(Handle, position);
        }
    }

    /// <summary>重新读取当前显示器缩放，主屏与副屏 DPI 不同时由调用方在换屏后触发。</summary>
    public void RefreshScale()
    {
        if (Handle != IntPtr.Zero)
        {
            Scale = DpiConversion.Scale(MonitorQuery.DpiForWindow(Handle));
        }
    }

    /// <summary>
    /// 从灵动岛转交过来的拖拽：接管指针捕获，让自己继续收到移动与释放。
    /// </summary>
    /// <returns>接管成功时返回 <see langword="true"/>。</returns>
    public bool BeginPointerDrag() => _isDragging = CaptureMouse();

    /// <summary>取消拖拽并释放捕获，用于 <c>Esc</c> 回退。</summary>
    public void CancelPointerDrag()
    {
        _isDragging = false;

        if (IsMouseCaptured)
        {
            ReleaseMouseCapture();
        }
    }

    /// <summary>
    /// 关闭前断开视图引用并清空内容，释放几何与画刷缓存（AGENTS.md 要求关闭小猫时回收渲染资源）。
    /// </summary>
    public void ReleaseView() => PetHost.Content = null;

    /// <inheritdoc />
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);

        RefreshScale();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        WindowMaterial.MakeNonActivatingToolWindow(this);
        RefreshScale();

        // 承接 WM_NCHITTEST：轮廓之外把命中测试交还给下层窗口。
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
