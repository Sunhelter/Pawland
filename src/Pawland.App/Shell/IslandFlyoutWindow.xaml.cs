using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Pawland.App.Capsules;
using Pawland.App.Diagnostics;
using Pawland.App.SettingsUi;
using Pawland.Core.Capsules;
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
    private static readonly Duration PageFadeDuration = new(TimeSpan.FromMilliseconds(70));
    private static readonly Duration PageEnterDuration = new(TimeSpan.FromMilliseconds(130));

    // 入场位移起始偏移。
    private const double EnterSlideOffset = 8.0;

    // 切页位移幅度，仅作用在内容层。
    private const double PageSlideOffset = 14.0;

    // 窗口内边距与描边，配合内容高度一次性定高。
    private const double WindowPadding = 16.0;

    private const double WindowBorder = 1.0;

    // SlideHost 左右边距各 6 px；双页时两侧各再占一个 28 px 切页按钮。
    private const double SlideHostHorizontalMargin = 12.0;

    private const double PagerButtonsWidth = 56.0;

    private const double MinWindowHeight = 260.0;

    private const double MaxWindowHeight = 440.0;

    private const string AccentBrushKey = "AccentFillColorDefaultBrush";

    private const string DotIdleBrushKey = "ControlStrokeColorDefaultBrush";

    private readonly FlyoutWheelGate _wheelGate = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    // 代次未变才隐藏，避免迟到的 Completed 误关闭。
    private int _transitionId;

    // 切页代次，连续点击时只让最后一次动画生效。
    private int _pageTransitionId;

    // 会话内记忆的当前页与目标页，70 ms 淡出期间连点按最新目标计算方向。
    private FlyoutPage _currentPage = FlyoutPage.Weather;
    private FlyoutPage _targetPage = FlyoutPage.Weather;
    private double _maxHeightLimitDip = MaxWindowHeight;
    private uint _appliedDpi;
    private bool _syncingBounds;
    private bool _blankPointerDown;

    private CapsuleFlyoutModel? _model;

    public IslandFlyoutWindow()
    {
        InitializeComponent();

        SourceInitialized += OnSourceInitialized;
        MouseEnter += OnMouseEnter;
        MouseLeave += OnMouseLeave;
        RootPanel.MouseLeftButtonDown += OnRootMouseLeftButtonDown;
        RootPanel.MouseLeftButtonUp += OnRootMouseLeftButtonUp;
    }

    public event EventHandler? PointerEntered;

    public event EventHandler? PointerLeft;

    public event EventHandler? RefreshRequested;

    public event EventHandler? PreferredSizeChanged;

    public new event EventHandler? DpiChanged;

    public event EventHandler? PageInteraction;

    public event EventHandler<SettingsSection>? OpenSettingsRequested;

    public event EventHandler? Dismissed;

    public IntPtr Handle => new WindowInteropHelper(this).Handle;

    public double Scale { get; private set; } = 1.0;

    public PixelSize PhysicalSize => new(Width * Scale, Height * Scale);

    // 提前建句柄，反复显隐不重建。
    public void EnsureHandleCreated() => _ = new WindowInteropHelper(this).EnsureHandle();

    /// <summary>
    /// 设置当前工作区允许的展开卡片最大高度
    /// </summary>
    public void SetMaxHeightLimit(double maxHeightDip)
    {
        double clamped = double.IsFinite(maxHeightDip) && maxHeightDip >= 1.0
            ? Math.Min(maxHeightDip, MaxWindowHeight)
            : MaxWindowHeight;

        if (Math.Abs(_maxHeightLimitDip - clamped) < 0.5)
        {
            return;
        }

        _maxHeightLimitDip = clamped;
        UpdatePreferredHeight();
    }

    public void SetModel(CapsuleFlyoutModel model, FlyoutPage? preferredPage = null)
    {
        ArgumentNullException.ThrowIfNull(model);

        _model = model;
        DataContext = model;

        // 模块关闭后不停留在空白页，直接回退到仍可展示的一页。
        FlyoutPage desired = preferredPage ?? _targetPage;
        if (FlyoutPager.Resolve(model.HasWeatherPage, model.HasQuotaPage, desired) is FlyoutPage resolved)
        {
            _currentPage = resolved;
            _targetPage = resolved;
        }

        // 数据刷新可能落在切页动画中途，先归位再加新状态。
        ResetPageAnimation();
        ApplyPageState();
        UpdatePreferredHeight();
    }

    /// <summary>
    /// 切换到指定详情页
    /// </summary>
    public void SwitchToPage(FlyoutPage target)
    {
        if (target == _targetPage)
        {
            return;
        }

        int stepDelta = target > _targetPage ? 1 : -1;
        GoToPage(target, stepDelta, animate: true);
    }

    public void ShowAt(PixelPoint position, FlyoutDirection direction, uint targetDpi)
    {
        EnsureHandleCreated();
        IntPtr handle = Handle;

        uint normalizedDpi = DpiConversion.Normalize(targetDpi);
        PixelRect targetBounds = WindowMaterial.BuildPhysicalBounds(position, Width, Height, normalizedDpi);

        if (!IsVisible || _appliedDpi != normalizedDpi)
        {
            SyncBounds(handle, targetBounds, normalizedDpi);
        }
        else
        {
            MoveTo(position);
        }

        if (!IsVisible)
        {
            Show();

            if (!WindowMaterial.MatchesPhysicalBounds(handle, targetBounds))
            {
                SyncBounds(handle, targetBounds, normalizedDpi);
            }
            else
            {
                MoveTo(position);
            }
        }

        EnsureTopMost();
        PlayEnterAnimation(direction);
    }

    /// <summary>
    /// 在跨屏或缩放变更后一次性对齐卡片物理边界
    /// </summary>
    public void AlignToMonitor(PixelPoint position, uint targetDpi)
    {
        if (Handle == IntPtr.Zero)
        {
            return;
        }

        uint normalizedDpi = DpiConversion.Normalize(targetDpi);
        PixelRect targetBounds = WindowMaterial.BuildPhysicalBounds(position, Width, Height, normalizedDpi);

        if (_appliedDpi != normalizedDpi || !WindowMaterial.MatchesPhysicalBounds(Handle, targetBounds))
        {
            SyncBounds(Handle, targetBounds, normalizedDpi);
        }
        else
        {
            MoveTo(position);
        }
    }

    public void FadeOutAndHide()
    {
        _wheelGate.Reset();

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

            ResetPageAnimation();
            Hide();
            Dismissed?.Invoke(this, EventArgs.Empty);
        };

        RootPanel.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    /// <summary>
    /// 立即关闭展开卡片而不播放淡出动画
    /// </summary>
    public void HideImmediate()
    {
        _transitionId++;
        _blankPointerDown = false;
        RootPanel.BeginAnimation(UIElement.OpacityProperty, null);
        RootPanel.Opacity = 0.0;
        ResetPageAnimation();

        if (IsVisible)
        {
            Hide();
            Dismissed?.Invoke(this, EventArgs.Empty);
        }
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

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);

        // 按新 DPI 重新换算并通知协调器重算限高与落点。
        Scale = DpiConversion.Scale(MonitorQuery.DpiForWindow(Handle));
        if (!_syncingBounds)
        {
            DpiChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void SyncBounds(IntPtr handle, PixelRect bounds, uint targetDpi)
    {
        if (handle == IntPtr.Zero)
        {
            return;
        }

        _syncingBounds = true;
        try
        {
            if (WindowHost.TrySetBounds(handle, bounds))
            {
                _appliedDpi = targetDpi;
            }
        }
        finally
        {
            _syncingBounds = false;
        }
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
        ResetPageAnimation();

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

    private void ResetPageAnimation()
    {
        _pageTransitionId++;
        _targetPage = _currentPage;
        _wheelGate.Reset();
        SlideHost.BeginAnimation(UIElement.OpacityProperty, null);
        SlideHost.Opacity = 1.0;
        PageSlideTransform.BeginAnimation(TranslateTransform.XProperty, null);
        PageSlideTransform.X = 0.0;
    }

    // 内容层切换后重建可见性与页码，动画在切换前完成。
    private void ApplyPageState()
    {
        bool weather = _model?.HasWeatherPage == true;
        bool quota = _model?.HasQuotaPage == true;
        bool showPager = _model?.ShowPager == true;

        WeatherPage.Visibility = weather && _currentPage == FlyoutPage.Weather ? Visibility.Visible : Visibility.Collapsed;
        QuotaPage.Visibility = quota && _currentPage == FlyoutPage.Quota ? Visibility.Visible : Visibility.Collapsed;

        string number = FlyoutPager.FormatPageNumber(_currentPage, weather, quota);
        PageNumberText.Text = number;
        PageNumberText.Visibility = showPager && number.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        // 双模块全关闭时不留页标签，也不占底栏边距。
        bool hasAnyModule = weather || quota;
        FooterPanel.Visibility = hasAnyModule ? Visibility.Visible : Visibility.Collapsed;
        PageCaptionText.Text = hasAnyModule
            ? _currentPage == FlyoutPage.Quota ? "模型用量" : "天气"
            : string.Empty;
        PageCaptionText.Visibility = hasAnyModule ? Visibility.Visible : Visibility.Collapsed;

        bool weatherActive = _currentPage == FlyoutPage.Weather;
        WeatherDot.Width = weatherActive ? 16.0 : 6.0;
        QuotaDot.Width = weatherActive ? 6.0 : 16.0;
        WeatherDot.SetResourceReference(Border.BackgroundProperty, weatherActive ? AccentBrushKey : DotIdleBrushKey);
        QuotaDot.SetResourceReference(Border.BackgroundProperty, weatherActive ? DotIdleBrushKey : AccentBrushKey);
    }

    // 高度按当前页内容一次性贴合，减少卡片空白，且不在动画帧内改尺寸。
    private void UpdatePreferredHeight()
    {
        if (_model is null)
        {
            return;
        }

        double chromeWidth = Math.Max(Width - (WindowBorder * 2.0) - (WindowPadding * 2.0), 1.0);
        double contentWidth = Math.Max(
            chromeWidth - SlideHostHorizontalMargin - (_model.ShowPager ? PagerButtonsWidth : 0.0),
            1.0);

        HeaderPanel.Measure(new Size(chromeWidth, double.PositiveInfinity));
        FooterPanel.Measure(new Size(chromeWidth, double.PositiveInfinity));

        FrameworkElement content = _currentPage switch
        {
            FlyoutPage.Weather when _model.HasWeatherPage => WeatherPage,
            FlyoutPage.Quota when _model.HasQuotaPage => QuotaContent,
            _ => EmptyStateText,
        };

        content.Measure(new Size(contentWidth, double.PositiveInfinity));

        // 手动 Measure 后显式失效排列，避免父容器尺寸未变时子列沿用旧宽度裁切文本。
        HeaderPanel.InvalidateArrange();
        FooterPanel.InvalidateArrange();
        content.InvalidateArrange();

        // FooterPanel.DesiredSize.Height 已含其 Margin.Top = 10，不再重复相加。
        double height = (WindowBorder * 2.0) + (WindowPadding * 2.0)
            + HeaderPanel.DesiredSize.Height
            + 12.0 + 1.0 + 10.0
            + content.DesiredSize.Height
            + FooterPanel.DesiredSize.Height;

        double effectiveMax = _maxHeightLimitDip;
        double effectiveMin = Math.Min(MinWindowHeight, effectiveMax);
        double target = Math.Clamp(Math.Ceiling(height), effectiveMin, effectiveMax);
        if (Math.Abs(target - Height) < 0.5)
        {
            return;
        }

        Height = target;
        PreferredSizeChanged?.Invoke(this, EventArgs.Empty);
    }

    private void GoToPage(FlyoutPage target, int stepDelta, bool animate)
    {
        if (_model is null || !FlyoutPager.IsAvailable(target, _model.HasWeatherPage, _model.HasQuotaPage))
        {
            return;
        }

        if (target == _targetPage)
        {
            return;
        }

        int slideDirection = FlyoutPager.SlideDirection(stepDelta);
        if (slideDirection == 0)
        {
            return;
        }

        _targetPage = target;
        PageInteraction?.Invoke(this, EventArgs.Empty);

        if (!animate || !IsVisible)
        {
            _currentPage = target;
            ApplyPageState();
            UpdatePreferredHeight();
            return;
        }

        int transition = ++_pageTransitionId;

        var fade = new DoubleAnimation(0.0, PageFadeDuration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
        };

        fade.Completed += (_, _) =>
        {
            // 期间又切了页或卡片已隐藏，放弃这次动画。
            if (transition != _pageTransitionId || !IsVisible)
            {
                return;
            }

            _currentPage = target;
            ApplyPageState();
            UpdatePreferredHeight();

            PageSlideTransform.BeginAnimation(TranslateTransform.XProperty, null);
            PageSlideTransform.X = slideDirection > 0 ? PageSlideOffset : -PageSlideOffset;

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            PageSlideTransform.BeginAnimation(
                TranslateTransform.XProperty,
                new DoubleAnimation(0.0, PageEnterDuration) { EasingFunction = ease });
            SlideHost.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1.0, PageEnterDuration)
            {
                EasingFunction = ease,
            });
        };

        SlideHost.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    private FlyoutPage? StepPage(int stepDelta)
    {
        if (_model is not CapsuleFlyoutModel model
            || stepDelta == 0
            || FlyoutPager.Step(_targetPage, stepDelta, model.HasWeatherPage, model.HasQuotaPage) is not FlyoutPage target)
        {
            return null;
        }

        GoToPage(target, stepDelta, animate: true);
        return target;
    }

    // 内容可滚动时滚轮留给内容并重置门控，避免残留刻度误触切页。
    private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_model?.ShowPager != true || e.Delta == 0)
        {
            return;
        }

        if (IsPointerOverScrollableContent(e.OriginalSource))
        {
            _wheelGate.Reset();
            return;
        }

        int direction = _wheelGate.Consume(e.Delta, _clock.Elapsed);
        if (direction != 0 && StepPage(direction) is FlyoutPage target)
        {
            UiInteractionLogger.LogInput("IslandFlyoutWindow", "mouse-wheel", $"target={target}");
        }

        e.Handled = true;
    }

    private static bool IsPointerOverScrollableContent(object? source)
    {
        DependencyObject? node = source as DependencyObject;

        while (node is not null)
        {
            if (node is ScrollViewer viewer)
            {
                return viewer.ScrollableHeight > 0.0;
            }

            node = node switch
            {
                Visual or System.Windows.Media.Media3D.Visual3D => VisualTreeHelper.GetParent(node),
                ContentElement => LogicalTreeHelper.GetParent(node),
                _ => null,
            };
        }

        return false;
    }

    private void OnPreviousClick(object sender, RoutedEventArgs e) => StepPage(-1);

    private void OnNextClick(object sender, RoutedEventArgs e) => StepPage(1);

    private void OnWeatherDotClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        UiInteractionLogger.LogClick("IslandFlyoutWindow", "dot-click", "target=Weather");
        GoToDotPage(FlyoutPage.Weather);
    }

    private void OnQuotaDotClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        UiInteractionLogger.LogClick("IslandFlyoutWindow", "dot-click", "target=Quota");
        GoToDotPage(FlyoutPage.Quota);
    }

    private void OnRootMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        => _blankPointerDown = IsBlankClickTarget(e.OriginalSource);

    private void OnRootMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        bool shouldOpen = _blankPointerDown && IsBlankClickTarget(e.OriginalSource);
        _blankPointerDown = false;

        if (shouldOpen)
        {
            e.Handled = true;
            SettingsSection section = ResolveCurrentSettingsSection();
            UiInteractionLogger.LogClick("IslandFlyoutWindow", "blank-open-settings", $"section={section}");
            OpenSettingsRequested?.Invoke(this, section);
        }
    }

    private SettingsSection ResolveCurrentSettingsSection()
    {
        if (_model is null)
        {
            return SettingsSection.Island;
        }

        if (_currentPage == FlyoutPage.Weather && _model.HasWeatherPage)
        {
            return SettingsSection.Weather;
        }

        if (_currentPage == FlyoutPage.Quota && _model.HasQuotaPage)
        {
            return SettingsSection.AiQuota;
        }

        return SettingsSection.Island;
    }

    // 仅在点击卡片外框、留白与页内空白处时触发设置，排除按钮、滚动条、指示点与数据子卡片。
    private bool IsBlankClickTarget(object? source)
    {
        DependencyObject? node = source as DependencyObject;
        if (node is null)
        {
            return false;
        }

        while (node is not null && !ReferenceEquals(node, RootPanel))
        {
            if (node is ButtonBase or ScrollBar
                || ReferenceEquals(node, WeatherDot)
                || ReferenceEquals(node, QuotaDot)
                || (node is Border border && border.TemplatedParent is not ScrollViewer))
            {
                return false;
            }

            node = node switch
            {
                Visual or System.Windows.Media.Media3D.Visual3D => VisualTreeHelper.GetParent(node),
                ContentElement => LogicalTreeHelper.GetParent(node),
                _ => null,
            };
        }

        return ReferenceEquals(node, RootPanel);
    }

    private void GoToDotPage(FlyoutPage target)
    {
        if (target == _targetPage)
        {
            return;
        }

        int stepDelta = target > _targetPage ? 1 : -1;
        GoToPage(target, stepDelta, animate: true);
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e)
        => RefreshRequested?.Invoke(this, EventArgs.Empty);

    private void OnMouseEnter(object sender, MouseEventArgs e) => PointerEntered?.Invoke(this, EventArgs.Empty);

    private void OnMouseLeave(object sender, MouseEventArgs e)
    {
        _blankPointerDown = false;
        PointerLeft?.Invoke(this, EventArgs.Empty);
    }
}
