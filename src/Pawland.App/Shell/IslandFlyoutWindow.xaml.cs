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
using Pawland.Core.Settings;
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
    private const double WindowHorizontalPadding = 10.0;

    private const double WindowTopPadding = 10.0;

    private const double WindowBottomPadding = 8.0;

    private const double WindowBorder = 1.0;

    private const double MinWindowHeight = 260.0;

    private const double MaxWindowHeight = 440.0;

    private const string AccentBrushKey = "AccentFillColorDefaultBrush";

    private const string DotIdleBrushKey = "ControlStrokeColorDefaultBrush";

    private readonly FlyoutWheelGate _wheelGate = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Dictionary<QuotaEntryKey, ProviderCard> _quotaCards = [];
    private readonly ProviderCardDragController _dragController;

    private IProviderCardHost? _cardHost;
    private bool _deferredQuotaRefresh;
    private int _quotaSyncVersion;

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

        _dragController = new ProviderCardDragController(
            QuotaCardPanel,
            () => QuotaScrollViewer,
            ReorderQuotaCard,
            OnQuotaDragStateChanged,
            () => _quotaCards.Count > 1);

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

    public bool IsInteracting => _dragController.IsDragging;

    public PixelSize PhysicalSize => new(Width * Scale, Height * Scale);

    /// <summary>
    /// 配置模型用量卡片列表宿主
    /// </summary>
    public void ConfigureQuotaHost(IProviderCardHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        _cardHost = host;
    }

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
        SyncQuotaCards();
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
        _dragController.CancelDrag();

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
        _dragController.CancelDrag();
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

    protected override void OnClosed(EventArgs e)
    {
        _dragController.CancelDrag();
        ClearQuotaCards();
        base.OnClosed(e);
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

    // 高度固定与天气页保持一致；双页切换不产生高度跳动。
    private void UpdatePreferredHeight()
    {
        if (_model is null)
        {
            return;
        }

        double effectiveMax = _maxHeightLimitDip;
        double effectiveMin = Math.Min(MinWindowHeight, effectiveMax);

        double target;
        if (_model.HasWeatherPage)
        {
            double chromeWidth = Math.Max(Width - (WindowBorder * 2.0) - (WindowHorizontalPadding * 2.0), 1.0);

            FooterPanel.Measure(new Size(chromeWidth, double.PositiveInfinity));

            Visibility previousVisibility = WeatherPage.Visibility;
            bool temporarilyShown = previousVisibility == Visibility.Collapsed;
            if (temporarilyShown)
            {
                WeatherPage.Visibility = Visibility.Hidden;
            }

            try
            {
                WeatherPage.Measure(new Size(chromeWidth, double.PositiveInfinity));
            }
            finally
            {
                if (temporarilyShown)
                {
                    WeatherPage.Visibility = previousVisibility;
                }
            }

            FooterPanel.InvalidateArrange();
            WeatherPage.InvalidateArrange();

            double height = (WindowBorder * 2.0) + WindowTopPadding + WindowBottomPadding
                + WeatherPage.DesiredSize.Height
                + FooterPanel.DesiredSize.Height;
            target = Math.Clamp(Math.Ceiling(height), effectiveMin, effectiveMax);
        }
        else if (_model.HasQuotaPage)
        {
            target = effectiveMin;
        }
        else
        {
            double chromeWidth = Math.Max(Width - (WindowBorder * 2.0) - (WindowHorizontalPadding * 2.0), 1.0);

            FooterPanel.Measure(new Size(chromeWidth, double.PositiveInfinity));
            EmptyStateText.Measure(new Size(chromeWidth, double.PositiveInfinity));

            FooterPanel.InvalidateArrange();
            EmptyStateText.InvalidateArrange();

            double height = (WindowBorder * 2.0) + WindowTopPadding + WindowBottomPadding
                + EmptyStateText.DesiredSize.Height
                + FooterPanel.DesiredSize.Height;
            target = Math.Clamp(Math.Ceiling(height), effectiveMin, effectiveMax);
        }

        if (Math.Abs(target - Height) < 0.5)
        {
            return;
        }

        Height = target;
        PreferredSizeChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SyncQuotaCards()
    {
        if (_cardHost is null || _model?.HasQuotaPage != true)
        {
            if (!_dragController.IsDragging && _quotaCards.Count > 0)
            {
                ClearQuotaCards();
            }

            return;
        }

        if (_dragController.IsDragging)
        {
            _deferredQuotaRefresh = true;
            return;
        }

        _quotaSyncVersion++;

        IReadOnlyList<QuotaEntryKey> entries = _cardHost.Quota.ResolveOrderedEntries(enabledOnly: false);
        bool sortable = entries.Count >= 2;
        bool orderChanged = QuotaCardPanel.Children.Count != entries.Count;

        if (!orderChanged)
        {
            for (int index = 0; index < entries.Count; index++)
            {
                if (QuotaCardPanel.Children[index] is not ProviderCard existing || existing.EntryKey != entries[index])
                {
                    orderChanged = true;
                    break;
                }
            }
        }

        if (!orderChanged)
        {
            foreach (ProviderCard card in _quotaCards.Values)
            {
                card.SetSortable(sortable);
                card.Refresh();
            }

            return;
        }

        QuotaCardPanel.Children.Clear();
        var activeKeys = new HashSet<QuotaEntryKey>(entries);

        foreach (QuotaEntryKey entryKey in entries)
        {
            ProviderCard card = GetOrCreateQuotaCard(entryKey);
            card.SetSortable(sortable);
            QuotaCardPanel.Children.Add(card);
            card.Refresh();
        }

        QuotaEntryKey[] staleKeys = [.. _quotaCards.Keys.Where(key => !activeKeys.Contains(key))];
        foreach (QuotaEntryKey staleKey in staleKeys)
        {
            if (_quotaCards.Remove(staleKey, out ProviderCard? staleCard))
            {
                DetachQuotaCard(staleCard);
            }
        }
    }

    private ProviderCard GetOrCreateQuotaCard(QuotaEntryKey entryKey)
    {
        if (_quotaCards.TryGetValue(entryKey, out ProviderCard? existing))
        {
            return existing;
        }

        var card = new ProviderCard(entryKey, _cardHost!, compactFlyout: true);
        card.IslandVisibilityChanged += OnQuotaCardVisibilityChanged;
        _dragController.AttachCard(card);
        _quotaCards.Add(entryKey, card);
        return card;
    }

    private void DetachQuotaCard(ProviderCard card)
    {
        card.IslandVisibilityChanged -= OnQuotaCardVisibilityChanged;
        _dragController.DetachCard(card);
        card.Detach();
    }

    private void ClearQuotaCards()
    {
        foreach (ProviderCard card in _quotaCards.Values)
        {
            DetachQuotaCard(card);
        }

        _quotaCards.Clear();
        QuotaCardPanel.Children.Clear();
    }

    private void OnQuotaCardVisibilityChanged(object? sender, EventArgs e)
        => PageInteraction?.Invoke(this, EventArgs.Empty);

    private void OnQuotaDragStateChanged(bool dragging)
    {
        PageInteraction?.Invoke(this, EventArgs.Empty);

        if (!dragging && _deferredQuotaRefresh)
        {
            _deferredQuotaRefresh = false;
            SyncQuotaCards();
        }
    }

    private void ReorderQuotaCard(QuotaEntryKey sourceKey, int targetIndex)
    {
        if (_cardHost is null)
        {
            return;
        }

        AiQuotaSettings quota = _cardHost.Quota;
        List<QuotaEntryKey> ordered = [.. quota.ResolveOrderedEntries(enabledOnly: false)];
        int sourceIndex = ordered.IndexOf(sourceKey);

        if (sourceIndex < 0 || targetIndex < 0 || targetIndex >= ordered.Count || sourceIndex == targetIndex)
        {
            return;
        }

        ordered.RemoveAt(sourceIndex);
        ordered.Insert(targetIndex, sourceKey);
        quota.SetDisplayOrder(ordered);
        _deferredQuotaRefresh = false;
        int syncVersionBeforeSave = _quotaSyncVersion;
        _cardHost.SaveAndApply();
        if (_quotaSyncVersion == syncVersionBeforeSave)
        {
            SyncQuotaCards();
        }

        PageInteraction?.Invoke(this, EventArgs.Empty);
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
        if (_dragController.IsDragging)
        {
            e.Handled = true;
            return;
        }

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
        => _blankPointerDown = !_dragController.IsDragging && IsBlankClickTarget(e.OriginalSource);

    private void OnRootMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        bool shouldOpen = !_dragController.IsDragging && _blankPointerDown && IsBlankClickTarget(e.OriginalSource);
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
                || ReferenceEquals(node, QuotaCardPanel)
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
