using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Shapes;
using System.Windows.Threading;
using Pawland.Core.AiQuota.Bridge;
using Pawland.Core.Capsules;
using Pawland.Core.Security;
using Pawland.Core.Settings;

namespace Pawland.App.SettingsUi;

/// <summary>
/// 模型用量设置页
/// </summary>
internal sealed partial class AiQuotaPage : UserControl, ISettingsPage
{
    private readonly SettingsSession _session;
    private readonly Dictionary<AiQuotaProviderKind, ProviderCard> _cards = [];
    private readonly DispatcherTimer _updateIntervalTimer;
    private readonly DispatcherTimer _carouselIntervalTimer;
    private readonly DispatcherTimer _bridgeHeartbeatTimer;

    private GoogleAccountCard? _googleCard;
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

        FillFixedProviderBox();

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

        AiQuotaCapsuleSwitch.IsChecked = _session.Settings.Island.AiQuota.Enabled;

        // 脚本推送频繁触发重绘，避免覆盖用户正在编辑的端口输入。
        if (!BridgePortBox.IsKeyboardFocusWithin)
        {
            BridgePortBox.Text = _session.Settings.Island.AiQuota.BridgePort.ToString(CultureInfo.InvariantCulture);
        }

        if (!UpdateIntervalSlider.IsMouseCaptureWithin)
        {
            UpdateIntervalSlider.Value = Math.Clamp(
                _session.Settings.Island.AiQuota.StaggeredPollIntervalMinutes,
                AiQuotaSettings.MinStaggeredPollIntervalMinutes,
                AiQuotaSettings.MaxStaggeredPollIntervalMinutes);
        }

        AiQuotaSettings quota = _session.Settings.Island.AiQuota;

        DisplayStyleRingsOption.IsChecked = quota.DisplayStyle == AiQuotaDisplayStyle.DualRing;
        DisplayStyleNumericOption.IsChecked = quota.DisplayStyle == AiQuotaDisplayStyle.Numeric;

        DisplayModeCarouselOption.IsChecked = quota.CapsuleDisplayMode == AiQuotaCapsuleDisplayMode.SingleCarousel;
        DisplayModeSpreadOption.IsChecked = quota.CapsuleDisplayMode == AiQuotaCapsuleDisplayMode.AllSpread;

        SettingsWindow.SelectComboItemByTag(CarouselModeBox, quota.CarouselMode);
        SettingsWindow.SelectComboItemByTag(FixedProviderBox, quota.FixedCarouselProvider);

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

        foreach (ProviderCard card in _cards.Values)
        {
            DetachCard(card);
        }

        DetachGoogleCard();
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
        ShowBridgeAction(_session.SaveAndApply());
    }

    private void OnFixedProviderChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || !SettingsWindow.TryParseTag(FixedProviderBox.SelectedItem, out AiQuotaProviderKind kind))
        {
            return;
        }

        _session.Settings.Island.AiQuota.FixedCarouselProvider = kind;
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
        FixedProviderBox.Items.Clear();

        foreach (AiQuotaProviderKind kind in AiQuotaSettingsText.ProviderDisplayOrder)
        {
            FixedProviderBox.Items.Add(new ComboBoxItem
            {
                Content = AiQuotaSettingsText.ProviderName(kind),
                Tag = kind.ToString(),
            });
        }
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
            ? "已打开配对页，篡改猴脚本会自动读取配对码完成配对"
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

        // 取消配对后脚本无法连接，清空排队队列并重绘卡片以立即恢复刷新按钮。
        _session.Coordinator?.ClearBridgeRefreshQueue();
        UpdateBridgeStatus();
        RefreshAllCards();

        ShowBridgeAction("已取消配对，脚本下次请求将提示重新配对；点击「一键配对」即可重新接入");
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
        string? error = _session.SaveAndApply();

        if (!string.IsNullOrEmpty(error))
        {
            ShowBridgeAction(error);
            return;
        }

        BridgePortBox.Text = port.ToString(CultureInfo.InvariantCulture);
        UpdateBridgeStatus();

        ShowBridgeAction(_session.Coordinator?.BridgeServer is { IsRunning: true }
            ? $"本地桥接端口已修改为 {port.ToString(CultureInfo.InvariantCulture)}，请在脚本设置页同步修改端口"
            : "新端口未能启动监听，请检查是否被其他程序占用");
    }

    private void RebuildCards()
    {
        ProviderPanel.Children.Clear();

        int added = 0;

        if (_session.Settings.Island.AiQuota.HasAnyAttachedGoogleProvider())
        {
            GoogleAccountCard google = GetOrCreateGoogleCard();

            // 先挂入可视树再刷新，使卡片内部提示可经 Window.GetWindow 找到宿主窗口。
            ProviderPanel.Children.Add(google);
            google.Refresh();
            added++;
        }

        foreach (AiQuotaProviderKind kind in AiQuotaSettingsText.ProviderDisplayOrder)
        {
            if (AiQuotaSettingsText.IsGoogleProvider(kind) || !HasAccount(kind))
            {
                continue;
            }

            ProviderCard card = GetOrCreateCard(kind);
            ProviderPanel.Children.Add(card);
            card.Refresh();
            added++;
        }

        EmptyStateCard.Visibility = added == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool HasAccount(AiQuotaProviderKind kind)
    {
        AiQuotaSettings quota = _session.Settings.Island.AiQuota;

        if (quota.IsProviderAttached(kind) || quota.IsProviderEnabled(kind))
        {
            return true;
        }

        return kind == AiQuotaProviderKind.OpenCodeGo
            && _session.HasSavedSecret(SecretSlots.OpenCodeGoApiKey);
    }

    private GoogleAccountCard GetOrCreateGoogleCard()
    {
        if (_googleCard is { } existing)
        {
            return existing;
        }

        var card = new GoogleAccountCard(_session);
        card.EnabledChanged += OnCardEnabledChanged;
        card.AccountRemoved += OnGoogleAccountRemoved;
        card.ScopesChanged += OnGoogleScopesChanged;
        _googleCard = card;
        return card;
    }

    private ProviderCard GetOrCreateCard(AiQuotaProviderKind kind)
    {
        if (_cards.TryGetValue(kind, out ProviderCard? existing))
        {
            return existing;
        }

        var card = new ProviderCard(kind, AiQuotaSettingsText.ProviderName(kind), _session);
        card.EnabledChanged += OnCardEnabledChanged;
        card.AccountRemoved += OnCardAccountRemoved;
        _cards.Add(kind, card);
        return card;
    }

    private void RefreshAllCards()
    {
        foreach (ProviderCard card in _cards.Values)
        {
            card.Refresh();
        }

        _googleCard?.Refresh();
    }

    private void DetachCard(ProviderCard card)
    {
        card.EnabledChanged -= OnCardEnabledChanged;
        card.AccountRemoved -= OnCardAccountRemoved;
        card.Detach();
    }

    private void DetachGoogleCard()
    {
        if (_googleCard is not { } google)
        {
            return;
        }

        google.EnabledChanged -= OnCardEnabledChanged;
        google.AccountRemoved -= OnGoogleAccountRemoved;
        google.ScopesChanged -= OnGoogleScopesChanged;
        google.Detach();
        _googleCard = null;
    }

    private void OnCardEnabledChanged(object? sender, EventArgs e)
    {
        if (!_session.IsClosed)
        {
            RefreshAllCards();
        }
    }

    private void OnGoogleAccountRemoved(object? sender, EventArgs e)
    {
        if (_session.IsClosed)
        {
            return;
        }

        DetachGoogleCard();
        RebuildCards();
    }

    private void OnGoogleScopesChanged(object? sender, GoogleScopesChangedEventArgs e)
    {
        if (_session.IsClosed)
        {
            return;
        }

        RebuildCards();

        if (e.AddedProviders.Count > 0)
        {
            _googleCard?.QueueFirstRefresh(e.AddedProviders);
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
            _cards.Remove(card.Kind);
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

        // 即使未新增来源，仅改备注或摘除子服务时也需刷新列表展示。
        Refresh();

        var googleAdded = new List<AiQuotaProviderKind>();

        foreach (AiQuotaProviderKind kind in dialog.AddedProviders)
        {
            if (AiQuotaSettingsText.IsGoogleProvider(kind))
            {
                googleAdded.Add(kind);
                continue;
            }

            if (_cards.TryGetValue(kind, out ProviderCard? card))
            {
                _ = card.RefreshAsync();
            }
        }

        if (googleAdded.Count > 0)
        {
            _googleCard?.QueueFirstRefresh(googleAdded);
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
