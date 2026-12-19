using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Pawland.App.Diagnostics;
using Pawland.Core.AiQuota.Bridge;
using Pawland.Core.Capsules;
using Pawland.Core.Settings;

namespace Pawland.App.SettingsUi;

/// <summary>
/// 模型用量设置页
/// </summary>
internal sealed partial class AiQuotaPage : UserControl, ISettingsPage
{
    private const double DragClampMargin = 8.0;
    private const double DragAutoScrollThreshold = 36.0;
    private const double DragAutoScrollStep = 12.0;
    private static readonly Duration SiblingShiftDuration = new(TimeSpan.FromMilliseconds(150));

    private readonly SettingsSession _session;
    private readonly Dictionary<QuotaEntryKey, ProviderCard> _cards = [];
    private readonly DispatcherTimer _updateIntervalTimer;
    private readonly DispatcherTimer _carouselIntervalTimer;
    private readonly DispatcherTimer _bridgeHeartbeatTimer;

    private ProviderCard? _dragCandidateCard;
    private Point _dragStartPanelPoint;
    private bool _isDragging;
    private int _dragSourceIndex = -1;
    private int _dragTargetIndex = -1;
    private List<ProviderCard>? _dragSnapshotCards;
    private double[]? _dragCardTops;
    private double[]? _dragCardHeights;
    private double _draggedSlotHeight;
    private ScrollViewer? _dragScrollViewer;
    private bool _deferredSessionUpdate;
    private bool _loading = true;

    public AiQuotaPage(SettingsSession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        InitializeComponent();

        _session = session;
        _session.Updated += OnSessionUpdated;

        BridgePortBox.Minimum = AiQuotaSettings.MinBridgePort;
        BridgePortBox.Maximum = AiQuotaSettings.MaxBridgePort;

        UpdateIntervalSlider.Minimum = AiQuotaSettings.MinStaggeredPollIntervalMinutes;
        UpdateIntervalSlider.Maximum = AiQuotaSettings.MaxStaggeredPollIntervalMinutes;

        CarouselIntervalSlider.Minimum = AiQuotaSettings.MinCarouselIntervalSeconds;
        CarouselIntervalSlider.Maximum = AiQuotaSettings.MaxCarouselIntervalSeconds;

        _updateIntervalTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(240),
        };
        _updateIntervalTimer.Tick += OnUpdateIntervalTick;

        _carouselIntervalTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(240),
        };
        _carouselIntervalTimer.Tick += OnCarouselIntervalTick;

        _bridgeHeartbeatTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(5),
        };
        _bridgeHeartbeatTimer.Tick += OnBridgeHeartbeatTick;

        IsVisibleChanged += OnPageVisibilityChanged;

        Refresh();
        _loading = false;
    }

    public void Refresh()
    {
        bool wasLoading = _loading;
        _loading = true;

        AiQuotaSettings quota = _session.Settings.Island.AiQuota;

        AiQuotaCapsuleSwitch.IsChecked = quota.Enabled;

        // 浏览器推送频繁触发重绘，避免覆盖用户正在编辑的端口输入。
        if (!BridgePortBox.IsKeyboardFocusWithin)
        {
            BridgePortBox.Text = quota.BridgePort.ToString(CultureInfo.InvariantCulture);
        }

        if (!UpdateIntervalSlider.IsMouseCaptureWithin)
        {
            UpdateIntervalSlider.Value = Math.Clamp(
                quota.StaggeredPollIntervalMinutes,
                AiQuotaSettings.MinStaggeredPollIntervalMinutes,
                AiQuotaSettings.MaxStaggeredPollIntervalMinutes);
        }

        DisplayStyleRingsOption.IsChecked = quota.DisplayStyle == AiQuotaDisplayStyle.DualRing;
        DisplayStyleNumericOption.IsChecked = quota.DisplayStyle == AiQuotaDisplayStyle.Numeric;

        DisplayModeCarouselOption.IsChecked = quota.CapsuleDisplayMode == AiQuotaCapsuleDisplayMode.SingleCarousel;
        DisplayModeSpreadOption.IsChecked = quota.CapsuleDisplayMode == AiQuotaCapsuleDisplayMode.AllSpread;

        SettingsWindow.SelectComboItemByTag(CarouselModeBox, quota.CarouselMode);
        FillFixedProviderBox();

        if (!CarouselIntervalSlider.IsMouseCaptureWithin)
        {
            CarouselIntervalSlider.Value = Math.Clamp(
                quota.CarouselIntervalSeconds,
                AiQuotaSettings.MinCarouselIntervalSeconds,
                AiQuotaSettings.MaxCarouselIntervalSeconds);
        }

        UpdateCarouselIntervalText();
        UpdateUpdateIntervalText();

        _loading = wasLoading;

        UpdateVisibility();
        UpdateCarouselDependentState();
        UpdateBridgeStatus();
        RebuildProviderCards();
    }

    public void Detach()
    {
        _session.Updated -= OnSessionUpdated;

        IsVisibleChanged -= OnPageVisibilityChanged;

        _updateIntervalTimer.Stop();
        _updateIntervalTimer.Tick -= OnUpdateIntervalTick;

        _carouselIntervalTimer.Stop();
        _carouselIntervalTimer.Tick -= OnCarouselIntervalTick;

        _bridgeHeartbeatTimer.Stop();
        _bridgeHeartbeatTimer.Tick -= OnBridgeHeartbeatTick;

        _deferredSessionUpdate = false;
        EndCardDrag();

        foreach (ProviderCard card in _cards.Values)
        {
            DetachCard(card);
        }

        _cards.Clear();
        ProviderPanel.Children.Clear();
    }

    private void UpdateVisibility()
    {
        UsageConfigGroup.Visibility = _session.Settings.Island.AiQuota.Enabled
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void UpdateCarouselDependentState()
    {
        AiQuotaSettings quota = _session.Settings.Island.AiQuota;

        // 数值风格固定走单源轮播并隐藏展示模式行，直接露出轮播模式配置。
        bool showDisplayMode = quota.DisplayStyle == AiQuotaDisplayStyle.DualRing;
        bool carousel = !showDisplayMode || quota.CapsuleDisplayMode == AiQuotaCapsuleDisplayMode.SingleCarousel;
        bool timed = carousel && quota.CarouselMode == AiQuotaCarouselMode.Timed;
        bool fixedSource = carousel && quota.CarouselMode == AiQuotaCarouselMode.Fixed;

        DisplayModeRow.Visibility = showDisplayMode ? Visibility.Visible : Visibility.Collapsed;
        CarouselModeDivider.Visibility = showDisplayMode && carousel ? Visibility.Visible : Visibility.Collapsed;
        CarouselModeRow.Visibility = carousel ? Visibility.Visible : Visibility.Collapsed;
        CarouselIntervalDivider.Visibility = timed ? Visibility.Visible : Visibility.Collapsed;
        CarouselIntervalRow.Visibility = timed ? Visibility.Visible : Visibility.Collapsed;
        FixedProviderDivider.Visibility = fixedSource ? Visibility.Visible : Visibility.Collapsed;
        FixedProviderRow.Visibility = fixedSource ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnDisplayStyleChecked(object sender, RoutedEventArgs e)
    {
        if (_loading || !SettingsWindow.TryParseTag(sender, out AiQuotaDisplayStyle style))
        {
            return;
        }

        AiQuotaSettings quota = _session.Settings.Island.AiQuota;
        quota.DisplayStyle = style;

        if (style == AiQuotaDisplayStyle.Numeric)
        {
            quota.CapsuleDisplayMode = AiQuotaCapsuleDisplayMode.SingleCarousel;

            bool wasLoading = _loading;
            _loading = true;
            DisplayModeCarouselOption.IsChecked = true;
            DisplayModeSpreadOption.IsChecked = false;
            _loading = wasLoading;
        }

        UpdateCarouselDependentState();
        RefreshAllCards();
        ShowBridgeAction(_session.SaveAndApply());
    }

    private void OnDisplayModeChecked(object sender, RoutedEventArgs e)
    {
        if (_loading || !SettingsWindow.TryParseTag(sender, out AiQuotaCapsuleDisplayMode mode))
        {
            return;
        }

        _session.Settings.Island.AiQuota.CapsuleDisplayMode = mode;
        UpdateCarouselDependentState();

        // 展示模式直接改变岛体宽度，立即保存重排而不是等防抖。
        ShowBridgeAction(_session.SaveAndApply());
    }

    private void OnCarouselModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || !SettingsWindow.TryParseTag(CarouselModeBox.SelectedItem, out AiQuotaCarouselMode mode))
        {
            return;
        }

        _session.Settings.Island.AiQuota.CarouselMode = mode;
        UiInteractionLogger.LogInput("AiQuotaPage", "CarouselModeBox", $"mode={mode}");
        UpdateCarouselDependentState();
        ShowBridgeAction(_session.SaveAndApply());
    }

    private void OnCarouselIntervalChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading)
        {
            return;
        }

        UpdateCarouselIntervalText();
        _session.Settings.Island.AiQuota.CarouselIntervalSeconds = (int)Math.Round(e.NewValue);

        _carouselIntervalTimer.Stop();
        _carouselIntervalTimer.Start();
    }

    private void OnCarouselIntervalTick(object? sender, EventArgs e)
    {
        _carouselIntervalTimer.Stop();
        UiInteractionLogger.LogInput(
            "AiQuotaPage",
            "CarouselIntervalSlider",
            string.Create(CultureInfo.InvariantCulture, $"seconds={_session.Settings.Island.AiQuota.CarouselIntervalSeconds}"));
        ShowBridgeAction(_session.SaveAndApply());
    }

    private void OnFixedProviderChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading
            || !SettingsWindow.TryReadTag(FixedProviderBox.SelectedItem, out string rawKey)
            || !QuotaEntryKey.TryParseStorageKey(rawKey, out QuotaEntryKey key))
        {
            return;
        }

        _session.Settings.Island.AiQuota.SetFixedCarouselEntry(key);
        UiInteractionLogger.LogInput(
            "AiQuotaPage",
            "FixedProviderBox",
            $"provider={key.Provider} account={key.AccountId}");
        ShowBridgeAction(_session.SaveAndApply());
    }

    private void UpdateCarouselIntervalText()
    {
        CarouselIntervalText.Text = string.Create(
            CultureInfo.InvariantCulture,
            $"{(int)Math.Round(CarouselIntervalSlider.Value)} 秒");
    }

    private void FillFixedProviderBox()
    {
        bool wasLoading = _loading;
        _loading = true;

        AiQuotaSettings quota = _session.Settings.Island.AiQuota;
        IReadOnlyList<QuotaEntryKey> entries = quota.ResolveOrderedEntries(enabledOnly: false);

        FixedProviderBox.Items.Clear();

        if (entries.Count > 0)
        {
            foreach (QuotaEntryKey key in entries)
            {
                string label = QuotaDetailRows.ResolveDisplayAccountLabel(quota, key, out _);
                FixedProviderBox.Items.Add(new ComboBoxItem
                {
                    Content = AiQuotaSettingsText.FormatEntryTitle(key.Provider, label),
                    Tag = key.ToStorageKey(),
                });
            }
        }
        else
        {
            foreach (AiQuotaProviderKind kind in AiQuotaSettingsText.ProviderDisplayOrder)
            {
                QuotaEntryKey key = QuotaEntryKey.Create(QuotaEntryKey.DefaultAccountId, kind);
                FixedProviderBox.Items.Add(new ComboBoxItem
                {
                    Content = AiQuotaSettingsText.ProviderName(kind),
                    Tag = key.ToStorageKey(),
                });
            }
        }

        SelectFixedEntryItem(quota.ResolveFixedCarouselEntry());
        _loading = wasLoading;
    }

    private void SelectFixedEntryItem(QuotaEntryKey? target)
    {
        if (FixedProviderBox.Items.Count == 0)
        {
            return;
        }

        if (target is QuotaEntryKey key)
        {
            string exactTag = key.ToStorageKey();
            ComboBoxItem? providerFallback = null;

            foreach (object item in FixedProviderBox.Items)
            {
                if (item is not ComboBoxItem combo || combo.Tag is not string tag)
                {
                    continue;
                }

                if (string.Equals(tag, exactTag, StringComparison.Ordinal))
                {
                    FixedProviderBox.SelectedItem = combo;
                    return;
                }

                if (providerFallback is null
                    && QuotaEntryKey.TryParseStorageKey(tag, out QuotaEntryKey candidate)
                    && candidate.Provider == key.Provider)
                {
                    providerFallback = combo;
                }
            }

            if (providerFallback is not null)
            {
                FixedProviderBox.SelectedItem = providerFallback;
                return;
            }
        }

        FixedProviderBox.SelectedIndex = 0;
    }

    private void OnCardPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ProviderCard card)
        {
            return;
        }

        if (!_isDragging)
        {
            card.SuppressNextClick = false;
        }

        if (_cards.Count <= 1 || _isDragging || !card.IsDragInitiationArea(e.OriginalSource as DependencyObject))
        {
            _dragCandidateCard = null;
            return;
        }

        _dragCandidateCard = card;
        _dragStartPanelPoint = e.GetPosition(ProviderPanel);
    }

    private void OnCardPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            if (!_isDragging)
            {
                _dragCandidateCard = null;
            }

            return;
        }

        if (!_isDragging)
        {
            if (_dragCandidateCard is not ProviderCard candidate || !ReferenceEquals(sender, candidate))
            {
                return;
            }

            Point current = e.GetPosition(ProviderPanel);
            if (Math.Abs(current.Y - _dragStartPanelPoint.Y) < SystemParameters.MinimumVerticalDragDistance
                && Math.Abs(current.X - _dragStartPanelPoint.X) < SystemParameters.MinimumHorizontalDragDistance)
            {
                return;
            }

            if (!BeginCardDrag(candidate))
            {
                _dragCandidateCard = null;
                return;
            }
        }

        if (_dragSnapshotCards is not { Count: > 1 }
            || _dragCardTops is null
            || _dragCardHeights is null
            || _dragSourceIndex < 0
            || _dragSourceIndex >= _dragSnapshotCards.Count)
        {
            return;
        }

        ProviderCard draggedCard = _dragSnapshotCards[_dragSourceIndex];
        double deltaY = e.GetPosition(ProviderPanel).Y - _dragStartPanelPoint.Y;

        double totalHeight = _dragCardTops[^1] + _dragCardHeights[^1];
        double minDelta = -_dragCardTops[_dragSourceIndex] - DragClampMargin;
        double maxDelta = Math.Max(minDelta, totalHeight - (_dragCardTops[_dragSourceIndex] + _draggedSlotHeight) + DragClampMargin);
        double clampedDeltaY = Math.Clamp(deltaY, minDelta, maxDelta);

        if (draggedCard.RenderTransform is TranslateTransform draggedTransform)
        {
            draggedTransform.Y = clampedDeltaY;
        }

        double draggedTop = _dragCardTops[_dragSourceIndex] + clampedDeltaY;
        double draggedBottom = draggedTop + _draggedSlotHeight;

        int count = _dragSnapshotCards.Count;
        int newTarget = _dragSourceIndex;

        if (clampedDeltaY < 0.0)
        {
            while (newTarget > 0
                   && draggedTop < _dragCardTops[newTarget - 1] + (_dragCardHeights[newTarget - 1] * 0.5))
            {
                newTarget--;
            }
        }
        else if (clampedDeltaY > 0.0)
        {
            while (newTarget < count - 1
                   && draggedBottom > _dragCardTops[newTarget + 1] + (_dragCardHeights[newTarget + 1] * 0.5))
            {
                newTarget++;
            }
        }

        if (newTarget != _dragTargetIndex)
        {
            _dragTargetIndex = newTarget;
            AnimateSiblingOffsets();
        }

        AutoScrollDuringDrag(e);
    }

    private void OnCardPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _dragCandidateCard = null;

        if (!_isDragging
            || _dragSnapshotCards is null
            || _dragSourceIndex < 0
            || _dragSourceIndex >= _dragSnapshotCards.Count)
        {
            return;
        }

        e.Handled = true;

        ProviderCard draggedCard = _dragSnapshotCards[_dragSourceIndex];
        draggedCard.SuppressNextClick = true;

        QuotaEntryKey sourceKey = draggedCard.EntryKey;
        int sourceIndex = _dragSourceIndex;
        int targetIndex = _dragTargetIndex;

        EndCardDrag();

        if (targetIndex != sourceIndex)
        {
            _deferredSessionUpdate = false;
            ReorderCardByIndex(sourceKey, targetIndex);
            return;
        }

        if (_deferredSessionUpdate)
        {
            _deferredSessionUpdate = false;
            ApplySessionCardUpdate();
        }
    }

    private bool BeginCardDrag(ProviderCard card)
    {
        var snapshot = new List<ProviderCard>(ProviderPanel.Children.Count);
        foreach (UIElement child in ProviderPanel.Children)
        {
            if (child is ProviderCard item)
            {
                snapshot.Add(item);
            }
        }

        int sourceIndex = snapshot.IndexOf(card);
        if (snapshot.Count <= 1 || sourceIndex < 0)
        {
            return false;
        }

        var tops = new double[snapshot.Count];
        var heights = new double[snapshot.Count];
        for (int i = 0; i < snapshot.Count; i++)
        {
            ProviderCard item = snapshot[i];
            tops[i] = item.TranslatePoint(new Point(0, 0), ProviderPanel).Y;
            heights[i] = item.ActualHeight;
            item.RenderTransform = new TranslateTransform();
        }

        double slotHeight = sourceIndex + 1 < snapshot.Count
            ? tops[sourceIndex + 1] - tops[sourceIndex]
            : heights[sourceIndex];
        if (!double.IsFinite(slotHeight) || slotHeight <= 0.0)
        {
            slotHeight = heights[sourceIndex];
        }

        _dragCandidateCard = null;
        _isDragging = true;
        _dragSourceIndex = sourceIndex;
        _dragTargetIndex = sourceIndex;
        _dragSnapshotCards = snapshot;
        _dragCardTops = tops;
        _dragCardHeights = heights;
        _draggedSlotHeight = slotHeight;
        _dragScrollViewer = FindParentScrollViewer(ProviderPanel);

        Panel.SetZIndex(card, 100);
        card.SetDragging(true);

        if (!card.CaptureMouse())
        {
            EndCardDrag();
            return false;
        }

        card.LostMouseCapture += OnDraggedCardLostMouseCapture;
        card.PreviewKeyDown += OnDraggedCardPreviewKeyDown;
        return true;
    }

    private void AnimateSiblingOffsets()
    {
        if (_dragSnapshotCards is null)
        {
            return;
        }

        for (int i = 0; i < _dragSnapshotCards.Count; i++)
        {
            if (i == _dragSourceIndex)
            {
                continue;
            }

            double targetY = 0.0;
            if (_dragSourceIndex < _dragTargetIndex && i > _dragSourceIndex && i <= _dragTargetIndex)
            {
                targetY = -_draggedSlotHeight;
            }
            else if (_dragSourceIndex > _dragTargetIndex && i >= _dragTargetIndex && i < _dragSourceIndex)
            {
                targetY = _draggedSlotHeight;
            }

            if (_dragSnapshotCards[i].RenderTransform is TranslateTransform transform)
            {
                var animation = new DoubleAnimation(targetY, SiblingShiftDuration)
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                };
                transform.BeginAnimation(TranslateTransform.YProperty, animation);
            }
        }
    }

    private void AutoScrollDuringDrag(MouseEventArgs e)
    {
        if (_dragScrollViewer is null || _dragScrollViewer.ScrollableHeight <= 0.0)
        {
            return;
        }

        double y = e.GetPosition(_dragScrollViewer).Y;
        double viewportHeight = _dragScrollViewer.ViewportHeight;

        if (y < DragAutoScrollThreshold && _dragScrollViewer.VerticalOffset > 0.0)
        {
            _dragScrollViewer.ScrollToVerticalOffset(Math.Max(0.0, _dragScrollViewer.VerticalOffset - DragAutoScrollStep));
        }
        else if (y > viewportHeight - DragAutoScrollThreshold
                 && _dragScrollViewer.VerticalOffset < _dragScrollViewer.ScrollableHeight)
        {
            _dragScrollViewer.ScrollToVerticalOffset(
                Math.Min(_dragScrollViewer.ScrollableHeight, _dragScrollViewer.VerticalOffset + DragAutoScrollStep));
        }
    }

    private void OnDraggedCardLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_isDragging)
        {
            CancelCardDrag();
        }
    }

    private void OnDraggedCardPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _isDragging)
        {
            e.Handled = true;
            CancelCardDrag();
        }
    }

    private void CancelCardDrag()
    {
        EndCardDrag();

        if (_deferredSessionUpdate && !_session.IsClosed)
        {
            _deferredSessionUpdate = false;
            ApplySessionCardUpdate();
        }
    }

    private void EndCardDrag()
    {
        _dragCandidateCard = null;

        ProviderCard? draggedCard = _dragSnapshotCards is not null
            && _dragSourceIndex >= 0
            && _dragSourceIndex < _dragSnapshotCards.Count
            ? _dragSnapshotCards[_dragSourceIndex]
            : null;

        _isDragging = false;

        if (draggedCard is not null)
        {
            draggedCard.LostMouseCapture -= OnDraggedCardLostMouseCapture;
            draggedCard.PreviewKeyDown -= OnDraggedCardPreviewKeyDown;
            if (draggedCard.IsMouseCaptured)
            {
                draggedCard.ReleaseMouseCapture();
            }

            Panel.SetZIndex(draggedCard, 0);
            draggedCard.SetDragging(false);
        }

        if (_dragSnapshotCards is not null)
        {
            foreach (ProviderCard card in _dragSnapshotCards)
            {
                if (card.RenderTransform is TranslateTransform transform)
                {
                    transform.BeginAnimation(TranslateTransform.YProperty, null);
                }

                card.RenderTransform = null;
            }
        }

        _dragSourceIndex = -1;
        _dragTargetIndex = -1;
        _dragSnapshotCards = null;
        _dragCardTops = null;
        _dragCardHeights = null;
        _draggedSlotHeight = 0.0;
        _dragScrollViewer = null;
    }

    private static ScrollViewer? FindParentScrollViewer(DependencyObject? node)
    {
        DependencyObject? current = node;
        while (current is not null)
        {
            if (current is ScrollViewer viewer)
            {
                return viewer;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return null;
    }

    private void ReorderCardByIndex(QuotaEntryKey sourceKey, int targetIndex)
    {
        AiQuotaSettings quota = _session.Settings.Island.AiQuota;
        List<QuotaEntryKey> ordered = [.. quota.ResolveOrderedEntries(enabledOnly: false)];
        int sourceIndex = ordered.IndexOf(sourceKey);

        if (sourceIndex < 0 || targetIndex < 0 || targetIndex >= ordered.Count || sourceIndex == targetIndex)
        {
            return;
        }

        ordered.RemoveAt(sourceIndex);
        ordered.Insert(targetIndex, sourceKey);
        quota.SetDisplayOrder(ordered);

        UiInteractionLogger.LogInput(
            "AiQuotaPage",
            "ProviderOrder",
            string.Create(
                CultureInfo.InvariantCulture,
                $"provider={sourceKey.Provider} account={sourceKey.AccountId} from={sourceIndex} to={targetIndex}"));

        ShowBridgeAction(_session.SaveAndApply());
        RebuildProviderCards();
    }

    private void UpdateBridgeStatus()
    {
        QuotaBridgeAuth? auth = _session.Coordinator?.BridgeAuth;
        QuotaBridgeServer? bridge = _session.Coordinator?.BridgeServer;

        bool paired = auth?.IsPaired ?? false;
        int port = bridge is { IsRunning: true } ? bridge.BoundPort : 0;
        string? failure = bridge?.FailureReason;
        QuotaBridgeRuntimeState state = bridge?.SyncState ?? QuotaBridgeRuntimeState.Empty;

        BridgeStatusText.Text = AiQuotaSettingsText.FormatBridgeStatus(paired, port, failure, state);

        BridgeScriptActivity activity = AiQuotaSettingsText.ResolveBridgeScriptActivity(
            paired,
            port,
            failure,
            state.LastPlanCheckAt,
            state.ScriptPollIntervalSeconds);

        // 动态资源引用确保切换系统深浅色时状态圆点自动跟随。
        string dotBrushKey = AiQuotaSettingsText.IsBridgeAlarm(failure)
            ? "QuotaToneCautionBrush"
            : activity switch
            {
                BridgeScriptActivity.Online => "QuotaToneSuccessBrush",
                BridgeScriptActivity.Stale => "QuotaToneCautionBrush",
                _ => "TextFillColorTertiaryBrush",
            };
        BridgeStatusDot.SetResourceReference(Shape.FillProperty, dotBrushKey);

        SyncBridgeHeartbeatTimer(paired && port > 0 && string.IsNullOrWhiteSpace(failure));

        PairingActionButton.Content = paired ? "取消配对" : "一键配对";
        PairingActionButton.IsEnabled = auth is not null
            && (paired || bridge is { IsRunning: true });

        ManageBrowserAccountsButton.IsEnabled = _session.Coordinator?.BridgeSettingsUri is not null;
    }

    private void ShowBridgeAction(string? text)
    {
        // SaveAndApply() 成功时返回 null，此时不覆盖正在展示的提示。
        if (!string.IsNullOrWhiteSpace(text))
        {
            SettingsWindow.TryShowHint(this, text);
        }
    }

    private void OnGetExtensionClick(object sender, RoutedEventArgs e)
    {
        ShowBridgeAction(SettingsSession.TryOpenUrl(QuotaDetailRows.ExtensionGuideUrl)
            ? "已用默认浏览器打开浏览器同步扩展说明页"
            : $"无法自动打开浏览器，请手动访问 {QuotaDetailRows.ExtensionGuideUrl}");
    }

    private void OnInstallScriptClick(object sender, RoutedEventArgs e)
    {
        ShowBridgeAction(SettingsSession.TryOpenUrl(QuotaDetailRows.ScriptInstallUrl)
            ? "已用默认浏览器打开脚本安装页"
            : $"无法自动打开浏览器，请手动访问 {QuotaDetailRows.ScriptInstallUrl}");
    }

    private void OnManageBrowserAccountsClick(object sender, RoutedEventArgs e)
    {
        Uri? uri = _session.Coordinator?.BridgeSettingsUri;

        if (uri is null)
        {
            ShowBridgeAction("本地桥接服务未运行，无法打开浏览器配置页；请检查端口是否被占用后重试");
            return;
        }

        ShowBridgeAction(SettingsSession.TryOpenUrl(uri.AbsoluteUri)
            ? "已用默认浏览器打开浏览器配置页"
            : $"无法自动打开浏览器，请手动访问 {uri.AbsoluteUri}");
    }

    private void OnUpdateIntervalChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading)
        {
            return;
        }

        UpdateUpdateIntervalText();

        _session.Settings.Island.AiQuota.StaggeredPollIntervalMinutes =
            (int)Math.Round(e.NewValue);

        _updateIntervalTimer.Stop();
        _updateIntervalTimer.Start();
    }

    private void OnUpdateIntervalTick(object? sender, EventArgs e)
    {
        _updateIntervalTimer.Stop();
        UiInteractionLogger.LogInput(
            "AiQuotaPage",
            "UpdateIntervalSlider",
            string.Create(CultureInfo.InvariantCulture, $"minutes={_session.Settings.Island.AiQuota.StaggeredPollIntervalMinutes}"));
        ShowBridgeAction(_session.SaveAndApply());
    }

    private void UpdateUpdateIntervalText()
        => UpdateIntervalText.Text = string.Create(
            CultureInfo.InvariantCulture,
            $"{(int)Math.Round(UpdateIntervalSlider.Value)} 分钟");

    private void OnPairingActionClick(object sender, RoutedEventArgs e)
    {
        if (_session.Coordinator?.BridgeAuth is { IsPaired: true })
        {
            OnResetPairing();
            return;
        }

        OnPairScript();
    }

    private void OnPairScript()
    {
        Uri? uri = _session.Coordinator?.IssueBridgePairingUri();

        if (uri is null)
        {
            ShowBridgeAction("本地桥接服务未运行，无法生成配对页；请检查端口是否被占用后重试");
            return;
        }

        ShowBridgeAction(SettingsSession.TryOpenUrl(uri.AbsoluteUri)
            ? "已打开配对页，浏览器同步扩展或篡改猴脚本会自动读取配对码完成配对"
            : "无法自动打开浏览器，请检查默认浏览器设置后重试");
    }

    private void OnResetPairing()
    {
        if (_session.Coordinator?.BridgeAuth is not { } auth)
        {
            ShowBridgeAction("当前无法访问桥接状态，无法取消配对");
            return;
        }

        auth.ResetToken();

        // 取消配对后客户端无法连接，清空排队队列并重绘卡片以恢复按钮状态。
        _session.Coordinator?.ClearBridgeRefreshQueue();
        UpdateBridgeStatus();
        RefreshAllCards();

        ShowBridgeAction("已取消配对，浏览器客户端下次请求将提示重新配对；点击「一键配对」即可重新接入");
    }

    private void OnBridgePortCommitted(object? sender, EventArgs e)
    {
        if (_loading)
        {
            return;
        }

        AiQuotaSettings quota = _session.Settings.Island.AiQuota;

        if (!int.TryParse(BridgePortBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int port)
            || port is < AiQuotaSettings.MinBridgePort or > AiQuotaSettings.MaxBridgePort)
        {
            BridgePortBox.Text = quota.BridgePort.ToString(CultureInfo.InvariantCulture);
            ShowBridgeAction(
                $"端口须为 {AiQuotaSettings.MinBridgePort}–{AiQuotaSettings.MaxBridgePort} 之间的整数");
            return;
        }

        if (port == quota.BridgePort)
        {
            BridgePortBox.Text = port.ToString(CultureInfo.InvariantCulture);
            return;
        }

        quota.BridgePort = port;
        UiInteractionLogger.LogInput(
            "AiQuotaPage",
            "BridgePortBox",
            string.Create(CultureInfo.InvariantCulture, $"port={port}"));
        string? error = _session.SaveAndApply();

        if (!string.IsNullOrEmpty(error))
        {
            ShowBridgeAction(error);
            return;
        }

        BridgePortBox.Text = port.ToString(CultureInfo.InvariantCulture);
        UpdateBridgeStatus();

        ShowBridgeAction(_session.Coordinator?.BridgeServer is { IsRunning: true }
            ? $"本地桥接端口已修改为 {port.ToString(CultureInfo.InvariantCulture)}，请在浏览器扩展或配置页中同步修改端口"
            : "新端口未能启动监听，请检查是否被其他程序占用");
    }

    private void RebuildProviderCards()
    {
        EndCardDrag();
        ProviderPanel.Children.Clear();

        AiQuotaSettings quota = _session.Settings.Island.AiQuota;
        IReadOnlyList<QuotaEntryKey> entries = quota.ResolveOrderedEntries(enabledOnly: false);
        var activeEntryKeys = new HashSet<QuotaEntryKey>(entries);
        bool sortable = entries.Count >= 2;

        foreach (QuotaEntryKey entryKey in entries)
        {
            ProviderCard card = GetOrCreateCard(entryKey);
            card.SetSortable(sortable);

            // 先挂入可视树再刷新，使卡片内部提示可经 Window.GetWindow 找到宿主窗口。
            ProviderPanel.Children.Add(card);
            card.Refresh();
        }

        QuotaEntryKey[] staleEntries = [.. _cards.Keys.Where(key => !activeEntryKeys.Contains(key))];
        foreach (QuotaEntryKey staleKey in staleEntries)
        {
            if (_cards.Remove(staleKey, out ProviderCard? staleCard))
            {
                DetachCard(staleCard);
            }
        }

        EmptyStateCard.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        FillFixedProviderBox();
    }

    private ProviderCard GetOrCreateCard(QuotaEntryKey entryKey)
    {
        if (_cards.TryGetValue(entryKey, out ProviderCard? existing))
        {
            return existing;
        }

        var card = new ProviderCard(entryKey, _session);
        card.EnabledChanged += OnCardEnabledChanged;
        card.AccountRemoved += OnCardAccountRemoved;
        card.PreviewMouseLeftButtonDown += OnCardPreviewMouseLeftButtonDown;
        card.PreviewMouseMove += OnCardPreviewMouseMove;
        card.PreviewMouseLeftButtonUp += OnCardPreviewMouseLeftButtonUp;
        _cards.Add(entryKey, card);
        return card;
    }

    private void RefreshAllCards()
    {
        foreach (ProviderCard card in _cards.Values)
        {
            card.Refresh();
        }
    }

    private void DetachCard(ProviderCard card)
    {
        card.EnabledChanged -= OnCardEnabledChanged;
        card.AccountRemoved -= OnCardAccountRemoved;
        card.PreviewMouseLeftButtonDown -= OnCardPreviewMouseLeftButtonDown;
        card.PreviewMouseMove -= OnCardPreviewMouseMove;
        card.PreviewMouseLeftButtonUp -= OnCardPreviewMouseLeftButtonUp;
        card.Detach();
    }

    private void OnCardEnabledChanged(object? sender, EventArgs e)
    {
        if (!_session.IsClosed)
        {
            RefreshAllCards();
        }
    }

    private void OnCardAccountRemoved(object? sender, EventArgs e)
    {
        if (_session.IsClosed)
        {
            return;
        }

        if (sender is ProviderCard card)
        {
            DetachCard(card);
            _cards.Remove(card.EntryKey);
        }

        RebuildProviderCards();
    }

    private void OnCapsuleEnabledChanged(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        _session.Settings.Island.AiQuota.Enabled = AiQuotaCapsuleSwitch.IsChecked == true;
        _session.SaveAndApply();
        UpdateVisibility();
        UpdateCarouselDependentState();
    }

    private void OnAddAccountClick(object sender, RoutedEventArgs e)
    {
        var dialog = new AddAccountDialog(_session);

        if (Window.GetWindow(this) is Window owner)
        {
            dialog.Owner = owner;
        }

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        // 即使未新增来源，仅改备注或调整子服务时也需刷新列表展示。
        Refresh();

        foreach (QuotaEntryKey entry in dialog.AddedEntries)
        {
            if (_cards.TryGetValue(entry, out ProviderCard? card))
            {
                _ = card.RefreshAsync();
            }
        }
    }

    private void OnPageVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible && !_session.IsClosed)
        {
            UpdateBridgeStatus();
            return;
        }

        _bridgeHeartbeatTimer.Stop();
    }

    private void OnBridgeHeartbeatTick(object? sender, EventArgs e)
    {
        if (!IsVisible || _session.IsClosed)
        {
            _bridgeHeartbeatTimer.Stop();
            return;
        }

        UpdateBridgeStatus();
    }

    private void SyncBridgeHeartbeatTimer(bool shouldRun)
    {
        if (shouldRun && IsVisible && !_session.IsClosed)
        {
            if (!_bridgeHeartbeatTimer.IsEnabled)
            {
                _bridgeHeartbeatTimer.Start();
            }

            return;
        }

        if (_bridgeHeartbeatTimer.IsEnabled)
        {
            _bridgeHeartbeatTimer.Stop();
        }
    }

    private void OnSessionUpdated(object? sender, EventArgs e)
    {
        if (_session.IsClosed)
        {
            return;
        }

        UpdateBridgeStatus();

        if (_isDragging)
        {
            _deferredSessionUpdate = true;
            return;
        }

        ApplySessionCardUpdate();
    }

    private void ApplySessionCardUpdate()
    {
        if (HasCardOrderChanged())
        {
            RebuildProviderCards();
            return;
        }

        RefreshAllCards();
    }

    private bool HasCardOrderChanged()
    {
        IReadOnlyList<QuotaEntryKey> expected = _session.Settings.Island.AiQuota.ResolveOrderedEntries(enabledOnly: false);
        if (ProviderPanel.Children.Count != expected.Count)
        {
            return true;
        }

        for (int index = 0; index < expected.Count; index++)
        {
            if (ProviderPanel.Children[index] is not ProviderCard card || card.EntryKey != expected[index])
            {
                return true;
            }
        }

        return false;
    }
}
