using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Pawland.App.Capsules;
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
    private const string DisplayOrderDragFormat = "Pawland.AiQuota.DisplayOrderEntry";

    private static readonly Geometry DragHandleGeometry = Geometry.Parse("M2,3 H12 M2,7 H12 M2,11 H12");

    private readonly SettingsSession _session;
    private readonly Dictionary<string, GoogleAccountCard> _googleCards = new(StringComparer.Ordinal);
    private readonly Dictionary<QuotaEntryKey, ProviderCard> _cards = [];
    private readonly DispatcherTimer _updateIntervalTimer;
    private readonly DispatcherTimer _carouselIntervalTimer;
    private readonly DispatcherTimer _bridgeHeartbeatTimer;

    private Point? _dragStartPoint;
    private QuotaEntryKey? _dragSourceKey;
    private Border? _dragHighlightRow;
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
        RebuildCards();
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

        ClearDragHighlight();
        DisplayOrderPanel.Children.Clear();

        foreach (ProviderCard card in _cards.Values)
        {
            DetachCard(card);
        }

        _cards.Clear();

        foreach (GoogleAccountCard google in _googleCards.Values)
        {
            DetachGoogleCard(google);
        }

        _googleCards.Clear();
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
                FixedProviderBox.Items.Add(new ComboBoxItem
                {
                    Content = AiQuotaSettingsText.FormatEntryTitle(key.Provider, quota.GetEffectiveEntryLabel(key)),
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

    private void RebuildDisplayOrderList()
    {
        ClearDragHighlight();
        DisplayOrderPanel.Children.Clear();

        AiQuotaSettings quota = _session.Settings.Island.AiQuota;
        IReadOnlyList<QuotaEntryKey> entries = quota.ResolveOrderedEntries(enabledOnly: false);

        if (entries.Count < 2)
        {
            DisplayOrderEmptyText.Visibility = Visibility.Visible;
            DisplayOrderPanel.Visibility = Visibility.Collapsed;
            return;
        }

        DisplayOrderEmptyText.Visibility = Visibility.Collapsed;
        DisplayOrderPanel.Visibility = Visibility.Visible;

        for (int index = 0; index < entries.Count; index++)
        {
            DisplayOrderPanel.Children.Add(BuildDisplayOrderRow(entries[index], index, entries.Count, quota));
        }
    }

    private Border BuildDisplayOrderRow(QuotaEntryKey key, int index, int total, AiQuotaSettings quota)
    {
        bool enabled = quota.IsEntryEnabled(key);

        var row = new Border
        {
            Margin = index > 0 ? new Thickness(0, 6, 0, 0) : new Thickness(0),
            Padding = new Thickness(12, 8, 12, 8),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            AllowDrop = true,
            Tag = key,
        };
        row.SetResourceReference(Border.BackgroundProperty, "SubtleFillColorSecondaryBrush");
        row.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var grip = new Path
        {
            Data = DragHandleGeometry,
            Width = 12,
            Height = 12,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center,
            StrokeThickness = 1.4,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Cursor = Cursors.SizeNS,
            ToolTip = "拖动调整顺序",
        };
        grip.SetResourceReference(Shape.StrokeProperty, "TextFillColorTertiaryBrush");

        var icon = new Path
        {
            Data = Geometry.Parse(ProviderIcons.Of(key.Provider)),
            Width = 14,
            Height = 14,
            Margin = new Thickness(10, 0, 0, 0),
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = enabled ? 1.0 : QuotaDetailRows.PausedOpacity,
        };
        icon.SetResourceReference(Shape.FillProperty, "TextFillColorPrimaryBrush");
        Grid.SetColumn(icon, 1);

        var titlePanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(8, 0, 12, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(titlePanel, 2);

        var titleText = new TextBlock
        {
            Text = AiQuotaSettingsText.FormatEntryTitle(key.Provider, quota.GetEffectiveEntryLabel(key)),
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Opacity = enabled ? 1.0 : QuotaDetailRows.PausedOpacity,
        };
        titleText.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        titlePanel.Children.Add(titleText);

        if (!enabled)
        {
            var pausedText = new TextBlock
            {
                Text = "已暂停",
                FontSize = 11,
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            pausedText.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
            titlePanel.Children.Add(pausedText);
        }

        var upButton = new Button
        {
            Content = "↑",
            Width = 30,
            Height = 28,
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = index > 0,
            ToolTip = "上移",
        };
        upButton.Click += (_, _) => MoveDisplayOrderEntry(key, -1);
        Grid.SetColumn(upButton, 3);

        var downButton = new Button
        {
            Content = "↓",
            Width = 30,
            Height = 28,
            Margin = new Thickness(6, 0, 0, 0),
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = index < total - 1,
            ToolTip = "下移",
        };
        downButton.Click += (_, _) => MoveDisplayOrderEntry(key, 1);
        Grid.SetColumn(downButton, 4);

        grid.Children.Add(grip);
        grid.Children.Add(icon);
        grid.Children.Add(titlePanel);
        grid.Children.Add(upButton);
        grid.Children.Add(downButton);
        row.Child = grid;

        row.PreviewMouseLeftButtonDown += OnOrderRowPreviewMouseLeftButtonDown;
        row.PreviewMouseMove += OnOrderRowPreviewMouseMove;
        row.PreviewMouseLeftButtonUp += OnOrderRowPreviewMouseLeftButtonUp;
        row.DragOver += OnOrderRowDragOver;
        row.DragLeave += OnOrderRowDragLeave;
        row.Drop += OnOrderRowDrop;

        return row;
    }

    private void OnOrderRowPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (QuotaDetailRows.IsInteractiveElement(e.OriginalSource as DependencyObject))
        {
            _dragStartPoint = null;
            _dragSourceKey = null;
            return;
        }

        if (sender is Border { Tag: QuotaEntryKey key })
        {
            _dragStartPoint = e.GetPosition(this);
            _dragSourceKey = key;
        }
    }

    private void OnOrderRowPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _dragStartPoint = null;
        _dragSourceKey = null;
    }

    private void OnOrderRowPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed
            || _dragStartPoint is not Point start
            || _dragSourceKey is not QuotaEntryKey sourceKey
            || sender is not Border row)
        {
            return;
        }

        Point current = e.GetPosition(this);
        if (Math.Abs(current.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance
            && Math.Abs(current.X - start.X) < SystemParameters.MinimumHorizontalDragDistance)
        {
            return;
        }

        _dragStartPoint = null;
        _dragSourceKey = null;

        var data = new DataObject(DisplayOrderDragFormat, sourceKey.ToStorageKey());

        try
        {
            DragDrop.DoDragDrop(row, data, DragDropEffects.Move);
        }
        finally
        {
            ClearDragHighlight();
        }
    }

    private void OnOrderRowDragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DisplayOrderDragFormat) || sender is not Border row)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        e.Effects = DragDropEffects.Move;
        e.Handled = true;

        if (!ReferenceEquals(_dragHighlightRow, row))
        {
            ClearDragHighlight();
            _dragHighlightRow = row;
            row.SetResourceReference(Border.BorderBrushProperty, "AccentFillColorDefaultBrush");
        }
    }

    private void OnOrderRowDragLeave(object sender, DragEventArgs e)
    {
        if (ReferenceEquals(_dragHighlightRow, sender))
        {
            ClearDragHighlight();
        }
    }

    private void OnOrderRowDrop(object sender, DragEventArgs e)
    {
        ClearDragHighlight();

        if (sender is not Border { Tag: QuotaEntryKey targetKey }
            || e.Data.GetData(DisplayOrderDragFormat) is not string raw
            || !QuotaEntryKey.TryParseStorageKey(raw, out QuotaEntryKey sourceKey))
        {
            return;
        }

        e.Handled = true;

        if (sourceKey != targetKey)
        {
            ReorderDisplayOrderEntry(sourceKey, targetKey);
        }
    }

    private void ClearDragHighlight()
    {
        if (_dragHighlightRow is Border row)
        {
            row.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
            _dragHighlightRow = null;
        }
    }

    private void MoveDisplayOrderEntry(QuotaEntryKey key, int delta)
    {
        if (!_session.Settings.Island.AiQuota.MoveDisplayOrder(key, delta))
        {
            return;
        }

        ShowBridgeAction(_session.SaveAndApply());
        FillFixedProviderBox();
        RebuildDisplayOrderList();
    }

    private void ReorderDisplayOrderEntry(QuotaEntryKey sourceKey, QuotaEntryKey targetKey)
    {
        AiQuotaSettings quota = _session.Settings.Island.AiQuota;
        List<QuotaEntryKey> ordered = [.. quota.ResolveOrderedEntries(enabledOnly: false)];
        int sourceIndex = ordered.IndexOf(sourceKey);
        int targetIndex = ordered.IndexOf(targetKey);

        if (sourceIndex < 0 || targetIndex < 0 || sourceIndex == targetIndex)
        {
            return;
        }

        ordered.RemoveAt(sourceIndex);
        ordered.Insert(targetIndex, sourceKey);
        quota.SetDisplayOrder(ordered);

        UiInteractionLogger.LogInput(
            "AiQuotaPage",
            "DisplayOrder",
            string.Create(
                CultureInfo.InvariantCulture,
                $"provider={sourceKey.Provider} account={sourceKey.AccountId} from={sourceIndex} to={targetIndex}"));

        ShowBridgeAction(_session.SaveAndApply());
        FillFixedProviderBox();
        RebuildDisplayOrderList();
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

        ScriptSettingsButton.IsEnabled = _session.Coordinator?.BridgeSettingsUri is not null;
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

    private void OnScriptSettingsClick(object sender, RoutedEventArgs e)
    {
        Uri? uri = _session.Coordinator?.BridgeSettingsUri;

        if (uri is null)
        {
            ShowBridgeAction("本地桥接服务未运行，无法打开脚本设置页；请检查端口是否被占用后重试");
            return;
        }

        ShowBridgeAction(SettingsSession.TryOpenUrl(uri.AbsoluteUri)
            ? "已用默认浏览器打开脚本设置页"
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

        // 取消配对后客户端无法连接，清空排队队列、浏览器账号发现缓存并重绘卡片以恢复按钮状态。
        _session.Coordinator?.ClearBridgeRefreshQueue();
        _session.Coordinator?.ClearDiscoveredGoogleAccounts();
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
            ? $"本地桥接端口已修改为 {port.ToString(CultureInfo.InvariantCulture)}，请在浏览器扩展或脚本设置中同步修改端口"
            : "新端口未能启动监听，请检查是否被其他程序占用");
    }

    private void RebuildCards()
    {
        ProviderPanel.Children.Clear();

        AiQuotaSettings quota = _session.Settings.Island.AiQuota;
        var activeGoogleIds = new HashSet<string>(StringComparer.Ordinal);
        var activeEntryKeys = new HashSet<QuotaEntryKey>();
        int added = 0;

        foreach (QuotaAccountConfig? account in quota.Accounts)
        {
            if (account is null || account.Providers is null || account.Providers.Count == 0)
            {
                continue;
            }

            string accountId = QuotaEntryKey.NormalizeAccountId(account.Id);

            if (account.Family == QuotaAccountFamily.Google)
            {
                if (!activeGoogleIds.Add(accountId))
                {
                    continue;
                }

                GoogleAccountCard google = GetOrCreateGoogleCard(accountId);

                // 先挂入可视树再刷新，使卡片内部提示可经 Window.GetWindow 找到宿主窗口。
                ProviderPanel.Children.Add(google);
                google.Refresh();
                added++;
                continue;
            }

            foreach (QuotaProviderBinding? binding in account.Providers)
            {
                if (binding is null)
                {
                    continue;
                }

                QuotaEntryKey entryKey = QuotaEntryKey.Create(accountId, binding.Provider);
                if (!activeEntryKeys.Add(entryKey))
                {
                    continue;
                }

                ProviderCard card = GetOrCreateCard(entryKey);
                ProviderPanel.Children.Add(card);
                card.Refresh();
                added++;
            }
        }

        string[] staleGoogleIds = [.. _googleCards.Keys.Where(id => !activeGoogleIds.Contains(id))];
        foreach (string staleId in staleGoogleIds)
        {
            if (_googleCards.Remove(staleId, out GoogleAccountCard? staleGoogle))
            {
                DetachGoogleCard(staleGoogle);
            }
        }

        QuotaEntryKey[] staleEntries = [.. _cards.Keys.Where(key => !activeEntryKeys.Contains(key))];
        foreach (QuotaEntryKey staleKey in staleEntries)
        {
            if (_cards.Remove(staleKey, out ProviderCard? staleCard))
            {
                DetachCard(staleCard);
            }
        }

        EmptyStateCard.Visibility = added == 0 ? Visibility.Visible : Visibility.Collapsed;
        RebuildDisplayOrderList();
        FillFixedProviderBox();
    }

    private GoogleAccountCard GetOrCreateGoogleCard(string accountId)
    {
        if (_googleCards.TryGetValue(accountId, out GoogleAccountCard? existing))
        {
            return existing;
        }

        var card = new GoogleAccountCard(accountId, _session);
        card.EnabledChanged += OnCardEnabledChanged;
        card.AccountRemoved += OnGoogleAccountRemoved;
        card.ScopesChanged += OnGoogleScopesChanged;
        _googleCards.Add(accountId, card);
        return card;
    }

    private ProviderCard GetOrCreateCard(QuotaEntryKey entryKey)
    {
        if (_cards.TryGetValue(entryKey, out ProviderCard? existing))
        {
            return existing;
        }

        var card = new ProviderCard(entryKey, AiQuotaSettingsText.ProviderName(entryKey.Provider), _session);
        card.EnabledChanged += OnCardEnabledChanged;
        card.AccountRemoved += OnCardAccountRemoved;
        _cards.Add(entryKey, card);
        return card;
    }

    private void RefreshAllCards()
    {
        foreach (ProviderCard card in _cards.Values)
        {
            card.Refresh();
        }

        foreach (GoogleAccountCard google in _googleCards.Values)
        {
            google.Refresh();
        }
    }

    private void DetachCard(ProviderCard card)
    {
        card.EnabledChanged -= OnCardEnabledChanged;
        card.AccountRemoved -= OnCardAccountRemoved;
        card.Detach();
    }

    private void DetachGoogleCard(GoogleAccountCard google)
    {
        google.EnabledChanged -= OnCardEnabledChanged;
        google.AccountRemoved -= OnGoogleAccountRemoved;
        google.ScopesChanged -= OnGoogleScopesChanged;
        google.Detach();
    }

    private void OnCardEnabledChanged(object? sender, EventArgs e)
    {
        if (!_session.IsClosed)
        {
            RefreshAllCards();
            RebuildDisplayOrderList();
        }
    }

    private void OnGoogleAccountRemoved(object? sender, EventArgs e)
    {
        if (_session.IsClosed)
        {
            return;
        }

        if (sender is GoogleAccountCard google)
        {
            DetachGoogleCard(google);
            _googleCards.Remove(google.AccountId);
        }

        RebuildCards();
    }

    private void OnGoogleScopesChanged(object? sender, GoogleScopesChangedEventArgs e)
    {
        if (_session.IsClosed)
        {
            return;
        }

        RebuildCards();

        if (e.AddedEntries.Count > 0
            && _googleCards.TryGetValue(e.AccountId, out GoogleAccountCard? googleCard))
        {
            googleCard.QueueFirstRefresh(e.AddedEntries.Select(entry => entry.Provider));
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

        RebuildCards();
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

        var googleByAccount = new Dictionary<string, List<AiQuotaProviderKind>>(StringComparer.Ordinal);

        foreach (QuotaEntryKey entry in dialog.AddedEntries)
        {
            if (AiQuotaSettingsText.IsGoogleProvider(entry.Provider))
            {
                if (!googleByAccount.TryGetValue(entry.AccountId, out List<AiQuotaProviderKind>? providers))
                {
                    providers = [];
                    googleByAccount[entry.AccountId] = providers;
                }

                providers.Add(entry.Provider);
                continue;
            }

            if (_cards.TryGetValue(entry, out ProviderCard? card))
            {
                _ = card.RefreshAsync();
            }
        }

        foreach (KeyValuePair<string, List<AiQuotaProviderKind>> pair in googleByAccount)
        {
            if (_googleCards.TryGetValue(pair.Key, out GoogleAccountCard? googleCard))
            {
                googleCard.QueueFirstRefresh(pair.Value);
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
        RefreshAllCards();
    }
}
