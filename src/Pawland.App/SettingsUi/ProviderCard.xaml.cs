using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Pawland.App.Capsules;
using Pawland.App.Diagnostics;
using Pawland.App.Shell;
using Pawland.Core.Capsules;
using Pawland.Core.Security;
using Pawland.Core.Settings;

namespace Pawland.App.SettingsUi;

/// <summary>
/// 单个模型用量来源卡片
/// </summary>
internal sealed partial class ProviderCard : UserControl
{
    private readonly SettingsSession _session;
    private readonly QuotaEntryKey _entryKey;
    private readonly BridgeCountdownTimer _countdown;

    // 点击「立即刷新」时的同步基线版本；返回结果后版本变化即恢复按钮。
    private long? _pendingRevision;
    private string? _lastNotice;
    private bool _loading = true;
    private bool _refreshing;
    private bool _expanded;

    public ProviderCard(QuotaEntryKey entryKey, string title, SettingsSession session)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(session);

        InitializeComponent();

        _entryKey = QuotaEntryKey.Create(entryKey.AccountId, entryKey.Provider);
        _session = session;
        _countdown = new BridgeCountdownTimer(
            RefreshButton,
            () => _session.IsClosed,
            () => IsPending,
            BuildQueueButtonText,
            UpdateActionState);

        NameText.Text = BuildTitle(title);
        IconPath.Data = Geometry.Parse(ProviderIcons.Of(_entryKey.Provider));
        CredentialButton.Content = _entryKey.Provider == AiQuotaProviderKind.OpenCodeGo ? "清除 API Key" : "移除账号";
        CredentialButton.ToolTip = _entryKey.Provider == AiQuotaProviderKind.OpenCodeGo
            ? "清除已保存的 API Key，并从「已接入账号」中移除该账号"
            : "停止同步该账号、清除本地额度数据，并从「已接入账号」中移除";

        QuotaDetailRows.ApplyExpanded(DetailPanel, ExpandGlyph, ExpandButton, _expanded);

        Refresh();
        _loading = false;
    }

    internal event EventHandler? EnabledChanged;

    internal event EventHandler? AccountRemoved;

    internal QuotaEntryKey EntryKey => _entryKey;

    internal AiQuotaProviderKind Kind => _entryKey.Provider;

    internal string DiagnosticContext => $"provider={_entryKey.Provider} account={_entryKey.AccountId}";

    private bool IsPending
    {
        get
        {
            if (_pendingRevision is not long baseline || _session.Coordinator is not { } coordinator)
            {
                return false;
            }

            if (coordinator.GetSyncRevision(_entryKey) != baseline)
            {
                return false;
            }

            return _entryKey.Provider == AiQuotaProviderKind.OpenCodeGo || coordinator.IsBridgeRefreshQueued(_entryKey);
        }
    }

    /// <summary>
    /// 按最新配置与快照重绘卡片
    /// </summary>
    public void Refresh()
    {
        bool wasLoading = _loading;
        _loading = true;

        AiQuotaSettings quota = _session.Settings.Island.AiQuota;
        bool enabled = quota.IsEntryEnabled(_entryKey);

        EnableCheck.IsChecked = enabled;
        NameText.Text = BuildTitle(AiQuotaSettingsText.ProviderName(_entryKey.Provider));

        // 不按开关过滤快照，关闭后仍保留上次数据供过期样式展示。
        AiQuotaSnapshot? snapshot = _session.Coordinator?.FindSnapshot(_entryKey);
        DateTimeOffset now = DateTimeOffset.Now;
        bool hasSyncError = AiQuotaSettingsText.HasSyncError(snapshot);
        bool expired = snapshot is not null && (!snapshot.Succeeded || snapshot.IsExpiredAt(now));

        UpdatedText.Text = AiQuotaSettingsText.FormatSyncFooter(_entryKey.Provider, snapshot, now);
        UpdatedText.SetResourceReference(
            TextBlock.ForegroundProperty,
            enabled && (expired || hasSyncError) ? "QuotaToneCautionTextBrush" : "TextFillColorSecondaryBrush");
        SubtitleText.Text = BuildSubtitle(snapshot, enabled, now);

        UpdateErrorBanner(snapshot, enabled, hasSyncError);

        PublishNotice(enabled ? BuildNotice(snapshot, now) : string.Empty);

        double baseOpacity = enabled ? 1.0 : QuotaDetailRows.PausedOpacity;
        QuotaPanel.Opacity = !enabled ? QuotaDetailRows.PausedOpacity : expired || hasSyncError ? 0.72 : 1.0;
        SubtitleText.Opacity = baseOpacity;
        UpdatedText.Opacity = baseOpacity;
        IconPath.Opacity = baseOpacity;

        QuotaDetailRows.Fill(QuotaPanel, snapshot);
        UpdateActionState();
        _countdown.Sync(IsPending && _entryKey.Provider != AiQuotaProviderKind.OpenCodeGo);

        _loading = wasLoading;
    }

    /// <summary>
    /// 触发本来源手动刷新或入队
    /// </summary>
    public async Task RefreshAsync()
    {
        if (_entryKey.Provider != AiQuotaProviderKind.OpenCodeGo)
        {
            QueueBridgeRefresh();
            return;
        }

        if (_refreshing)
        {
            return;
        }

        await RefreshCoreAsync();
    }

    /// <summary>
    /// 停表解绑并清理内部控件引用
    /// </summary>
    public void Detach()
    {
        _countdown.Detach();
        QuotaPanel.Children.Clear();
    }

    private void QueueBridgeRefresh()
    {
        if (_session.Coordinator is not { } coordinator)
        {
            return;
        }

        if (coordinator.BridgeServer is not { IsRunning: true })
        {
            PublishNotice(QuotaDetailRows.BridgeDownNotice, force: true);
            return;
        }

        _pendingRevision = coordinator.GetSyncRevision(_entryKey);
        coordinator.RequestBridgeRefresh(_entryKey);
        Refresh();
    }

    private async Task RefreshCoreAsync()
    {
        if (_session.Coordinator is not { } coordinator)
        {
            return;
        }

        _refreshing = true;
        _pendingRevision = coordinator.GetSyncRevision(_entryKey);
        UpdateActionState();
        PublishNotice("正在使用已保存的 API Key 查询额度…", force: true);

        try
        {
            await coordinator.RefreshEntryAsync(_entryKey, _session.Token);
        }
        catch (OperationCanceledException)
        {
            // 窗口关闭时的正常取消。
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!_session.IsClosed)
            {
                PublishNotice($"刷新失败：{ex.Message}", force: true);
            }
        }
        finally
        {
            _refreshing = false;
            _pendingRevision = null;

            if (!_session.IsClosed)
            {
                Refresh();
            }
        }
    }

    private void PublishNotice(string notice, bool force = false)
        => QuotaDetailRows.PublishNotice(this, notice, force, ref _lastNotice);

    private string BuildNotice(AiQuotaSnapshot? snapshot, DateTimeOffset now)
    {
        if (!AiQuotaSettingsText.HasSyncError(snapshot))
        {
            return string.Empty;
        }

        string status = AiQuotaSettingsText.FormatSyncStatus(_entryKey.Provider, snapshot, now);
        return status.Length > 0 ? status : AiQuotaSettingsText.FormatCardError(snapshot);
    }

    private void UpdateErrorBanner(AiQuotaSnapshot? snapshot, bool enabled, bool hasSyncError)
    {
        if (!enabled || !hasSyncError)
        {
            ErrorText.Text = string.Empty;
            ReauthButton.Visibility = Visibility.Collapsed;
            ErrorBanner.Visibility = Visibility.Collapsed;
            return;
        }

        ErrorText.Text = AiQuotaSettingsText.FormatCardError(snapshot);
        ReauthButton.Visibility = AiQuotaSettingsText.GetReauthUrl(_entryKey.Provider) is not null
            ? Visibility.Visible
            : Visibility.Collapsed;
        ErrorBanner.Visibility = Visibility.Visible;
    }

    private string BuildTitle(string title)
    {
        string label = _session.Settings.Island.AiQuota.GetEffectiveEntryLabel(_entryKey);
        return label.Length == 0 ? title : string.Concat(title, " · ", label);
    }

    private string BuildSubtitle(AiQuotaSnapshot? snapshot, bool enabled, DateTimeOffset now)
    {
        string summary = AiQuotaSettingsText.FormatWindowSummary(snapshot);

        if (enabled && AiQuotaSettingsText.HasSyncError(snapshot))
        {
            string time = snapshot!.FetchedAt != default
                ? AiQuotaSettingsText.FormatTimestamp(snapshot.FetchedAt, now)
                : string.Empty;
            string failureTag = time.Length > 0 ? $"缓存于 {time} · 同步失败" : "同步失败";
            return summary.Length > 0 ? string.Concat(summary, " · ", failureTag) : failureTag;
        }

        if (enabled && snapshot is not null && snapshot.IsExpiredAt(now))
        {
            string time = snapshot.FetchedAt != default
                ? AiQuotaSettingsText.FormatTimestamp(snapshot.FetchedAt, now)
                : string.Empty;
            string staleTag = time.Length > 0 ? $"缓存于 {time} · 数据已过期" : "数据已过期";
            return summary.Length > 0 ? string.Concat(summary, " · ", staleTag) : staleTag;
        }

        return summary.Length > 0
            ? summary
            : CapsuleSummary.IsBalanceProvider(_entryKey.Provider) ? "余额 / 积分" : "额度百分比";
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
        UiInteractionLogger.LogClick("ProviderCard", "card-toggle", $"{DiagnosticContext} expanded={_expanded}");
    }

    private void UpdateActionState()
    {
        bool enabled = _session.Settings.Island.AiQuota.IsEntryEnabled(_entryKey);
        bool pending = IsPending;

        RefreshButton.IsEnabled = enabled && !_refreshing && !pending && _session.Coordinator is not null;
        RefreshButton.Content = pending && _entryKey.Provider != AiQuotaProviderKind.OpenCodeGo
            ? BuildQueueButtonText()
            : _refreshing ? "刷新中…" : "立即刷新";
        CredentialButton.IsEnabled = !_refreshing && _session.Composition is not null;
    }

    private string BuildQueueButtonText()
        => QuotaDetailRows.FormatQueueButtonText(
            _session.Coordinator,
            _session.Coordinator?.IsBridgeRefreshAwaitingPlan(_entryKey) == true);

    private void OnEnableChanged(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        bool enabled = EnableCheck.IsChecked == true;

        if (!_session.Settings.Island.AiQuota.SetEntryEnabled(_entryKey, enabled))
        {
            return;
        }

        _session.SaveAndApply();
        Refresh();
        EnabledChanged?.Invoke(this, EventArgs.Empty);

        if (enabled)
        {
            _ = RefreshAsync();
        }
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = RefreshAsync();

    private void OnReauthClick(object sender, RoutedEventArgs e)
    {
        string? url = AiQuotaSettingsText.GetReauthUrl(_entryKey.Provider);
        if (url is null)
        {
            return;
        }

        UiInteractionLogger.LogClick("ProviderCard", "reauth", $"{DiagnosticContext} url={url}");

        string hint = SettingsSession.TryOpenUrl(url)
            ? "已在浏览器中打开登录页，完成登录后请点击「立即刷新」"
            : $"无法自动打开浏览器，请手动访问 {url}";
        SettingsWindow.TryShowHint(this, hint);
    }

    private void OnCredentialClick(object sender, RoutedEventArgs e)
    {
        if (_session.Composition is not { } composition)
        {
            return;
        }

        if (_entryKey.Provider == AiQuotaProviderKind.OpenCodeGo)
        {
            try
            {
                composition.Secrets.Delete(SecretSlots.OpenCodeGoApiKeyFor(_entryKey.AccountId));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                PublishNotice($"清除失败：{ex.Message.TrimEnd('。')}", force: true);
                return;
            }
        }

        AiQuotaSettings quota = _session.Settings.Island.AiQuota;
        quota.RemoveAccount(AiQuotaSettings.FamilyOf(_entryKey.Provider), _entryKey.AccountId);
        _session.SaveAndApply();

        _session.Coordinator?.ForgetEntry(_entryKey);
        AccountRemoved?.Invoke(this, EventArgs.Empty);
    }
}
