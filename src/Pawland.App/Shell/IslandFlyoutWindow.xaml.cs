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
/// 展开卡片窗口
/// </summary>
internal sealed partial class IslandFlyoutWindow : Window
{
    private static readonly Duration EnterDuration = new(TimeSpan.FromMilliseconds(140));
    private static readonly Duration ExitDuration = new(TimeSpan.FromMilliseconds(90));

    // 入场位移起始偏移。
    private const double EnterSlideOffset = 8.0;

    // 代次未变才隐藏，避免迟到的 Completed 误关闭。
    private int _transitionId;

    public IslandFlyoutWindow()
    {
        InitializeComponent();

        SourceInitialized += OnSourceInitialized;
        MouseEnter += OnMouseEnter;
        MouseLeave += OnMouseLeave;
    }

    public event EventHandler? PointerEntered;

    public event EventHandler? PointerLeft;

    public event EventHandler? RefreshRequested;

    public IntPtr Handle => new WindowInteropHelper(this).Handle;

    public double Scale { get; private set; } = 1.0;

    public PixelSize PhysicalSize => new(Width * Scale, Height * Scale);

    // 提前建句柄，反复显隐不重建。
    public void EnsureHandleCreated() => _ = new WindowInteropHelper(this).EnsureHandle();

    public void SetModel(CapsuleFlyoutModel model) => DataContext = model;

    public void ShowAt(PixelPoint position, FlyoutDirection direction)
    {
        MoveTo(position);

        if (!IsVisible)
        {
            Show();
        }

        // 建好后再定位一次，保证落点。
        MoveTo(position);
        PlayEnterAnimation(direction);
    }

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
            // 回调已过期，不能隐藏新卡片。
            if (transition != _transitionId)
            {
                return;
            }

            Hide();
        };

        RootPanel.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    /// <summary>
    /// 立即关闭展开卡片而不播放淡出动画
    /// </summary>
    public void HideImmediate()
    {
        _transitionId++;
        RootPanel.BeginAnimation(UIElement.OpacityProperty, null);
        RootPanel.Opacity = 0.0;

        if (IsVisible)
        {
            Hide();
        }
    }

    public void MoveTo(PixelPoint position)
    {
        if (Handle != IntPtr.Zero)
        {
            WindowHost.TryMoveTo(Handle, position);
        }
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);

        // 按新 DPI 重新换算。
        Scale = DpiConversion.Scale(MonitorQuery.DpiForWindow(Handle));
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        // 只切换内容 Opacity 与位移。
        WindowMaterial.MakeNonActivatingToolWindow(this);
        WindowMaterial.ApplyBackdrop(this, SystemBackdropType.TransientWindow);

        Scale = DpiConversion.Scale(MonitorQuery.DpiForWindow(Handle));
    }

    private void PlayEnterAnimation(FlyoutDirection direction)
    {
        _transitionId++;
        ResetSlide(direction);

        RootPanel.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1.0, EnterDuration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        });

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        SlideTransform.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0.0, EnterDuration)
        {
            EasingFunction = ease,
        });
        SlideTransform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0.0, EnterDuration)
        {
            EasingFunction = ease,
        });
    }

    // 位移恢复到贴着岛的一侧。
    private void ResetSlide(FlyoutDirection direction)
    {
        SlideTransform.BeginAnimation(TranslateTransform.XProperty, null);
        SlideTransform.BeginAnimation(TranslateTransform.YProperty, null);

        (double x, double y) = direction switch
        {
            FlyoutDirection.Up => (0.0, EnterSlideOffset),
            FlyoutDirection.Right => (-EnterSlideOffset, 0.0),
            FlyoutDirection.Left => (EnterSlideOffset, 0.0),
            _ => (0.0, -EnterSlideOffset),
        };

        SlideTransform.X = x;
        SlideTransform.Y = y;
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e)
        => RefreshRequested?.Invoke(this, EventArgs.Empty);

    private void OnMouseEnter(object sender, MouseEventArgs e) => PointerEntered?.Invoke(this, EventArgs.Empty);

    private void OnMouseLeave(object sender, MouseEventArgs e) => PointerLeft?.Invoke(this, EventArgs.Empty);
}
