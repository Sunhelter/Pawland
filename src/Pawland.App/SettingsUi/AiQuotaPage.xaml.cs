using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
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
    private readonly SettingsSession _session;
    private readonly Dictionary<QuotaEntryKey, ProviderCard> _cards = [];
    private readonly ProviderCardDragController _dragController;
    private readonly DispatcherTimer _updateIntervalTimer;
    private readonly DispatcherTimer _carouselIntervalTimer;
    private readonly DispatcherTimer _bridgeHeartbeatTimer;

    private bool _deferredSessionUpdate;
    private bool _loading = true;

    public AiQuotaPage(SettingsSession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        InitializeComponent();

        _session = session;
        _session.Updated += OnSessionUpdated;
        _dragController = new ProviderCardDragController(
            ProviderPanel,
            () => ProviderCardDragController.FindParentScrollViewer(ProviderPanel),
            ReorderCardByIndex,
            OnCardDragStateChanged,
            () => _cards.Count > 1);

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
        _dragController.CancelDrag();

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

        bool carousel = quota.CapsuleDisplayMode == AiQuotaCapsuleDisplayMode.SingleCarousel;
        bool timed = carousel && quota.CarouselMode == AiQuotaCarouselMode.Timed;
        bool fixedSource = carousel && quota.CarouselMode == AiQuotaCarouselMode.Fixed;

        CarouselModeDivider.Visibility = carousel ? Visibility.Visible : Visibility.Collapsed;
        CarouselModeRow.Visibility = carousel ? Visibility.Visible : Visibility.Collapsed;
        CarouselIntervalDivider.Visibility = timed ? Visibility.Visible : Visibility.Collapsed;
        CarouselIntervalRow.Visibility = timed ? Visibility.Visible : Visibility.Collapsed;
        FixedProviderDivider.Visibility = fixedSource ? Visibility.Visible : Visibility.Collapsed;
        FixedProviderRow.Visibility = fixedSource ? Visibility.Visible : Visibility.Collapsed;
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

    private void OnCardDragStateChanged(bool dragging)
    {
        if (!dragging && _deferredSessionUpdate && !_session.IsClosed)
        {
            _deferredSessionUpdate = false;
            ApplySessionCardUpdate();
        }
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
        _dragController.CancelDrag();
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
        card.IslandVisibilityChanged += OnCardIslandVisibilityChanged;
        card.AccountRemoved += OnCardAccountRemoved;
        _dragController.AttachCard(card);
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
        card.IslandVisibilityChanged -= OnCardIslandVisibilityChanged;
        card.AccountRemoved -= OnCardAccountRemoved;
        _dragController.DetachCard(card);
        card.Detach();
    }

    private void OnCardIslandVisibilityChanged(object? sender, EventArgs e)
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

        if (_dragController.IsDragging)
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
