using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using Pawland.App.Capsules;
using Pawland.App.Diagnostics;
using Pawland.App.Shell;
using Pawland.Core.AiQuota.Providers;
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

    public ProviderCard(QuotaEntryKey entryKey, SettingsSession session)
    {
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

        NameText.Text = AiQuotaSettingsText.ProviderName(_entryKey.Provider);
        ApplyRemoveButtonCopy();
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
    /// 控制是否展示左侧拖拽排序把手
    /// </summary>
    public void SetSortable(bool sortable)
    {
        DragHandle.Visibility = sortable ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// 切换拖拽悬停时的卡片边框高亮
    /// </summary>
    public void SetDragHighlight(bool highlighted)
    {
        CardBorder.SetResourceReference(
            Border.BorderBrushProperty,
            highlighted ? "AccentFillColorDefaultBrush" : "ControlStrokeColorDefaultBrush");
    }

    /// <summary>
    /// 判断按压源是否处于允许发起卡片拖拽的区域
    /// </summary>
    internal bool IsDragInitiationArea(DependencyObject? source)
    {
        if (DragHandle.Visibility != Visibility.Visible || QuotaDetailRows.IsInteractiveElement(source))
        {
            return false;
        }

        return IsDescendantOf(source, HeaderRow);
    }

    /// <summary>
    /// 按最新配置与快照重绘卡片
    /// </summary>
    public void Refresh()
    {
        bool wasLoading = _loading;
        _loading = true;

        AiQuotaSettings quota = _session.Settings.Island.AiQuota;
        QuotaAccountConfig? account = quota.FindAccountForEntry(_entryKey);
        bool enabled = quota.IsEntryEnabled(_entryKey);

        EnableCheck.IsChecked = enabled;
        NameText.Text = AiQuotaSettingsText.ProviderName(_entryKey.Provider);

        // 不按开关过滤快照，关闭后仍保留上次数据供过期样式展示。
        AiQuotaSnapshot? snapshot = _session.Coordinator?.FindSnapshot(_entryKey);
        DateTimeOffset now = DateTimeOffset.Now;
        bool hasSyncError = AiQuotaSettingsText.HasSyncError(snapshot);
        bool expired = snapshot is not null && (!snapshot.Succeeded || snapshot.IsExpiredAt(now));

        UpdateAccountBadge(quota);
        UpdatePaceBadge(snapshot, enabled, now);

        RingIcon.Update(
            _entryKey.Provider,
            snapshot,
            quota.DisplayStyle,
            account?.AvatarUrl,
            account?.GoogleEmail,
            _session.Composition?.Avatars,
            now);

        UpdateSummary(snapshot, quota.DisplayStyle, enabled, hasSyncError, expired, now);

        UpdatedText.Text = BuildSyncFooter(account, snapshot, now);
        UpdatedText.SetResourceReference(
            TextBlock.ForegroundProperty,
            enabled && (expired || hasSyncError) ? "QuotaToneCautionTextBrush" : "TextFillColorSecondaryBrush");

        UpdateErrorBanner(account, snapshot, enabled, hasSyncError);
        PublishNotice(enabled ? BuildNotice(snapshot, now) : string.Empty);

        double baseOpacity = enabled ? 1.0 : QuotaDetailRows.PausedOpacity;
        RingIcon.Opacity = baseOpacity;
        RingSummaryText.Opacity = baseOpacity;
        NumericPillsPanel.Opacity = baseOpacity;
        UpdatedText.Opacity = baseOpacity;
        QuotaPanel.Opacity = !enabled ? QuotaDetailRows.PausedOpacity : expired || hasSyncError ? 0.72 : 1.0;

        QuotaDetailRows.Fill(QuotaPanel, snapshot, now);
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
        RingIcon.Detach();
        QuotaPanel.Children.Clear();
        NumericPillsPanel.Children.Clear();
    }

    private void ApplyRemoveButtonCopy()
    {
        if (AiQuotaSettingsText.IsGoogleProvider(_entryKey.Provider))
        {
            CredentialButton.Content = "移除服务";
            CredentialButton.ToolTip = "停止同步该服务、清除本地额度数据，并从「已接入账号」中移除";
            return;
        }

        if (_entryKey.Provider == AiQuotaProviderKind.OpenCodeGo)
        {
            CredentialButton.Content = "清除 API Key";
            CredentialButton.ToolTip = "清除已保存的 API Key，并从「已接入账号」中移除该账号";
            return;
        }

        CredentialButton.Content = "移除账号";
        CredentialButton.ToolTip = "停止同步该账号、清除本地额度数据，并从「已接入账号」中移除";
    }

    private void UpdateAccountBadge(AiQuotaSettings quota)
    {
        string badgeText = QuotaDetailRows.ResolveDisplayAccountLabel(quota, _entryKey, out string? fullEmail);
        if (badgeText.Length == 0)
        {
            AccountBadge.Visibility = Visibility.Collapsed;
            AccountBadge.ToolTip = null;
            return;
        }

        AccountBadgeText.Text = badgeText;
        AccountBadge.ToolTip = fullEmail is not null
            && !string.Equals(badgeText, fullEmail, StringComparison.OrdinalIgnoreCase)
                ? fullEmail
                : null;
        AccountBadge.Visibility = Visibility.Visible;
    }

    private void UpdatePaceBadge(AiQuotaSnapshot? snapshot, bool enabled, DateTimeOffset now)
    {
        if (!enabled || AiQuotaSettingsText.FormatCardPaceBadge(snapshot, now) is not QuotaPaceBadge badge)
        {
            PaceBadge.Visibility = Visibility.Collapsed;
            return;
        }

        PaceBadgeText.Text = badge.Text;
        PaceBadgeText.FontWeight = badge.Level is QuotaPaceLevel.Fast or QuotaPaceLevel.Exhausted or QuotaPaceLevel.Relaxed
            ? FontWeights.Medium
            : FontWeights.Normal;
        PaceBadgeText.SetResourceReference(TextBlock.ForegroundProperty, QuotaTonePalette.PaceBadgeTextBrushKey(badge.Level));
        PaceBadge.SetResourceReference(Border.BackgroundProperty, QuotaTonePalette.PaceBadgeBackgroundBrushKey(badge.Level));
        PaceBadge.SetResourceReference(Border.BorderBrushProperty, QuotaTonePalette.PaceBadgeBorderBrushKey(badge.Level));
        PaceBadge.Visibility = Visibility.Visible;
    }

    private void UpdateSummary(
        AiQuotaSnapshot? snapshot,
        AiQuotaDisplayStyle displayStyle,
        bool enabled,
        bool hasSyncError,
        bool expired,
        DateTimeOffset now)
    {
        string? statusTag = ResolveStatusTag(snapshot, enabled, hasSyncError, expired, now);

        if (displayStyle == AiQuotaDisplayStyle.Numeric && TryBuildNumericPills(snapshot, statusTag, now))
        {
            RingSummaryText.Visibility = Visibility.Collapsed;
            NumericPillsPanel.Visibility = Visibility.Visible;
            return;
        }

        NumericPillsPanel.Children.Clear();
        NumericPillsPanel.Visibility = Visibility.Collapsed;
        RingSummaryText.Visibility = Visibility.Visible;
        BuildRingSummaryInlines(snapshot, statusTag, now);
    }

    private void BuildRingSummaryInlines(AiQuotaSnapshot? snapshot, string? statusTag, DateTimeOffset now)
    {
        RingSummaryText.Inlines.Clear();

        bool hasContent = false;
        if (snapshot is not null)
        {
            IReadOnlyList<QuotaWindow> windows = snapshot.VisibleWindows();
            if (_entryKey.Provider == AiQuotaProviderKind.WorkBuddy)
            {
                hasContent = AppendWorkBuddySummaryInlines(windows);
            }
            else if (_entryKey.Provider == AiQuotaProviderKind.StitchWeb)
            {
                hasContent = AppendStitchSummaryInlines(windows, now);
            }
            else if (_entryKey.Provider == AiQuotaProviderKind.DeepSeekWeb)
            {
                hasContent = AppendDeepSeekSummaryInlines(snapshot);
            }
            else
            {
                hasContent = AppendPercentageSummaryInlines(windows, now);
            }
        }

        if (!hasContent && statusTag is null)
        {
            AddInlineRun(
                RingSummaryText.Inlines,
                CapsuleSummary.IsBalanceProvider(_entryKey.Provider) ? "余额 / 积分" : "额度百分比",
                "TextFillColorSecondaryBrush");
            return;
        }

        if (statusTag is not null)
        {
            if (hasContent)
            {
                AddInlineRun(RingSummaryText.Inlines, " · ", "TextFillColorTertiaryBrush");
            }

            AddInlineRun(RingSummaryText.Inlines, statusTag, "QuotaToneCautionTextBrush");
        }
    }

    private bool AppendPercentageSummaryInlines(IReadOnlyList<QuotaWindow> windows, DateTimeOffset now)
    {
        int count = 0;

        foreach (QuotaWindow window in windows)
        {
            if (window?.RemainingPercent is not double remaining || !double.IsFinite(remaining))
            {
                continue;
            }

            if (count == 3)
            {
                break;
            }

            if (count > 0)
            {
                AddInlineRun(RingSummaryText.Inlines, " · ", "TextFillColorTertiaryBrush");
            }

            double used = Math.Clamp(QuotaUsage.UsedPercent(remaining) ?? 0.0, 0.0, 100.0);
            QuotaUsageTone tone = QuotaUsage.FromUsed(used);

            AddInlineRun(RingSummaryText.Inlines, string.Concat(CapsuleSummary.CompactLabel(window), " "), "TextFillColorSecondaryBrush");
            AddInlineRun(RingSummaryText.Inlines, CapsuleSummary.FormatPercent(used), QuotaTonePalette.TextBrushKey(tone), FontWeights.SemiBold);

            if (QuotaCyclePace.ElapsedPercent(window, now) is double pace && double.IsFinite(pace))
            {
                int roundedPace = (int)Math.Round(Math.Clamp(pace, 0.0, 100.0), MidpointRounding.AwayFromZero);
                AddInlineRun(
                    RingSummaryText.Inlines,
                    string.Create(CultureInfo.InvariantCulture, $"（时间 {roundedPace}%）"),
                    "TextFillColorTertiaryBrush");
            }

            count++;
        }

        return count > 0;
    }

    private bool AppendStitchSummaryInlines(IReadOnlyList<QuotaWindow> windows, DateTimeOffset now)
    {
        QuotaWindow? window = windows.FirstOrDefault(item => item is not null && item.RemainingPercent.HasValue);
        if (window is null)
        {
            return false;
        }

        double usedPercent = Math.Clamp(QuotaUsage.UsedPercent(window.RemainingPercent) ?? 0.0, 0.0, 100.0);
        QuotaUsageTone tone = QuotaUsage.FromUsed(usedPercent);
        string toneKey = QuotaTonePalette.TextBrushKey(tone);

        if (window.UsedAmount is double usedAmount
            && double.IsFinite(usedAmount)
            && window.TotalAmount is double totalAmount
            && double.IsFinite(totalAmount)
            && totalAmount > 0.0)
        {
            double remainingAmount = window.RemainingAmount is double rem && double.IsFinite(rem)
                ? Math.Max(0.0, rem)
                : Math.Max(0.0, totalAmount - usedAmount);

            AddInlineRun(RingSummaryText.Inlines, "已用 ", "TextFillColorSecondaryBrush");
            AddInlineRun(
                RingSummaryText.Inlines,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{QuotaDetailRows.FormatCreditNumber(usedAmount)} / {QuotaDetailRows.FormatCreditNumber(totalAmount)} 积分 ({CapsuleSummary.FormatPercent(usedPercent)})"),
                toneKey,
                FontWeights.SemiBold);
            AddInlineRun(
                RingSummaryText.Inlines,
                string.Create(CultureInfo.InvariantCulture, $" · 剩余 {QuotaDetailRows.FormatCreditNumber(remainingAmount)}"),
                "TextFillColorSecondaryBrush");
        }
        else
        {
            AddInlineRun(RingSummaryText.Inlines, "今日积分 ", "TextFillColorSecondaryBrush");
            AddInlineRun(RingSummaryText.Inlines, CapsuleSummary.FormatPercent(usedPercent), toneKey, FontWeights.SemiBold);
        }

        if (QuotaCyclePace.ElapsedPercent(window, now) is double pace && double.IsFinite(pace))
        {
            int roundedPace = (int)Math.Round(Math.Clamp(pace, 0.0, 100.0), MidpointRounding.AwayFromZero);
            AddInlineRun(
                RingSummaryText.Inlines,
                string.Create(CultureInfo.InvariantCulture, $"（时间 {roundedPace}%）"),
                "TextFillColorTertiaryBrush");
        }

        return true;
    }

    private bool AppendWorkBuddySummaryInlines(IReadOnlyList<QuotaWindow> windows)
    {
        int count = 0;

        foreach (QuotaWindow window in windows)
        {
            if (window?.RemainingAmount is not double remaining || !double.IsFinite(remaining))
            {
                continue;
            }

            if (count > 0)
            {
                AddInlineRun(RingSummaryText.Inlines, " · ", "TextFillColorTertiaryBrush");
            }

            bool isExpiring = string.Equals(window.Label, WorkBuddyQuotaProvider.ExpiringSoonLabel, StringComparison.Ordinal);
            string prefix = isExpiring ? "7 天过期 " : "剩余积分 ";
            string valueKey = isExpiring ? "QuotaToneCautionTextBrush" : QuotaTonePalette.InfoTextBrushKey;

            AddInlineRun(RingSummaryText.Inlines, prefix, "TextFillColorSecondaryBrush");

            if (window.TotalAmount is double total
                && double.IsFinite(total)
                && total > 0.0
                && window.RemainingPercent is double remPct
                && double.IsFinite(remPct))
            {
                int roundedPct = (int)Math.Round(Math.Clamp(remPct, 0.0, 100.0), MidpointRounding.AwayFromZero);
                AddInlineRun(
                    RingSummaryText.Inlines,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"{QuotaDetailRows.FormatCreditNumber(Math.Max(0.0, remaining))} / {QuotaDetailRows.FormatCreditNumber(total)}"),
                    valueKey,
                    FontWeights.SemiBold);
                AddInlineRun(
                    RingSummaryText.Inlines,
                    string.Create(CultureInfo.InvariantCulture, $" ({roundedPct}%)"),
                    "TextFillColorTertiaryBrush");
            }
            else
            {
                AddInlineRun(
                    RingSummaryText.Inlines,
                    string.Concat(QuotaDetailRows.FormatCreditNumber(Math.Max(0.0, remaining)), " 积分"),
                    valueKey,
                    FontWeights.SemiBold);
            }

            count++;
        }

        return count > 0;
    }

    private bool AppendDeepSeekSummaryInlines(AiQuotaSnapshot snapshot)
    {
        if (CapsuleSummary.ResolveBalanceSummary(snapshot) is not BalanceSummary summary)
        {
            return false;
        }

        AddInlineRun(RingSummaryText.Inlines, string.Concat(summary.Label, " "), "TextFillColorSecondaryBrush");
        AddInlineRun(
            RingSummaryText.Inlines,
            CapsuleSummary.FormatAmount(summary.Amount, summary.Unit),
            "AccentTextFillColorPrimaryBrush",
            FontWeights.SemiBold);
        return true;
    }

    private bool TryBuildNumericPills(AiQuotaSnapshot? snapshot, string? statusTag, DateTimeOffset now)
    {
        NumericPillsPanel.Children.Clear();

        if (snapshot is null)
        {
            return false;
        }

        IReadOnlyList<QuotaWindow> windows = snapshot.VisibleWindows();
        if (_entryKey.Provider == AiQuotaProviderKind.WorkBuddy)
        {
            foreach (QuotaWindow window in windows)
            {
                if (window?.RemainingAmount is double remaining && double.IsFinite(remaining))
                {
                    NumericPillsPanel.Children.Add(BuildWorkBuddyPill(window, remaining));
                }
            }
        }
        else if (_entryKey.Provider == AiQuotaProviderKind.StitchWeb)
        {
            QuotaWindow? window = windows.FirstOrDefault(item => item is not null && item.RemainingPercent.HasValue);
            if (window is not null)
            {
                NumericPillsPanel.Children.Add(BuildStitchPill(window, now));
            }
        }
        else if (_entryKey.Provider == AiQuotaProviderKind.DeepSeekWeb)
        {
            if (CapsuleSummary.ResolveBalanceSummary(snapshot) is BalanceSummary summary)
            {
                NumericPillsPanel.Children.Add(BuildDeepSeekPill(summary));
            }
        }
        else
        {
            int count = 0;
            foreach (QuotaWindow window in windows)
            {
                if (window?.RemainingPercent is double remaining && double.IsFinite(remaining) && count < 3)
                {
                    NumericPillsPanel.Children.Add(BuildPercentagePill(window, remaining, now));
                    count++;
                }
            }
        }

        if (NumericPillsPanel.Children.Count == 0)
        {
            return false;
        }

        if (statusTag is not null)
        {
            Border statusPill = QuotaDetailRows.CreateBadge(
                statusTag,
                "QuotaBadgeCautionBackgroundBrush",
                "QuotaBadgeCautionBorderBrush",
                "QuotaToneCautionTextBrush",
                FontWeights.Medium,
                fontSize: 11,
                cornerRadius: 5);
            statusPill.Margin = new Thickness(0, 0, 6, 4);
            NumericPillsPanel.Children.Add(statusPill);
        }

        return true;
    }

    private static Border BuildPercentagePill(QuotaWindow window, double remainingPercent, DateTimeOffset now)
    {
        double used = Math.Clamp(QuotaUsage.UsedPercent(remainingPercent) ?? 0.0, 0.0, 100.0);
        QuotaUsageTone tone = QuotaUsage.FromUsed(used);
        QuotaCyclePaceInfo? pace = QuotaCyclePace.Evaluate(window, now);

        string trendArrow = pace?.Level switch
        {
            QuotaPaceLevel.Fast => " ↑",
            QuotaPaceLevel.Relaxed => " ↓",
            _ => string.Empty,
        };

        string? trailing = pace?.ElapsedPercent is double elapsed && double.IsFinite(elapsed)
            ? string.Create(CultureInfo.InvariantCulture, $"/ 时间 {(int)Math.Round(Math.Clamp(elapsed, 0.0, 100.0), MidpointRounding.AwayFromZero)}%")
            : null;

        return CreateNumericPill(
            CapsuleSummary.CompactLabel(window),
            string.Concat(CapsuleSummary.FormatPercent(used), trendArrow),
            trailing,
            QuotaTonePalette.BadgeBackgroundBrushKey(tone),
            QuotaTonePalette.BadgeBorderBrushKey(tone),
            QuotaTonePalette.TextBrushKey(tone));
    }

    private static Border BuildStitchPill(QuotaWindow window, DateTimeOffset now)
    {
        double usedPercent = Math.Clamp(QuotaUsage.UsedPercent(window.RemainingPercent) ?? 0.0, 0.0, 100.0);
        QuotaUsageTone tone = QuotaUsage.FromUsed(usedPercent);

        string valueText;
        string? trailing = null;

        if (window.UsedAmount is double usedAmount
            && double.IsFinite(usedAmount)
            && window.TotalAmount is double totalAmount
            && double.IsFinite(totalAmount)
            && totalAmount > 0.0)
        {
            double remainingAmount = window.RemainingAmount is double rem && double.IsFinite(rem)
                ? Math.Max(0.0, rem)
                : Math.Max(0.0, totalAmount - usedAmount);
            valueText = string.Create(
                CultureInfo.InvariantCulture,
                $"{QuotaDetailRows.FormatCreditNumber(usedAmount)} / {QuotaDetailRows.FormatCreditNumber(totalAmount)}");
            trailing = string.Create(
                CultureInfo.InvariantCulture,
                $"· 剩余 {QuotaDetailRows.FormatCreditNumber(remainingAmount)}");
        }
        else
        {
            valueText = CapsuleSummary.FormatPercent(usedPercent);
        }

        if (QuotaCyclePace.ElapsedPercent(window, now) is double pace && double.IsFinite(pace))
        {
            int roundedPace = (int)Math.Round(Math.Clamp(pace, 0.0, 100.0), MidpointRounding.AwayFromZero);
            string pacePart = string.Create(CultureInfo.InvariantCulture, $"/ 时间 {roundedPace}%");
            trailing = trailing is null ? pacePart : string.Concat(trailing, " ", pacePart);
        }

        return CreateNumericPill(
            "今日积分",
            valueText,
            trailing,
            QuotaTonePalette.BadgeBackgroundBrushKey(tone),
            QuotaTonePalette.BadgeBorderBrushKey(tone),
            QuotaTonePalette.TextBrushKey(tone));
    }

    private static Border BuildWorkBuddyPill(QuotaWindow window, double remainingAmount)
    {
        bool isExpiring = string.Equals(window.Label, WorkBuddyQuotaProvider.ExpiringSoonLabel, StringComparison.Ordinal);
        string label = isExpiring ? "7 天过期" : "剩余积分";
        string bgKey = isExpiring ? "QuotaBadgeCautionBackgroundBrush" : QuotaTonePalette.InfoBadgeBackgroundBrushKey;
        string borderKey = isExpiring ? "QuotaBadgeCautionBorderBrush" : QuotaTonePalette.InfoBadgeBorderBrushKey;
        string valueKey = isExpiring ? "QuotaToneCautionTextBrush" : QuotaTonePalette.InfoTextBrushKey;

        double safeRemaining = Math.Max(0.0, remainingAmount);
        string valueText;
        string? trailing = null;

        if (window.TotalAmount is double total
            && double.IsFinite(total)
            && total > 0.0
            && window.RemainingPercent is double remPct
            && double.IsFinite(remPct))
        {
            int roundedPct = (int)Math.Round(Math.Clamp(remPct, 0.0, 100.0), MidpointRounding.AwayFromZero);
            valueText = QuotaDetailRows.FormatCreditNumber(safeRemaining);
            trailing = string.Create(
                CultureInfo.InvariantCulture,
                $"/ {QuotaDetailRows.FormatCreditNumber(total)} ({roundedPct}%)");
        }
        else
        {
            valueText = string.Concat(QuotaDetailRows.FormatCreditNumber(safeRemaining), " 积分");
        }

        return CreateNumericPill(label, valueText, trailing, bgKey, borderKey, valueKey);
    }

    private static Border BuildDeepSeekPill(BalanceSummary summary)
        => CreateNumericPill(
            summary.Label,
            CapsuleSummary.FormatAmount(summary.Amount, summary.Unit),
            trailing: null,
            QuotaTonePalette.NeutralBadgeBackgroundBrushKey,
            QuotaTonePalette.NeutralBadgeBorderBrushKey,
            "AccentTextFillColorPrimaryBrush");

    private static Border CreateNumericPill(
        string label,
        string value,
        string? trailing,
        string backgroundKey,
        string borderKey,
        string valueBrushKey)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var labelText = new TextBlock
        {
            Text = label,
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
        };
        labelText.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        row.Children.Add(labelText);

        var valueText = new TextBlock
        {
            Text = value,
            Margin = new Thickness(5, 0, 0, 0),
            FontFamily = QuotaDetailRows.MonoFont,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Typography = { NumeralAlignment = FontNumeralAlignment.Tabular },
        };
        valueText.SetResourceReference(TextBlock.ForegroundProperty, valueBrushKey);
        row.Children.Add(valueText);

        if (!string.IsNullOrWhiteSpace(trailing))
        {
            var trailingText = new TextBlock
            {
                Text = trailing,
                Margin = new Thickness(5, 0, 0, 0),
                FontFamily = QuotaDetailRows.MonoFont,
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Typography = { NumeralAlignment = FontNumeralAlignment.Tabular },
            };
            trailingText.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            row.Children.Add(trailingText);
        }

        var border = new Border
        {
            Margin = new Thickness(0, 0, 6, 4),
            Padding = new Thickness(8, 2, 8, 2),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Child = row,
        };
        border.SetResourceReference(Border.BackgroundProperty, backgroundKey);
        border.SetResourceReference(Border.BorderBrushProperty, borderKey);
        return border;
    }

    private static void AddInlineRun(
        InlineCollection inlines,
        string text,
        string foregroundKey,
        FontWeight? fontWeight = null)
    {
        var run = new Run(text);
        if (fontWeight is FontWeight weight)
        {
            run.FontWeight = weight;
        }

        run.SetResourceReference(TextElement.ForegroundProperty, foregroundKey);
        inlines.Add(run);
    }

    private static string? ResolveStatusTag(
        AiQuotaSnapshot? snapshot,
        bool enabled,
        bool hasSyncError,
        bool expired,
        DateTimeOffset now)
    {
        if (!enabled || snapshot is null)
        {
            return null;
        }

        if (hasSyncError)
        {
            string time = snapshot.FetchedAt != default
                ? AiQuotaSettingsText.FormatTimestamp(snapshot.FetchedAt, now)
                : string.Empty;
            return time.Length > 0 ? $"缓存于 {time} · 同步失败" : "同步失败";
        }

        if (expired)
        {
            string time = snapshot.FetchedAt != default
                ? AiQuotaSettingsText.FormatTimestamp(snapshot.FetchedAt, now)
                : string.Empty;
            return time.Length > 0 ? $"缓存于 {time} · 数据已过期" : "数据已过期";
        }

        return null;
    }

    private string BuildSyncFooter(QuotaAccountConfig? account, AiQuotaSnapshot? snapshot, DateTimeOffset now)
    {
        string baseFooter = AiQuotaSettingsText.FormatSyncFooter(_entryKey.Provider, snapshot, now);
        if (!AiQuotaSettingsText.IsGoogleProvider(_entryKey.Provider) || account is null)
        {
            return baseFooter;
        }

        string email = account.GoogleEmail?.Trim() ?? string.Empty;
        string label = account.Label?.Trim() ?? string.Empty;

        if (email.Length > 0 && label.Length > 0)
        {
            return string.Concat(baseFooter, " · ", email, "（", label, "）");
        }

        if (email.Length > 0)
        {
            return string.Concat(baseFooter, " · ", email);
        }

        return label.Length > 0 ? string.Concat(baseFooter, " · ", label) : baseFooter;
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

    private void UpdateErrorBanner(
        QuotaAccountConfig? account,
        AiQuotaSnapshot? snapshot,
        bool enabled,
        bool hasSyncError)
    {
        if (!enabled || !hasSyncError)
        {
            ErrorText.Text = string.Empty;
            ReauthButton.Visibility = Visibility.Collapsed;
            ErrorBanner.Visibility = Visibility.Collapsed;
            return;
        }

        ErrorText.Text = AiQuotaSettingsText.FormatCardError(snapshot);
        int? authUser = AiQuotaSettingsText.IsGoogleProvider(_entryKey.Provider)
            ? account?.GoogleAuthUser
            : null;
        ReauthButton.Visibility = AiQuotaSettingsText.GetReauthUrl(_entryKey.Provider, authUser) is not null
            ? Visibility.Visible
            : Visibility.Collapsed;
        ErrorBanner.Visibility = Visibility.Visible;
    }

    private void OnExpandClick(object sender, RoutedEventArgs e)
    {
        _expanded = !_expanded;
        QuotaDetailRows.ApplyExpanded(DetailPanel, ExpandGlyph, ExpandButton, _expanded);
    }

    private void OnCardClick(object sender, MouseButtonEventArgs e)
    {
        var source = e.OriginalSource as DependencyObject;
        if (QuotaDetailRows.IsInteractiveElement(source)
            || IsDescendantOf(source, DragHandle)
            || !IsDescendantOf(source, HeaderRow))
        {
            return;
        }

        _expanded = !_expanded;
        QuotaDetailRows.ApplyExpanded(DetailPanel, ExpandGlyph, ExpandButton, _expanded);
        UiInteractionLogger.LogClick("ProviderCard", "card-toggle", $"{DiagnosticContext} expanded={_expanded}");
    }

    private static bool IsDescendantOf(DependencyObject? source, DependencyObject ancestor)
    {
        DependencyObject? current = source;
        while (current is not null)
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }

            current = QuotaDetailRows.GetParent(current);
        }

        return false;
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
        QuotaAccountConfig? account = _session.Settings.Island.AiQuota.FindAccountForEntry(_entryKey);
        int? authUser = AiQuotaSettingsText.IsGoogleProvider(_entryKey.Provider)
            ? account?.GoogleAuthUser
            : null;
        string? url = AiQuotaSettingsText.GetReauthUrl(_entryKey.Provider, authUser);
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
        QuotaAccountFamily family = AiQuotaSettings.FamilyOf(_entryKey.Provider);

        if (family == QuotaAccountFamily.Google)
        {
            RemoveGoogleProviderBinding(quota, _entryKey);
        }
        else
        {
            quota.RemoveAccount(family, _entryKey.AccountId);
        }

        _session.SaveAndApply();

        _session.Coordinator?.ForgetEntry(_entryKey);
        AccountRemoved?.Invoke(this, EventArgs.Empty);
    }

    private static void RemoveGoogleProviderBinding(AiQuotaSettings quota, QuotaEntryKey key)
    {
        QuotaAccountConfig? existing = quota.FindAccount(QuotaAccountFamily.Google, key.AccountId);
        if (existing is null)
        {
            return;
        }

        List<QuotaProviderBinding> remaining =
        [
            .. existing.Providers
                .Where(item => item is not null && item.Provider != key.Provider)
                .Select(item => new QuotaProviderBinding { Provider = item.Provider, Enabled = item.Enabled }),
        ];

        if (remaining.Count == 0)
        {
            quota.RemoveAccount(QuotaAccountFamily.Google, key.AccountId);
            return;
        }

        quota.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = existing.Id,
            Family = QuotaAccountFamily.Google,
            Label = existing.Label,
            GoogleEmail = existing.GoogleEmail,
            GoogleAuthUser = existing.GoogleAuthUser,
            AvatarUrl = existing.AvatarUrl,
            Providers = remaining,
        });
    }
}
