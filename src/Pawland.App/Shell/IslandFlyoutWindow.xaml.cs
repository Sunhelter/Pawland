using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Pawland.App.Capsules;
using Pawland.Core.Forms;
using Pawland.Native.Windowing;

namespace Pawland.App.Shell;

/// <summary>
/// 灵动岛展开态卡片：固定尺寸的原生 Acrylic 浮层，淡入与轻量位移都由内容层完成（ADR-0006）。
/// </summary>
/// <remarks>
/// 窗口本身不做透明与尺寸过渡，只切换内容的 <see cref="UIElement.Opacity"/> 与位移，
/// 这样既不碰 <c>AllowsTransparency</c>（与原生材质互斥），也不会每帧改窗口尺寸。
/// </remarks>
internal sealed partial class IslandFlyoutWindow : Window
{
    private static readonly Duration EnterDuration = new(TimeSpan.FromMilliseconds(140));
    private static readonly Duration ExitDuration = new(TimeSpan.FromMilliseconds(90));

    /// <summary>入场位移的起始偏移（DIP），淡入同时从上方轻移下来。</summary>
    private const double EnterSlideOffset = -8.0;

    /// <summary>
    /// 过渡代次：淡出的回调只在代次未变时才隐藏窗口。
    /// 没有它，淡出途中重新展开会被上一次迟到的 <c>Completed</c> 直接关掉。
    /// </summary>
    private int _transitionId;

    /// <summary>创建展开卡片窗口。</summary>
    public IslandFlyoutWindow()
    {
        InitializeComponent();

        DataContext = Model;

        SourceInitialized += OnSourceInitialized;
        MouseEnter += OnMouseEnter;
        MouseLeave += OnMouseLeave;
    }

    /// <summary>指针移入卡片，用于取消收起。</summary>
    public event EventHandler? PointerEntered;

    /// <summary>指针移出卡片，用于开始收起计时。</summary>
    public event EventHandler? PointerLeft;

    /// <summary>点击卡片内的手动刷新按钮。</summary>
    public event EventHandler? RefreshRequested;

    /// <summary>卡片的数据模型，由协调器在每次快照更新后重算。</summary>
    public CapsuleFlyoutModel Model { get; } = new();

    /// <summary>窗口原生句柄，未初始化时为 <see cref="IntPtr.Zero"/>。</summary>
    public IntPtr Handle => new WindowInteropHelper(this).Handle;

    /// <summary>当前显示器 DPI 缩放。</summary>
    public double Scale { get; private set; } = 1.0;

    /// <summary>卡片的物理像素尺寸。</summary>
    public PixelSize PhysicalSize => new(Width * Scale, Height * Scale);

    /// <summary>
    /// 提前建好原生句柄：首次显示后再反复显隐就不会重建窗口，也不会在错误位置闪一帧。
    /// </summary>
    public void EnsureHandleCreated()
    {
        // 只建句柄、不显示：避免离屏显示一帧，也避免窗口按离屏位置初始化 DPI。
        _ = new WindowInteropHelper(this).EnsureHandle();
    }

    /// <summary>
    /// 在指定位置显示卡片并播放淡入与轻量下移。
    /// </summary>
    /// <param name="position">卡片左上角（物理像素）。</param>
    public void ShowAt(PixelPoint position)
    {
        MoveTo(position);

        if (!IsVisible)
        {
            Show();
        }

        // 句柄可能在 Show 时才建好，建好后再定位一次，保证落点精确。
        MoveTo(position);
        PlayEnterAnimation();
    }

    /// <summary>播放淡出并隐藏窗口。</summary>
    public void FadeOutAndHide()
    {
        if (!IsVisible)
        {
            return;
        }

        int transition = ++_transitionId;

        var fade = new DoubleAnimation(0.0, ExitDuration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
        };

        fade.Completed += (_, _) =>
        {
            // 淡出期间又被展开了：这次回调已经过期，不能把新打开的卡片收掉。
            if (transition != _transitionId)
            {
                return;
            }

            Hide();
        };

        RootPanel.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    /// <summary>立即隐藏，不做过渡（全屏避让等场景用）。</summary>
    public void HideImmediately()
    {
        _transitionId++;

        RootPanel.BeginAnimation(UIElement.OpacityProperty, null);
        RootPanel.Opacity = 0.0;
        ResetSlide();
        Hide();
    }

    /// <inheritdoc />
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);

        // 岛被拖到其它缩放的显示器后，卡片尺寸要按新 DPI 重新换算。
        Scale = DpiConversion.Scale(MonitorQuery.DpiForWindow(Handle));
    }

    /// <summary>按物理像素移动窗口，不改尺寸。</summary>
    /// <param name="position">窗口左上角（物理像素）。</param>
    public void MoveTo(PixelPoint position)
    {
        if (Handle != IntPtr.Zero)
        {
            WindowHost.TryMoveTo(Handle, position);
        }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        WindowMaterial.MakeNonActivatingToolWindow(this);
        WindowMaterial.ApplyBackdrop(this, SystemBackdropType.TransientWindow);

        Scale = DpiConversion.Scale(MonitorQuery.DpiForWindow(Handle));
    }

    private void PlayEnterAnimation()
    {
        _transitionId++;

        // 每次展开都从固定的上方偏移滑下来：只给目标值的话第二次会从 0 到 0，走动效看不出来。
        ResetSlide();

        RootPanel.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1.0, EnterDuration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        });

        SlideTransform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(EnterSlideOffset, 0.0, EnterDuration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        });
    }

    /// <summary>把位移恢复到入场起始位置，并清掉上一次动画的挂起值。</summary>
    private void ResetSlide()
    {
        SlideTransform.BeginAnimation(TranslateTransform.YProperty, null);
        SlideTransform.Y = EnterSlideOffset;
    }

    private void OnMouseEnter(object sender, MouseEventArgs e) => PointerEntered?.Invoke(this, EventArgs.Empty);

    private void OnMouseLeave(object sender, MouseEventArgs e) => PointerLeft?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// 手动刷新：只抛事件，真正的刷新与「刷新中」状态由协调器驱动。
    /// 按钮所在的窗口是 <c>WS_EX_NOACTIVATE</c> 工具窗，点击不会把前台焦点抢过来（ADR-0006）。
    /// </summary>
    private void OnRefreshClick(object sender, RoutedEventArgs e) => RefreshRequested?.Invoke(this, EventArgs.Empty);
}
