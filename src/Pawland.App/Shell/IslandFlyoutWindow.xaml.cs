using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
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

    /// <summary>创建展开卡片窗口。</summary>
    public IslandFlyoutWindow()
    {
        InitializeComponent();

        SourceInitialized += OnSourceInitialized;
        MouseEnter += OnMouseEnter;
        MouseLeave += OnMouseLeave;
    }

    /// <summary>指针移入卡片，用于取消收起。</summary>
    public event EventHandler? PointerEntered;

    /// <summary>指针移出卡片，用于开始收起计时。</summary>
    public event EventHandler? PointerLeft;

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
        if (Handle != IntPtr.Zero)
        {
            return;
        }

        // 先放到屏幕之外显示一次，确保 SourceInitialized 已经把材质与样式装好。
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -32000;
        Top = -32000;
        Show();
        Hide();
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

        // 首次 Show 才建句柄，建好后再定位一次，保证落点精确。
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

        var fade = new DoubleAnimation(0.0, ExitDuration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
        };

        fade.Completed += (_, _) => Hide();
        RootPanel.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    /// <summary>立即隐藏，不做过渡（全屏避让等场景用）。</summary>
    public void HideImmediately()
    {
        RootPanel.BeginAnimation(UIElement.OpacityProperty, null);
        RootPanel.Opacity = 0.0;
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
        RootPanel.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1.0, EnterDuration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        });

        SlideTransform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0.0, EnterDuration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        });
    }

    private void OnMouseEnter(object sender, MouseEventArgs e) => PointerEntered?.Invoke(this, EventArgs.Empty);

    private void OnMouseLeave(object sender, MouseEventArgs e) => PointerLeft?.Invoke(this, EventArgs.Empty);
}
