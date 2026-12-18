using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Pawland.App.Capsules;
using Pawland.App.Diagnostics;
using Pawland.App.Shell;
using Pawland.Core.Capsules;
using Pawland.Core.Settings;

namespace Pawland.App.SettingsUi;

/// <summary>
/// Google 账号聚合卡片
/// </summary>
internal sealed partial class GoogleAccountCard : UserControl
{
    private readonly string _accountId;
    private readonly SettingsSession _session;
    private readonly Dictionary<AiQuotaProviderKind, long> _pendingRevisions = [];
    private readonly BridgeCountdownTimer _countdown;

    private string? _lastNotice;
    private AiQuotaProviderKind? _failedProvider;
    private bool _loading = true;
    private bool _expanded;
    private bool _bridgeDown;

    public GoogleAccountCard(string accountId, SettingsSession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        InitializeComponent();

        _accountId = QuotaEntryKey.NormalizeAccountId(accountId);
        _session = session;
        _countdown = new BridgeCountdownTimer(
            RefreshButton,
            () => _session.IsClosed,
            () => IsPending,
            BuildQueueButtonText,
            Refresh);

        BuildGoogleIcon();
        QuotaDetailRows.ApplyExpanded(DetailPanel, ExpandGlyph, ExpandButton, _expanded);
        Refresh();

        _loading = false;
    }

    internal event EventHandler? EnabledChanged;

    internal event EventHandler? AccountRemoved;

    internal event EventHandler<GoogleScopesChangedEventArgs>? ScopesChanged;

    internal string AccountId => _accountId;

    internal string DiagnosticContext => $"provider=Google account={_accountId}";

    private bool IsPending => _pendingRevisions.Keys.Any(IsProviderPending);

    /// <summary>
    /// 按最新配置与各子产品快照重绘卡片
    /// </summary>
    public void Refresh()
    {
        bool wasLoading = _loading;
        _loading = true;

        AiQuotaSettings quota = _session.Settings.Island.AiQuota;
        QuotaAccountConfig? account = quota.FindAccount(QuotaAccountFamily.Google, _accountId);
        IReadOnlyList<AiQuotaProviderKind> attached =
        [
            .. AiQuotaSettingsText.GoogleProviders.Where(kind => quota.IsEntryAttached(EntryKey(kind))),
        ];
        Dictionary<AiQuotaProviderKind, AiQuotaSnapshot> snapshots = SnapshotsOf(attached);

        bool enabled = attached.Any(kind => quota.IsEntryEnabled(EntryKey(kind)));
        DateTimeOffset now = DateTimeOffset.Now;
        bool anyCaution = HasAnyCautionSnapshot(attached, snapshots, quota, now);

        EnableCheck.IsChecked = enabled;
        NameText.Text = AiQuotaSettingsText.FormatGoogleTitle(ResolveTitleLabel(quota, account));
        SubtitleText.Text = BuildSubtitle(attached, snapshots, quota, enabled, now);
        UpdatedText.Text = AiQuotaSettingsText.FormatGoogleFooter(attached, snapshots, now);
        UpdatedText.SetResourceReference(
            TextBlock.ForegroundProperty,
            enabled && anyCaution ? "QuotaToneCautionTextBrush" : "TextFillColorSecondaryBrush");

        UpdateErrorBanner(attached, snapshots, quota, account);
        BuildProviderBlocks(attached, snapshots, now);

        double staleOpacity = enabled ? 1.0 : QuotaDetailRows.PausedOpacity;
        SubtitleText.Opacity = staleOpacity;
        GoogleIconCanvas.Opacity = staleOpacity;
        UpdatedText.Opacity = staleOpacity;
        EnableCheck.ToolTip = enabled
            ? "关闭后暂停同步整个 Google 账号，卡片保留上次数据"
            : "打开后按子产品开关恢复同步";

        if (_bridgeDown && _session.Coordinator?.BridgeServer is { IsRunning: true })
        {
            _bridgeDown = false;
        }

        UpdateActionState(attached, enabled);
        _countdown.Sync(IsPending);
        PublishNotice(_bridgeDown ? QuotaDetailRows.BridgeDownNotice : BuildNotice(attached, snapshots, now));

        _loading = wasLoading;
    }

    /// <summary>
    /// 停表解绑并清理内部状态
    /// </summary>
    public void Detach()
    {
        _countdown.Detach();
        ProviderPanel.Children.Clear();
        _pendingRevisions.Clear();
        _failedProvider = null;
    }

    /// <summary>
    /// 将新接入的子产品排入首刷更新队列
    /// </summary>
    public void QueueFirstRefresh(IEnumerable<AiQuotaProviderKind> kinds)
    {
        ArgumentNullException.ThrowIfNull(kinds);

        _bridgeDown = !QueueRefresh(kinds);

        if (_bridgeDown)
        {
            ReportBridgeDown();
        }

        Refresh();
    }

    private QuotaEntryKey EntryKey(AiQuotaProviderKind kind) => QuotaEntryKey.Create(_accountId, kind);

    private static string ResolveTitleLabel(AiQuotaSettings quota, QuotaAccountConfig? account)
    {
        if (account is not null && !string.IsNullOrWhiteSpace(account.Label))
        {
            return account.Label.Trim();
        }

        string masked = QuotaDetailRows.MaskEmail(account?.GoogleEmail);
        if (masked.Length > 0)
        {
            return masked;
        }

        if (quota.GetAccounts(QuotaAccountFamily.Google).Count > 1 && account?.GoogleAuthUser is int authUser)
        {
            return string.Create(CultureInfo.InvariantCulture, $"槽位 {authUser}");
        }

        return string.Empty;
    }

    private void BuildGoogleIcon()
    {
        GoogleIconCanvas.Children.Clear();

        foreach (ProviderIconLayer layer in ProviderIcons.GoogleBrand)
        {
            GoogleIconCanvas.Children.Add(new Path
            {
                Data = Geometry.Parse(layer.Data),
                Fill = layer.Fill,
                Stretch = Stretch.None,
            });
        }
    }

    private Dictionary<AiQuotaProviderKind, AiQuotaSnapshot> SnapshotsOf(IReadOnlyList<AiQuotaProviderKind> attached)
    {
        var snapshots = new Dictionary<AiQuotaProviderKind, AiQuotaSnapshot>(attached.Count);

        foreach (AiQuotaProviderKind kind in attached)
        {
            if (_session.Coordinator?.FindSnapshot(EntryKey(kind)) is AiQuotaSnapshot snapshot)
            {
                snapshots[kind] = snapshot;
            }
        }

        return snapshots;
    }

    private void BuildProviderBlocks(
        IReadOnlyList<AiQuotaProviderKind> attached,
        Dictionary<AiQuotaProviderKind, AiQuotaSnapshot> snapshots,
        DateTimeOffset now)
    {
        ProviderPanel.Children.Clear();

        AiQuotaSettings quota = _session.Settings.Island.AiQuota;

        for (int index = 0; index < attached.Count; index++)
        {
            AiQuotaProviderKind kind = attached[index];
            bool enabled = quota.IsEntryEnabled(EntryKey(kind));

            if (index > 0)
            {
                var divider = new Border { Margin = new Thickness(0, 0, 0, 12) };
                divider.SetResourceReference(FrameworkElement.StyleProperty, "SettingsDividerStyle");
                ProviderPanel.Children.Add(divider);
            }

            var block = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            block.Children.Add(BuildProviderHeader(kind, enabled));

            snapshots.TryGetValue(kind, out AiQuotaSnapshot? snapshot);
            bool hasSyncError = AiQuotaSettingsText.HasSyncError(snapshot);
            bool expired = snapshot is not null && (hasSyncError || snapshot.IsExpiredAt(now));

            if (expired && snapshot is not null)
            {
                string statusText = hasSyncError
                    ? AiQuotaSettingsText.FormatBridgeIssueStatus(snapshot, now) is string issue && issue.Length > 0
                        ? issue
                        : AiQuotaSettingsText.FormatCardError(snapshot)
                    : snapshot.FetchedAt != default
                        ? $"缓存于 {AiQuotaSettingsText.FormatTimestamp(snapshot.FetchedAt, now)} · 数据已过期"
                        : "数据已过期";

                if (statusText.Length > 0)
                {
                    var status = new TextBlock
                    {
                        Text = statusText,
                        FontSize = 11,
                        Margin = new Thickness(22, 4, 0, 0),
                        TextWrapping = TextWrapping.Wrap,
                        Typography = { NumeralAlignment = FontNumeralAlignment.Tabular },
                    };
                    status.SetResourceReference(TextBlock.ForegroundProperty, "QuotaToneCautionTextBrush");
                    block.Children.Add(status);
                }
            }

            var quotaPanel = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            QuotaDetailRows.Fill(quotaPanel, snapshot);

            if (!enabled)
            {
                block.Opacity = QuotaDetailRows.PausedOpacity;
            }
            else if (expired)
            {
                quotaPanel.Opacity = 0.72;
            }

            block.Children.Add(quotaPanel);
            ProviderPanel.Children.Add(block);
        }
    }

    private Grid BuildProviderHeader(AiQuotaProviderKind kind, bool enabled)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = new Path
        {
            Data = Geometry.Parse(ProviderIcons.Of(kind)),
            Width = 14,
            Height = 14,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center,
        };
        icon.SetResourceReference(Shape.FillProperty, "TextFillColorPrimaryBrush");

        var name = new TextBlock
        {
            Text = AiQuotaSettingsText.ProviderName(kind),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        name.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        Grid.SetColumn(name, 1);

        var toggle = new ToggleButton
        {
            IsChecked = enabled,
            ToolTip = enabled ? "关闭后暂停同步该子服务，保留上次数据" : "打开后恢复同步该子服务",
        };
        AutomationProperties.SetName(toggle, $"Toggle_{kind}");
        toggle.SetResourceReference(FrameworkElement.StyleProperty, "SettingsSwitchStyle");
        toggle.Checked += (_, _) => OnProviderEnabledChanged(kind, true);
        toggle.Unchecked += (_, _) => OnProviderEnabledChanged(kind, false);
        Grid.SetColumn(toggle, 2);

        grid.Children.Add(icon);
        grid.Children.Add(name);
        grid.Children.Add(toggle);
        return grid;
    }

    private bool IsProviderPending(AiQuotaProviderKind kind)
    {
        if (!_pendingRevisions.TryGetValue(kind, out long baseline)
            || _session.Coordinator is not { } coordinator)
        {
            return false;
        }

        AiQuotaSettings quota = _session.Settings.Island.AiQuota;
        QuotaEntryKey key = EntryKey(kind);

        // 已暂停或已移除的子产品不再纳入等待计数，避免整卡刷新按钮长期禁用。
        return quota.IsEntryAttached(key)
            && quota.IsEntryEnabled(key)
            && coordinator.GetSyncRevision(key) == baseline
            && coordinator.IsBridgeRefreshQueued(key);
    }

    private void PrunePendingRevisions()
    {
        if (_pendingRevisions.Count == 0)
        {
            return;
        }

        AiQuotaSettings quota = _session.Settings.Island.AiQuota;
        AiQuotaProviderKind[] stale =
        [
            .. _pendingRevisions.Keys.Where(kind =>
            {
                QuotaEntryKey key = EntryKey(kind);
                return !quota.IsEntryAttached(key) || !quota.IsEntryEnabled(key);
            }),
        ];

        foreach (AiQuotaProviderKind kind in stale)
        {
            _pendingRevisions.Remove(kind);
        }
    }

    private void UpdateActionState(IReadOnlyList<AiQuotaProviderKind> attached, bool enabled)
    {
        PrunePendingRevisions();

        bool pending = IsPending;

        if (!pending)
        {
            _pendingRevisions.Clear();
        }

        RefreshButton.IsEnabled = enabled && !pending && _session.Coordinator is not null;
        RefreshButton.Content = pending ? BuildQueueButtonText() : "立即刷新";
        RemoveButton.IsEnabled = attached.Count > 0;
    }

    private void UpdateErrorBanner(
        IReadOnlyList<AiQuotaProviderKind> attached,
        Dictionary<AiQuotaProviderKind, AiQuotaSnapshot> snapshots,
        AiQuotaSettings quota,
        QuotaAccountConfig? account)
    {
        _failedProvider = null;

        foreach (AiQuotaProviderKind kind in attached)
        {
            if (!quota.IsEntryEnabled(EntryKey(kind))
                || !snapshots.TryGetValue(kind, out AiQuotaSnapshot? snapshot)
                || !AiQuotaSettingsText.HasSyncError(snapshot))
            {
                continue;
            }

            string error = AiQuotaSettingsText.FormatCardError(snapshot);
            string providerName = AiQuotaSettingsText.ProviderName(kind);
            ErrorText.Text = error.Contains(providerName, StringComparison.OrdinalIgnoreCase)
                ? error
                : string.Concat(providerName, "：", error);

            _failedProvider = kind;
            ReauthButton.Visibility = AiQuotaSettingsText.GetReauthUrl(kind, account?.GoogleAuthUser) is not null
                ? Visibility.Visible
                : Visibility.Collapsed;
            ErrorBanner.Visibility = Visibility.Visible;
            return;
        }

        ErrorText.Text = string.Empty;
        ReauthButton.Visibility = Visibility.Collapsed;
        ErrorBanner.Visibility = Visibility.Collapsed;
    }

    private bool HasAnyCautionSnapshot(
        IReadOnlyList<AiQuotaProviderKind> attached,
        Dictionary<AiQuotaProviderKind, AiQuotaSnapshot> snapshots,
        AiQuotaSettings quota,
        DateTimeOffset now)
    {
        foreach (AiQuotaProviderKind kind in attached)
        {
            if (quota.IsEntryEnabled(EntryKey(kind))
                && snapshots.TryGetValue(kind, out AiQuotaSnapshot? snapshot)
                && (AiQuotaSettingsText.HasSyncError(snapshot) || snapshot.IsExpiredAt(now)))
            {
                return true;
            }
        }

        return false;
    }

    private string BuildSubtitle(
        IReadOnlyList<AiQuotaProviderKind> attached,
        Dictionary<AiQuotaProviderKind, AiQuotaSnapshot> snapshots,
        AiQuotaSettings quota,
        bool enabled,
        DateTimeOffset now)
    {
        string summary = AiQuotaSettingsText.FormatGoogleSubtitle(attached, snapshots);
        if (!enabled)
        {
            return summary;
        }

        int snapshotCount = 0;
        int errorCount = 0;
        int expiredCount = 0;
        foreach (AiQuotaProviderKind kind in attached)
        {
            if (quota.IsEntryEnabled(EntryKey(kind)) && snapshots.TryGetValue(kind, out AiQuotaSnapshot? snapshot))
            {
                snapshotCount++;
                if (AiQuotaSettingsText.HasSyncError(snapshot))
                {
                    errorCount++;
                }
                else if (snapshot.IsExpiredAt(now))
                {
                    expiredCount++;
                }
            }
        }

        if (snapshotCount == 0 || (errorCount == 0 && expiredCount == 0))
        {
            return summary;
        }

        if (errorCount == snapshotCount)
        {
            DateTimeOffset? latest = AiQuotaSettingsText.FindLatestGoogleSync(attached, snapshots);
            string tag = latest is DateTimeOffset at
                ? $"缓存于 {AiQuotaSettingsText.FormatTimestamp(at, now)} · 同步失败"
                : "同步失败";
            return string.Concat(summary, " · ", tag);
        }

        if (errorCount > 0)
        {
            if (errorCount + expiredCount == snapshotCount)
            {
                DateTimeOffset? latest = AiQuotaSettingsText.FindLatestGoogleSync(attached, snapshots);
                string tag = latest is DateTimeOffset at
                    ? $"缓存于 {AiQuotaSettingsText.FormatTimestamp(at, now)} · 部分同步失败"
                    : "部分同步失败";
                return string.Concat(summary, " · ", tag);
            }

            return string.Concat(summary, " · 部分同步失败");
        }

        if (expiredCount == snapshotCount)
        {
            DateTimeOffset? latest = AiQuotaSettingsText.FindLatestGoogleSync(attached, snapshots);
            string tag = latest is DateTimeOffset at
                ? $"缓存于 {AiQuotaSettingsText.FormatTimestamp(at, now)} · 数据已过期"
                : "数据已过期";
            return string.Concat(summary, " · ", tag);
        }

        return string.Concat(summary, " · 部分数据已过期");
    }

    private string BuildNotice(
        IReadOnlyList<AiQuotaProviderKind> attached,
        Dictionary<AiQuotaProviderKind, AiQuotaSnapshot> snapshots,
        DateTimeOffset now)
    {
        AiQuotaSettings quota = _session.Settings.Island.AiQuota;

        foreach (AiQuotaProviderKind kind in attached)
        {
            if (!quota.IsEntryEnabled(EntryKey(kind))
                || IsProviderPending(kind)
                || !snapshots.TryGetValue(kind, out AiQuotaSnapshot? snapshot)
                || !AiQuotaSettingsText.HasSyncError(snapshot))
            {
                continue;
            }

            string text = AiQuotaSettingsText.FormatBridgeIssueStatus(snapshot, now);
            if (text.Length == 0)
            {
                text = AiQuotaSettingsText.FormatCardError(snapshot);
            }

            if (text.Length > 0)
            {
                return text;
            }
        }

        return string.Empty;
    }

    private void PublishNotice(string notice, bool force = false)
        => QuotaDetailRows.PublishNotice(this, notice, force, ref _lastNotice);

    private void ReportBridgeDown() => PublishNotice(QuotaDetailRows.BridgeDownNotice, force: true);

    private string BuildQueueButtonText()
    {
        bool awaitingPlan = _pendingRevisions.Keys.Any(
            kind => IsProviderPending(kind)
                && (_session.Coordinator?.IsBridgeRefreshAwaitingPlan(EntryKey(kind)) ?? false));

        return QuotaDetailRows.FormatQueueButtonText(_session.Coordinator, awaitingPlan);
    }

    private void OnExpandClick(object sender, RoutedEventArgs e)
    {
        _expanded = !_expanded;
        QuotaDetailRows.ApplyExpanded(DetailPanel, ExpandGlyph, ExpandButton, _expanded);
    }

    private void OnCardClick(object sender, MouseButtonEventArgs e)
    {
        if (QuotaDetailRows.IsInteractiveElement(e.OriginalSource as DependencyObject))
        {
            return;
        }

        _expanded = !_expanded;
        QuotaDetailRows.ApplyExpanded(DetailPanel, ExpandGlyph, ExpandButton, _expanded);
        UiInteractionLogger.LogClick("GoogleAccountCard", "card-toggle", $"{DiagnosticContext} expanded={_expanded}");
    }

    private void OnEnableChanged(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        AiQuotaSettings quota = _session.Settings.Island.AiQuota;
        bool enabled = EnableCheck.IsChecked == true;
        bool changed = false;

        foreach (AiQuotaProviderKind kind in AiQuotaSettingsText.GoogleProviders)
        {
            QuotaEntryKey key = EntryKey(kind);
            if (quota.IsEntryAttached(key))
            {
                changed |= quota.SetEntryEnabled(key, enabled);
            }
        }

        if (!changed)
        {
            return;
        }

        _pendingRevisions.Clear();
        _session.SaveAndApply();

        _bridgeDown = enabled
            && !QueueRefresh(AiQuotaSettingsText.GoogleProviders.Where(kind => quota.IsEntryEnabled(EntryKey(kind))));

        if (_bridgeDown)
        {
            ReportBridgeDown();
        }

        Refresh();
        EnabledChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnProviderEnabledChanged(AiQuotaProviderKind kind, bool enabled)
    {
        if (_loading)
        {
            return;
        }

        AiQuotaSettings quota = _session.Settings.Island.AiQuota;

        if (!quota.SetEntryEnabled(EntryKey(kind), enabled))
        {
            return;
        }

        if (!enabled)
        {
            // 停用后不再等待回传结果，清除待返回记录避免按钮持续禁用。
            _pendingRevisions.Remove(kind);
        }

        _session.SaveAndApply();

        _bridgeDown = enabled && !QueueRefresh([kind]);

        if (_bridgeDown)
        {
            ReportBridgeDown();
        }

        // 子开关变化可能联动总开关状态，需重绘整张卡片。
        Refresh();
        EnabledChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnReauthClick(object sender, RoutedEventArgs e)
    {
        if (_failedProvider is not AiQuotaProviderKind failedKind)
        {
            return;
        }

        QuotaAccountConfig? account = _session.Settings.Island.AiQuota.FindAccount(QuotaAccountFamily.Google, _accountId);
        string? url = AiQuotaSettingsText.GetReauthUrl(failedKind, account?.GoogleAuthUser);
        if (url is null)
        {
            return;
        }

        UiInteractionLogger.LogClick(
            "GoogleAccountCard",
            "reauth",
            $"{DiagnosticContext} subProvider={failedKind} url={url}");

        string hint = SettingsSession.TryOpenUrl(url)
            ? "已在浏览器中打开登录页，完成登录后请点击「立即刷新」"
            : $"无法自动打开浏览器，请手动访问 {url}";
        SettingsWindow.TryShowHint(this, hint);
    }

    private void OnManageClick(object sender, RoutedEventArgs e)
    {
        var dialog = new AddAccountDialog(_session, editGoogleAccountId: _accountId);

        if (Window.GetWindow(this) is Window owner)
        {
            dialog.Owner = owner;
        }

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        Refresh();
        ScopesChanged?.Invoke(this, new GoogleScopesChangedEventArgs(_accountId, dialog.AddedEntries));
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        AiQuotaSettings quota = _session.Settings.Island.AiQuota;
        IReadOnlyList<AiQuotaProviderKind> enabled =
        [
            .. AiQuotaSettingsText.GoogleProviders.Where(kind =>
            {
                QuotaEntryKey key = EntryKey(kind);
                return quota.IsEntryEnabled(key) && quota.IsEntryAttached(key);
            }),
        ];

        if (enabled.Count == 0)
        {
            return;
        }

        _bridgeDown = !QueueRefresh(enabled);

        if (_bridgeDown)
        {
            ReportBridgeDown();
        }

        Refresh();
    }

    private bool QueueRefresh(IEnumerable<AiQuotaProviderKind> kinds)
    {
        if (_session.Coordinator is not { BridgeServer: { IsRunning: true } } coordinator)
        {
            return false;
        }

        foreach (AiQuotaProviderKind kind in kinds)
        {
            QuotaEntryKey key = EntryKey(kind);
            _pendingRevisions[kind] = coordinator.GetSyncRevision(key);
            coordinator.RequestBridgeRefresh(key);
        }

        return true;
    }

    private void OnRemoveClick(object sender, RoutedEventArgs e)
    {
        AiQuotaSettings quota = _session.Settings.Island.AiQuota;

        if (!quota.RemoveAccount(QuotaAccountFamily.Google, _accountId))
        {
            return;
        }

        _session.SaveAndApply();
        _session.Coordinator?.ForgetAccount(QuotaAccountFamily.Google, _accountId);

        _pendingRevisions.Clear();
        AccountRemoved?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>
/// 管理服务弹窗保存事件参数
/// </summary>
internal sealed class GoogleScopesChangedEventArgs(string accountId, IReadOnlyList<QuotaEntryKey> added) : EventArgs
{
    public string AccountId { get; } = accountId;

    public IReadOnlyList<QuotaEntryKey> AddedEntries { get; } = added;
}
