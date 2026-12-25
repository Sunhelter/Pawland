using System.Globalization;
using System.Text;
using Pawland.Core.AiQuota.Bridge;
using Pawland.Core.AiQuota.Providers;

namespace Pawland.Core.Capsules;

/// <summary>
/// 设置页模型用量文案与状态
/// </summary>
public static class AiQuotaSettingsText
{
    // 设置窗口「模型用量」页的状态行与按钮文案，供界面与测试共用同一份字面量。
    public const string ApiKeyConfigured = "已配置（Windows 本地加密）";
    public const string ApiKeyMissing = "未配置";
    public const string BridgeUnpaired = "未配对 · 请安装脚本并点击「一键配对」";
    public const string BridgeWaiting = "等待篡改猴脚本同步…";
    public const string BridgePaused = "已在配置网页暂停同步";
    public const string NoSyncRecord = "尚无同步记录";
    public const string GoogleAccountTitle = "Google 账号";
    public const string ValuePlaceholder = "--";
    public const string QueueButtonWaiting = "已加入更新队列";
    public const string QueueButtonDispatched = "等待脚本同步…";
    public const string SyncMethodApiKey = "API Key";
    public const string SyncMethodBrowser = "浏览器";
    public const string SyncMethodExtension = "浏览器扩展";
    public const string SyncMethodUserscript = "篡改猴脚本";

    public static string ProviderName(AiQuotaProviderKind kind) => kind switch
    {
        AiQuotaProviderKind.GeminiWeb => "Gemini",
        AiQuotaProviderKind.OpenCodeGo => "OpenCode Go",
        AiQuotaProviderKind.AntigravityWeb => "Antigravity",
        AiQuotaProviderKind.WorkBuddy => "WorkBuddy",
        AiQuotaProviderKind.DeepSeekWeb => "DeepSeek",
        AiQuotaProviderKind.StitchWeb => "Stitch",
        AiQuotaProviderKind.GoogleFlowWeb => "Google Flow",
        AiQuotaProviderKind.AiStudioBillingWeb => "Gemini API",
        _ => kind.ToString(),
    };

    /// <summary>
    /// 获取网页来源重新登录地址
    /// </summary>
    public static string? GetReauthUrl(AiQuotaProviderKind kind, int? authUser = null) => kind switch
    {
        AiQuotaProviderKind.GeminiWeb => authUser is int g and > 0
            ? string.Create(CultureInfo.InvariantCulture, $"https://gemini.google.com/u/{g}/app")
            : "https://gemini.google.com/",
        AiQuotaProviderKind.AntigravityWeb => "https://antigravity.google.com/",
        AiQuotaProviderKind.StitchWeb => authUser is int s and >= 0
            ? string.Create(CultureInfo.InvariantCulture, $"https://stitch.google.com/u/{s}/settings")
            : "https://stitch.google.com/",
        AiQuotaProviderKind.GoogleFlowWeb => authUser is int f and >= 0
            ? string.Create(CultureInfo.InvariantCulture, $"https://flow.google.com/u/{f}/")
            : "https://flow.google.com/",
        AiQuotaProviderKind.AiStudioBillingWeb => authUser is int b and >= 0
            ? string.Create(CultureInfo.InvariantCulture, $"https://aistudio.google.com/u/{b}/billing")
            : "https://aistudio.google.com/billing",
        AiQuotaProviderKind.WorkBuddy => "https://www.workbuddy.cn/",
        AiQuotaProviderKind.DeepSeekWeb => "https://platform.deepseek.com/",
        _ => null,
    };

    /// <summary>
    /// 判断快照是否存在同步错误
    /// </summary>
    public static bool HasSyncError(AiQuotaSnapshot? snapshot)
        => snapshot is not null && (!snapshot.Succeeded || !string.IsNullOrWhiteSpace(snapshot.ErrorMessage));

    /// <summary>
    /// 格式化卡片常驻错误提示
    /// </summary>
    public static string FormatCardError(AiQuotaSnapshot? snapshot)
    {
        if (!HasSyncError(snapshot))
        {
            return string.Empty;
        }

        return string.IsNullOrWhiteSpace(snapshot!.ErrorMessage)
            ? "最近一次同步失败，请在浏览器中重新登录后重试。"
            : snapshot.ErrorMessage.Trim();
    }

    public static IReadOnlyList<AiQuotaProviderKind> ProviderDisplayOrder { get; } =
    [
        AiQuotaProviderKind.GeminiWeb,
        AiQuotaProviderKind.OpenCodeGo,
        AiQuotaProviderKind.AntigravityWeb,
        AiQuotaProviderKind.StitchWeb,
        AiQuotaProviderKind.WorkBuddy,
        AiQuotaProviderKind.DeepSeekWeb,
        AiQuotaProviderKind.GoogleFlowWeb,
        AiQuotaProviderKind.AiStudioBillingWeb,
    ];

    // 共享 Google 登录态的子产品顺序即聚合卡片内的展示顺序。
    public static IReadOnlyList<AiQuotaProviderKind> GoogleProviders { get; } =
    [
        AiQuotaProviderKind.GeminiWeb,
        AiQuotaProviderKind.AntigravityWeb,
        AiQuotaProviderKind.StitchWeb,
        AiQuotaProviderKind.GoogleFlowWeb,
        AiQuotaProviderKind.AiStudioBillingWeb,
    ];

    public static bool IsGoogleProvider(AiQuotaProviderKind kind)
        => GoogleProviders.Contains(kind);

    public static string FormatGoogleTitle(string? label)
        => string.IsNullOrWhiteSpace(label)
            ? GoogleAccountTitle
            : string.Concat(GoogleAccountTitle, " · ", label.Trim());

    /// <summary>
    /// 格式化单个账号条目的展示标题
    /// </summary>
    public static string FormatEntryTitle(AiQuotaProviderKind kind, string? label)
    {
        string name = ProviderName(kind);
        string trimmed = label?.Trim() ?? string.Empty;
        return trimmed.Length == 0 ? name : string.Concat(name, " · ", trimmed);
    }

    /// <summary>
    /// 格式化收起态同平台多账号微标文本
    /// </summary>
    public static string FormatCompactBadge(string? label, int duplicateIndex)
    {
        string trimmed = label?.Trim() ?? string.Empty;
        if (trimmed.Length > 0)
        {
            return StringInfo.GetNextTextElement(trimmed);
        }

        int index = duplicateIndex > 0 ? duplicateIndex : 1;
        return index.ToString(CultureInfo.InvariantCulture);
    }

    public static string FormatGoogleScope(IEnumerable<AiQuotaProviderKind> attached)
    {
        ArgumentNullException.ThrowIfNull(attached);

        string names = FormatGoogleScopeNames(attached);

        return names.Length == 0 ? "尚未接入子服务" : string.Concat("已接入 ", names);
    }

    public static string FormatGoogleSubtitle(
        IEnumerable<AiQuotaProviderKind> attached,
        IReadOnlyDictionary<AiQuotaProviderKind, AiQuotaSnapshot>? snapshots)
    {
        ArgumentNullException.ThrowIfNull(attached);

        var parts = new List<string>(GoogleProviders.Count);

        foreach (AiQuotaProviderKind kind in NormalizeGoogleKinds(attached))
        {
            if (snapshots is null || !snapshots.TryGetValue(kind, out AiQuotaSnapshot? snapshot) || snapshot is null)
            {
                continue;
            }

            string compact = FormatCompactWindows(snapshot);
            if (compact.Length == 0)
            {
                continue;
            }

            parts.Add(string.Concat(ProviderName(kind), " ", compact));
        }

        return parts.Count == 0 ? FormatGoogleScope(attached) : string.Join(" · ", parts);
    }

    public static DateTimeOffset? FindLatestGoogleSync(
        IEnumerable<AiQuotaProviderKind> attached,
        IReadOnlyDictionary<AiQuotaProviderKind, AiQuotaSnapshot>? snapshots)
    {
        ArgumentNullException.ThrowIfNull(attached);

        if (snapshots is null)
        {
            return null;
        }

        DateTimeOffset? latest = null;

        foreach (AiQuotaProviderKind kind in NormalizeGoogleKinds(attached))
        {
            if (!snapshots.TryGetValue(kind, out AiQuotaSnapshot? snapshot)
                || snapshot is null
                || snapshot.FetchedAt == default)
            {
                continue;
            }

            if (latest is null || snapshot.FetchedAt > latest.Value)
            {
                latest = snapshot.FetchedAt;
            }
        }

        return latest;
    }

    public static string FormatGoogleFooter(
        IEnumerable<AiQuotaProviderKind> attached,
        IReadOnlyDictionary<AiQuotaProviderKind, AiQuotaSnapshot>? snapshots,
        DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(attached);

        DateTimeOffset current = now ?? DateTimeOffset.Now;
        int total = 0;
        int errorCount = 0;
        int expiredCount = 0;

        foreach (AiQuotaProviderKind kind in NormalizeGoogleKinds(attached))
        {
            if (snapshots is not null && snapshots.TryGetValue(kind, out AiQuotaSnapshot? snapshot) && snapshot is not null)
            {
                total++;
                if (HasSyncError(snapshot))
                {
                    errorCount++;
                }
                else if (snapshot.IsExpiredAt(current))
                {
                    expiredCount++;
                }
            }
        }

        if (FindLatestGoogleSync(attached, snapshots) is not DateTimeOffset latest)
        {
            return errorCount > 0
                ? string.Concat("经", SyncMethodUserscript, "同步 · 同步失败")
                : BridgeWaiting;
        }

        string time = FormatTimestamp(latest, current);
        if (total > 0 && errorCount == total)
        {
            return string.Concat("经", SyncMethodUserscript, "同步 · 缓存于 ", time, " · 同步失败");
        }

        if (total > 0 && errorCount + expiredCount == total)
        {
            return errorCount > 0
                ? string.Concat("经", SyncMethodUserscript, "同步 · 缓存于 ", time, " · 部分同步失败")
                : string.Concat("经", SyncMethodUserscript, "同步 · 缓存于 ", time, " · 数据已过期");
        }

        string freshTime = FormatFreshUpdateText(latest, current);
        if (errorCount > 0)
        {
            return string.Concat("经", SyncMethodUserscript, "同步 · ", freshTime, " · 部分同步失败");
        }

        if (expiredCount > 0)
        {
            return string.Concat("经", SyncMethodUserscript, "同步 · ", freshTime, " · 部分数据已过期");
        }

        return string.Concat("经", SyncMethodUserscript, "同步 · ", freshTime);
    }

    public static string FormatApiKeyState(bool configured) => configured ? ApiKeyConfigured : ApiKeyMissing;

    /// <summary>
    /// 推算队列预计等待秒数
    /// </summary>
    public static int? ComputeBridgeQueueCountdown(
        DateTimeOffset? lastPlanCheckAt,
        int? scriptPollIntervalSeconds,
        DateTimeOffset now)
    {
        if (lastPlanCheckAt is not DateTimeOffset checkedAt)
        {
            return null;
        }

        int interval = Math.Clamp(
            scriptPollIntervalSeconds ?? QuotaBridgeProtocol.DefaultPollIntervalSeconds,
            QuotaBridgeProtocol.MinPollIntervalSeconds,
            QuotaBridgeProtocol.MaxPollIntervalSeconds);

        DateTimeOffset triggerAt = checkedAt.AddSeconds(interval);
        if (triggerAt <= now)
        {
            return null;
        }

        return (int)Math.Ceiling((triggerAt - now).TotalSeconds);
    }

    public static string FormatBridgeQueueButton(
        DateTimeOffset? lastPlanCheckAt,
        int? scriptPollIntervalSeconds,
        DateTimeOffset now)
        => ComputeBridgeQueueCountdown(lastPlanCheckAt, scriptPollIntervalSeconds, now) is int seconds
            ? string.Create(CultureInfo.InvariantCulture, $"已加入更新队列（{seconds} 秒）")
            : QueueButtonWaiting;

    /// <summary>
    /// 计算脚本轮询在线宽限时长
    /// </summary>
    public static TimeSpan ComputeScriptGracePeriod(int? scriptPollIntervalSeconds)
    {
        int pollSeconds = Math.Clamp(
            scriptPollIntervalSeconds ?? QuotaBridgeProtocol.DefaultPollIntervalSeconds,
            QuotaBridgeProtocol.MinPollIntervalSeconds,
            QuotaBridgeProtocol.MaxPollIntervalSeconds);

        // 留足双倍轮询周期与后台标签页定时器抖动余量，避免正常节流误报离线。
        return TimeSpan.FromSeconds(Math.Max(pollSeconds * 2 + 15, 90));
    }

    /// <summary>
    /// 根据最近心跳与轮询周期判定脚本当前运行态
    /// </summary>
    public static BridgeScriptActivity ResolveBridgeScriptActivity(
        bool paired,
        int port,
        string? failureReason,
        DateTimeOffset? lastPlanCheckAt,
        int? scriptPollIntervalSeconds = null,
        DateTimeOffset? now = null)
    {
        if (!string.IsNullOrWhiteSpace(failureReason) || !paired || port <= 0)
        {
            return BridgeScriptActivity.Unavailable;
        }

        if (lastPlanCheckAt is not DateTimeOffset checkedAt || checkedAt == default)
        {
            return BridgeScriptActivity.Idle;
        }

        DateTimeOffset current = now ?? DateTimeOffset.Now;
        return current - checkedAt <= ComputeScriptGracePeriod(scriptPollIntervalSeconds)
            ? BridgeScriptActivity.Online
            : BridgeScriptActivity.Stale;
    }

    /// <summary>
    /// 结合心跳与轮询状态格式化桥接卡片首行文案
    /// </summary>
    public static string FormatBridgeStatus(
        bool paired,
        int port,
        string? failureReason,
        QuotaBridgeRuntimeState? state,
        DateTimeOffset? now = null)
    {
        if (!string.IsNullOrWhiteSpace(failureReason))
        {
            return failureReason.Trim();
        }

        if (!paired || port <= 0)
        {
            return BridgeUnpaired;
        }

        QuotaBridgeRuntimeState runtime = state ?? QuotaBridgeRuntimeState.Empty;
        DateTimeOffset current = now ?? DateTimeOffset.Now;
        BridgeScriptActivity activity = ResolveBridgeScriptActivity(
            paired,
            port,
            failureReason,
            runtime.LastPlanCheckAt,
            runtime.ScriptPollIntervalSeconds,
            current);

        string versionSuffix = !string.IsNullOrWhiteSpace(runtime.LastScriptVersion)
            ? string.Concat(" · v", runtime.LastScriptVersion.Trim())
            : string.Empty;

        bool isExtension = string.Equals(
            runtime.ClientKind,
            QuotaBridgeProtocol.ClientKindExtension,
            StringComparison.OrdinalIgnoreCase);

        var status = new StringBuilder();
        switch (activity)
        {
            case BridgeScriptActivity.Online:
                status.Append(isExtension ? "扩展在线" : "脚本在线").Append(versionSuffix);
                if (runtime.LastPlanCheckAt is DateTimeOffset liveCheck)
                {
                    status.Append(" · 心跳 ").Append(FormatHeartbeatTime(liveCheck, current));
                }

                if (runtime.ScriptPollIntervalSeconds is int pollSeconds and > 0)
                {
                    status.Append(CultureInfo.InvariantCulture, $" · 每 {pollSeconds} 秒轮询");
                }

                break;

            case BridgeScriptActivity.Stale:
                status.Append(isExtension ? "扩展已离线" : "脚本已离线").Append(versionSuffix);
                if (runtime.LastPlanCheckAt is DateTimeOffset staleCheck)
                {
                    status.Append(" · 上次心跳 ").Append(FormatHeartbeatTime(staleCheck, current));
                }

                status.Append(isExtension ? " · 请确认浏览器正在运行" : " · 请保持已匹配网页开启");
                break;

            default:
                status.Append("已配对")
                    .Append(versionSuffix)
                    .Append(isExtension
                        ? " · 未检测到扩展轮询（请确认浏览器正在运行）"
                        : " · 未检测到脚本轮询（请保持已匹配网页开启）");
                break;
        }

        AppendSyncDetail(status, runtime.LastSyncAt, runtime.LastSyncedProvider, scriptVersion: null, current);
        return status.ToString();
    }

    /// <summary>
    /// 格式化桥接卡片首行状态
    /// </summary>
    public static string FormatBridgeStatus(
        bool paired,
        int port,
        string? failureReason,
        DateTimeOffset? lastSyncAt,
        AiQuotaProviderKind? lastProvider,
        string? scriptVersion,
        int? scriptPollIntervalSeconds = null,
        DateTimeOffset? now = null)
    {
        if (!string.IsNullOrWhiteSpace(failureReason))
        {
            return failureReason.Trim();
        }

        string baseText = paired && port > 0
            ? string.Create(CultureInfo.InvariantCulture, $"已配对 · 运行在 127.0.0.1:{port}")
            : BridgeUnpaired;

        // 端口为 0 表明桥接服务未运行，状态文本已回退为「未配对」，不再拼接同步时间。
        if (!paired || port <= 0)
        {
            return baseText;
        }

        var status = new StringBuilder(baseText);

        if (scriptPollIntervalSeconds is int pollSeconds and > 0)
        {
            status.Append(CultureInfo.InvariantCulture, $" · 脚本每 {pollSeconds} 秒轮询");
        }

        AppendSyncDetail(status, lastSyncAt, lastProvider, scriptVersion, now ?? DateTimeOffset.Now);
        return status.ToString();
    }

    private static void AppendSyncDetail(
        StringBuilder status,
        DateTimeOffset? lastSyncAt,
        AiQuotaProviderKind? lastProvider,
        string? scriptVersion,
        DateTimeOffset current)
    {
        if (lastSyncAt is not DateTimeOffset synced)
        {
            return;
        }

        var detail = new StringBuilder();
        if (lastProvider is AiQuotaProviderKind provider)
        {
            detail.Append(ProviderName(provider));
        }

        if (!string.IsNullOrWhiteSpace(scriptVersion))
        {
            if (detail.Length > 0)
            {
                detail.Append(" · ");
            }

            detail.Append('v').Append(scriptVersion.Trim());
        }

        string clock = current - synced <= AiQuotaSnapshot.DefaultStaleAge
            ? FormatRelativeTime(synced, current)
            : FormatTimestamp(synced, current);

        status.Append(status.Length > 0 && status[^1] == '）' ? "· 最近同步 " : " · 最近同步 ").Append(clock);
        if (detail.Length > 0)
        {
            status.Append('（').Append(detail).Append('）');
        }
    }

    private static string FormatHeartbeatTime(DateTimeOffset checkedAt, DateTimeOffset now)
    {
        TimeSpan elapsed = now - checkedAt;
        if (elapsed < TimeSpan.FromSeconds(10))
        {
            return "刚刚";
        }

        if (elapsed < TimeSpan.FromMinutes(1))
        {
            return string.Create(CultureInfo.InvariantCulture, $"{(int)elapsed.TotalSeconds} 秒前");
        }

        return elapsed <= AiQuotaSnapshot.DefaultStaleAge
            ? FormatRelativeTime(checkedAt, now)
            : FormatTimestamp(checkedAt, now);
    }

    public static bool IsBridgeAlarm(string? failureReason) => !string.IsNullOrWhiteSpace(failureReason);

    public static string FormatWindowSummary(AiQuotaSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return string.Empty;
        }

        if (snapshot.Provider == AiQuotaProviderKind.WorkBuddy
            && CapsuleSummary.ResolveBalanceSummary(snapshot) is BalanceSummary summary)
        {
            string totalText = string.Concat(summary.Label, " ", CapsuleSummary.FormatAmount(summary.Amount, summary.Unit));
            return summary.ExpiringSoonAmount is double expiring
                ? string.Concat(totalText, " · 7 天内过期 ", CapsuleSummary.FormatAmount(expiring, summary.Unit))
                : totalText;
        }

        IReadOnlyList<QuotaWindow> windows = snapshot.VisibleWindows();
        if (windows.Count == 0)
        {
            return string.Empty;
        }

        var parts = new List<string>(3);
        bool isBalance = CapsuleSummary.IsBalanceProvider(snapshot.Provider);

        foreach (QuotaWindow window in windows)
        {
            if (window is null || parts.Count == 3)
            {
                continue;
            }

            string label = FormatWindowLabel(window);

            if (!isBalance && window.RemainingPercent is double percent && double.IsFinite(percent))
            {
                parts.Add(string.Concat(label, " ", FormatPercentWithTotal(window, percent)));
                continue;
            }

            if (window.RemainingAmount is double amount && double.IsFinite(amount))
            {
                string valueText = isBalance && window.TotalAmount is double total && double.IsFinite(total) && total > 0.0
                    ? string.Concat(
                        CapsuleSummary.FormatAmount(amount, window.Unit),
                        " / ",
                        CapsuleSummary.FormatAmount(total, window.Unit))
                    : CapsuleSummary.FormatAmount(amount, window.Unit);
                parts.Add(string.Concat(label, " ", valueText));
                continue;
            }

            if (window.UsedAmount is double used && double.IsFinite(used))
            {
                parts.Add(string.Concat(label, " ", CapsuleSummary.FormatAmount(used, window.Unit)));
            }
        }

        return string.Join(" · ", parts);
    }

    /// <summary>
    /// 格式化窗口核心数值
    /// </summary>
    public static string FormatWindowValue(QuotaWindow window)
        => FormatWindowValue(window, isBalanceProvider: false);

    /// <summary>
    /// 按来源类别格式化窗口核心数值
    /// </summary>
    public static string FormatWindowValue(QuotaWindow window, bool isBalanceProvider)
    {
        ArgumentNullException.ThrowIfNull(window);

        if (!isBalanceProvider && window.RemainingPercent is double percent && double.IsFinite(percent))
        {
            return CapsuleSummary.FormatPercent(QuotaUsage.UsedPercent(percent));
        }

        if (window.RemainingAmount is double amount && double.IsFinite(amount))
        {
            return CapsuleSummary.FormatAmount(amount, window.Unit);
        }

        return window.UsedAmount is double used && double.IsFinite(used)
            ? CapsuleSummary.FormatAmount(used, window.Unit)
            : ValuePlaceholder;
    }

    public static string FormatWindowDetail(QuotaWindow window, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(window);

        string value = FormatWindowValue(window);
        string countdown = QuotaResetFormatter.FormatCountdown(window, now);

        if (countdown.Length > 0
            && IsExpiryWindowLabel(window.Label)
            && countdown.EndsWith(QuotaResetFormatter.Suffix, StringComparison.Ordinal))
        {
            countdown = string.Concat(countdown[..^QuotaResetFormatter.Suffix.Length], "后过期");
        }

        return countdown.Length == 0 ? value : string.Concat(value, " · ", countdown);
    }

    /// <summary>
    /// 格式化单个额度窗口的展示标题
    /// </summary>
    public static string FormatWindowTitle(QuotaWindow window)
    {
        ArgumentNullException.ThrowIfNull(window);

        string label = FormatWindowLabel(window);
        if (!string.IsNullOrWhiteSpace(window.Group)
            && !AntigravityWebQuotaProvider.IsOmittedDisplayGroup(window.Group))
        {
            label = string.Concat(window.Group, " · ", label);
        }

        return label;
    }

    public static string FormatWindowCaption(QuotaWindow window, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(window);

        string label = FormatWindowTitle(window);

        if (FormatUsedTotal(window) is string pair)
        {
            label = string.Concat(label, " · ", pair);
        }

        string reset = FormatResetPoint(window, now);

        return reset.Length == 0 ? label : string.Concat(label, " · ", reset);
    }

    /// <summary>
    /// 格式化窗口周期已过时长与重置时刻
    /// </summary>
    public static string FormatWindowElapsedDetail(QuotaWindow window, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(window);

        string reset = FormatResetPoint(window, now);
        if (reset.Length > 0
            && IsExpiryWindowLabel(window.Label)
            && reset.EndsWith(" 重置", StringComparison.Ordinal))
        {
            reset = string.Concat(reset[..^" 重置".Length], " 过期");
        }

        if (!QuotaCyclePace.TryComputeCycleProgress(
            window,
            now,
            out TimeSpan period,
            out TimeSpan elapsed,
            out double elapsedPercent))
        {
            return reset;
        }

        int percent = (int)Math.Round(Math.Clamp(elapsedPercent, 0.0, 100.0), MidpointRounding.AwayFromZero);
        string progress;
        if (period <= TimeSpan.FromHours(24))
        {
            double totalHours = Math.Round(period.TotalHours, 1, MidpointRounding.AwayFromZero);
            double elapsedHours = Math.Clamp(
                Math.Round(elapsed.TotalHours, 1, MidpointRounding.AwayFromZero),
                0.0,
                totalHours);
            progress = string.Create(
                CultureInfo.InvariantCulture,
                $"已过 {elapsedHours:0.#} / {totalHours:0.#}h ({percent}%)");
        }
        else
        {
            double totalDays = Math.Round(period.TotalDays, 1, MidpointRounding.AwayFromZero);
            double elapsedDays = Math.Clamp(
                Math.Round(elapsed.TotalDays, 1, MidpointRounding.AwayFromZero),
                0.0,
                totalDays);
            progress = string.Create(
                CultureInfo.InvariantCulture,
                $"已过 {elapsedDays:0.#} / {totalDays:0.#} 天 ({percent}%)");
        }

        return reset.Length == 0 ? progress : string.Concat(progress, " · ", reset);
    }

    /// <summary>
    /// 格式化单个窗口的消耗节奏标签与档位
    /// </summary>
    public static QuotaPaceBadge? FormatWindowPaceBadge(QuotaWindow window, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(window);

        if (QuotaCyclePace.Evaluate(window, now) is not QuotaCyclePaceInfo pace)
        {
            return null;
        }

        return pace.Level switch
        {
            QuotaPaceLevel.Exhausted => new QuotaPaceBadge("已用尽 · 等待刷新", QuotaPaceLevel.Exhausted),
            QuotaPaceLevel.Fast => new QuotaPaceBadge("用量高于时间进度 · 建议省着用", QuotaPaceLevel.Fast),
            QuotaPaceLevel.Relaxed => new QuotaPaceBadge("用量远低于时间 · 可放心多用", QuotaPaceLevel.Relaxed),
            QuotaPaceLevel.Balanced => new QuotaPaceBadge("节奏均衡", QuotaPaceLevel.Balanced),
            _ => null,
        };
    }

    /// <summary>
    /// 提炼卡片标题栏总节奏标签
    /// </summary>
    public static QuotaPaceBadge? FormatCardPaceBadge(AiQuotaSnapshot? snapshot, DateTimeOffset now)
    {
        if (snapshot is null || !snapshot.Succeeded)
        {
            return null;
        }

        if (CapsuleSummary.IsBalanceProvider(snapshot.Provider))
        {
            return FormatBalanceCardPaceBadge(snapshot, now);
        }

        IReadOnlyList<QuotaWindow> windows = snapshot.VisibleWindows();
        if (windows.Count == 0)
        {
            return null;
        }

        QuotaWindow? exhaustedWindow = null;
        int exhaustedRank = -1;
        QuotaWindow? fastWindow = null;
        int fastRank = -1;
        double fastDelta = double.NegativeInfinity;
        QuotaWindow? relaxedWindow = null;
        int relaxedRank = -1;
        double relaxedDelta = double.PositiveInfinity;
        bool hasCyclePace = false;
        bool hasHighUsage = false;
        bool hasDailyPercentage = false;

        foreach (QuotaWindow window in windows)
        {
            if (window is null)
            {
                continue;
            }

            if (window.RemainingPercent is double rem && double.IsFinite(rem))
            {
                if (QuotaUsage.UsedPercent(rem) is double used && used >= QuotaUsage.CautionUsedPercent)
                {
                    hasHighUsage = true;
                }

                if (QuotaWindowClassifier.Classify(window) == QuotaWindowRole.Daily)
                {
                    hasDailyPercentage = true;
                }
            }

            if (QuotaCyclePace.Evaluate(window, now) is not QuotaCyclePaceInfo pace)
            {
                continue;
            }

            hasCyclePace = true;
            int currentRank = PeriodPriorityRank(window);

            switch (pace.Level)
            {
                case QuotaPaceLevel.Exhausted:
                    if (exhaustedWindow is null || currentRank > exhaustedRank)
                    {
                        exhaustedWindow = window;
                        exhaustedRank = currentRank;
                    }

                    break;
                case QuotaPaceLevel.Fast:
                    double currentFastDelta = pace.DeltaPercent ?? 0.0;
                    if (fastWindow is null
                        || currentRank > fastRank
                        || (currentRank == fastRank && currentFastDelta > fastDelta))
                    {
                        fastWindow = window;
                        fastRank = currentRank;
                        fastDelta = currentFastDelta;
                    }

                    break;
                case QuotaPaceLevel.Relaxed:
                    double currentRelaxedDelta = pace.DeltaPercent ?? 0.0;
                    if (relaxedWindow is null
                        || currentRank > relaxedRank
                        || (currentRank == relaxedRank && currentRelaxedDelta < relaxedDelta))
                    {
                        relaxedWindow = window;
                        relaxedRank = currentRank;
                        relaxedDelta = currentRelaxedDelta;
                    }

                    break;
                default:
                    break;
            }
        }

        if (exhaustedWindow is not null)
        {
            return new QuotaPaceBadge(
                string.Concat(FormatPeriodDisplayName(exhaustedWindow), "已用尽"),
                QuotaPaceLevel.Exhausted);
        }

        if (fastWindow is not null)
        {
            return new QuotaPaceBadge(
                string.Concat(FormatPeriodDisplayName(fastWindow), "偏快"),
                QuotaPaceLevel.Fast);
        }

        if (relaxedWindow is not null && !hasHighUsage)
        {
            return new QuotaPaceBadge(
                string.Concat(FormatPeriodDisplayName(relaxedWindow), "充裕 · 可多用"),
                QuotaPaceLevel.Relaxed);
        }

        if (!hasCyclePace && (snapshot.Provider == AiQuotaProviderKind.StitchWeb || hasDailyPercentage))
        {
            return new QuotaPaceBadge("积分制 · 每日重置", QuotaPaceLevel.Unknown);
        }

        return null;
    }

    private static QuotaPaceBadge? FormatBalanceCardPaceBadge(AiQuotaSnapshot snapshot, DateTimeOffset now)
    {
        if (snapshot.Provider == AiQuotaProviderKind.WorkBuddy)
        {
            foreach (QuotaWindow window in snapshot.VisibleWindows())
            {
                if (window is not null
                    && string.Equals(window.Label, WorkBuddyQuotaProvider.ExpiringSoonLabel, StringComparison.Ordinal)
                    && window.RemainingAmount is double exp
                    && double.IsFinite(exp)
                    && exp > 0.0)
                {
                    return new QuotaPaceBadge(
                        string.Concat("7 天内过期 ", CapsuleSummary.FormatAmount(exp, window.Unit)),
                        QuotaPaceLevel.Fast);
                }
            }

            return null;
        }

        if (snapshot.Provider == AiQuotaProviderKind.AiStudioBillingWeb)
        {
            bool hasExpiringWindow = false;
            QuotaWindow? availableWindow = null;

            foreach (QuotaWindow window in snapshot.VisibleWindows())
            {
                if (window is null)
                {
                    continue;
                }

                if (string.Equals(window.Label, AiStudioBillingWebQuotaProvider.ExpiringSoonLabel, StringComparison.Ordinal))
                {
                    hasExpiringWindow = true;
                    if (window.RemainingAmount is double exp && double.IsFinite(exp) && exp > 0.0)
                    {
                        return new QuotaPaceBadge(
                            string.Concat("7 天内过期 ", CapsuleSummary.FormatAmount(exp, window.Unit)),
                            QuotaPaceLevel.Fast);
                    }
                }
                else if (availableWindow is null
                    && string.Equals(window.Label, AiStudioBillingWebQuotaProvider.AvailableBalanceLabel, StringComparison.Ordinal))
                {
                    availableWindow = window;
                }
            }

            if (!hasExpiringWindow
                && availableWindow is not null
                && availableWindow.RemainingAmount is double rem
                && double.IsFinite(rem)
                && rem > 0.0
                && availableWindow.ResetsAt is DateTimeOffset expAt
                && expAt > now
                && expAt - now <= TimeSpan.FromDays(7))
            {
                return new QuotaPaceBadge(
                    string.Concat("7 天内过期 ", CapsuleSummary.FormatAmount(rem, availableWindow.Unit)),
                    QuotaPaceLevel.Fast);
            }

            return null;
        }

        return null;
    }

    private static string FormatPeriodDisplayName(QuotaWindow window) => QuotaWindowClassifier.Classify(window) switch
    {
        QuotaWindowRole.Weekly => "周额度",
        QuotaWindowRole.Monthly => "月额度",
        QuotaWindowRole.Rolling => string.Create(
            CultureInfo.InvariantCulture,
            $"{QuotaCyclePace.RollingHoursOf(window.Label)} 小时额度"),
        QuotaWindowRole.Daily => window.Label.Contains("积分", StringComparison.Ordinal) ? "今日积分" : "今日额度",
        _ => "额度",
    };

    private static int PeriodPriorityRank(QuotaWindow window) => QuotaWindowClassifier.Classify(window) switch
    {
        QuotaWindowRole.Monthly => 4,
        QuotaWindowRole.Weekly => 3,
        QuotaWindowRole.Daily => 2,
        QuotaWindowRole.Rolling => 1,
        _ => 0,
    };

    private static string FormatWindowLabel(QuotaWindow window)
    {
        if (string.IsNullOrWhiteSpace(window.Label))
        {
            return "额度";
        }

        string normalized = AntigravityWebQuotaProvider.NormalizeCachedLabel(window.Label);
        return string.Equals(normalized, "本周", StringComparison.Ordinal)
            ? GeminiWebQuotaProvider.WeeklyLabel
            : normalized;
    }

    private static string FormatPercentWithTotal(QuotaWindow window, double remainingPercent)
    {
        string value = CapsuleSummary.FormatPercent(QuotaUsage.UsedPercent(remainingPercent));

        return FormatUsedTotal(window) is string pair
            ? string.Concat(value, "（", pair, "）")
            : value;
    }

    private static string? FormatUsedTotal(QuotaWindow window)
    {
        if (window.RemainingPercent is not double percent || !double.IsFinite(percent))
        {
            return null;
        }

        if (window.UsedAmount is not double used || !double.IsFinite(used) || used < 0.0)
        {
            return null;
        }

        if (window.TotalAmount is not double total || !double.IsFinite(total) || total <= 0.0)
        {
            return null;
        }

        return string.Create(CultureInfo.InvariantCulture, $"{FormatCount(used)} / {FormatCount(total)}");
    }

    private static string FormatCount(double value)
        => Math.Round(value, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture);

    // 当天只给时分，七天内给周几，再远给日期；已过重置时刻则不继续展示旧重置点。
    private static string FormatResetPoint(QuotaWindow window, DateTimeOffset now)
    {
        if (window.ResetsAt is not DateTimeOffset resetsAt || resetsAt <= now)
        {
            return string.Empty;
        }

        DateTimeOffset local = resetsAt.ToLocalTime();
        int days = (local.Date - now.ToLocalTime().Date).Days;

        if (window.ResetPrecision == ResetTimePrecision.Day)
        {
            if (days == 0)
            {
                return "今日 重置";
            }

            if (days is > 0 and < 7)
            {
                return string.Concat(WeekdayText(local.DayOfWeek), " 重置");
            }

            return string.Create(CultureInfo.InvariantCulture, $"{local:M月d日} 重置");
        }

        if (days == 0)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{local:HH:mm} 重置");
        }

        if (days is > 0 and < 7)
        {
            return string.Concat(
                WeekdayText(local.DayOfWeek),
                string.Create(CultureInfo.InvariantCulture, $" {local:HH:mm} 重置"));
        }

        return string.Create(CultureInfo.InvariantCulture, $"{local:M月d日 HH:mm} 重置");
    }

    private static string WeekdayText(DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => "周一",
        DayOfWeek.Tuesday => "周二",
        DayOfWeek.Wednesday => "周三",
        DayOfWeek.Thursday => "周四",
        DayOfWeek.Friday => "周五",
        DayOfWeek.Saturday => "周六",
        _ => "周日",
    };

    public static bool IsProgressWindow(QuotaWindow window)
    {
        ArgumentNullException.ThrowIfNull(window);

        return window.RemainingPercent is double percent && double.IsFinite(percent);
    }

    public static double ProgressValue(QuotaWindow window)
    {
        ArgumentNullException.ThrowIfNull(window);

        return QuotaUsage.FillPercent(window.RemainingPercent);
    }

    /// <summary>
    /// 格式化直连来源状态提示
    /// </summary>
    public static string FormatSnapshotStatus(AiQuotaSnapshot? snapshot, DateTimeOffset? now = null)
    {
        if (snapshot is null)
        {
            return "尚未同步，请点击下方「立即刷新」获取数据。";
        }

        if (!snapshot.Succeeded)
        {
            return string.IsNullOrWhiteSpace(snapshot.ErrorMessage)
                ? "采集失败，请稍后重试。"
                : snapshot.ErrorMessage!;
        }

        DateTimeOffset current = now ?? DateTimeOffset.Now;
        if (!snapshot.IsExpiredAt(current))
        {
            return string.Empty;
        }

        string time = FormatTimestamp(snapshot.FetchedAt, current);

        // 过期快照仍保留上次成功结果，因此 Succeeded 为 true，须优先展示失败原因。
        return string.IsNullOrWhiteSpace(snapshot.ErrorMessage)
            ? string.Create(CultureInfo.InvariantCulture, $"缓存于 {time}")
            : FormatStaleReason(snapshot.ErrorMessage!, time);
    }

    /// <summary>
    /// 格式化网页源状态行
    /// </summary>
    public static string FormatBridgeSnapshotStatus(AiQuotaSnapshot? snapshot, DateTimeOffset? now = null)
    {
        if (snapshot is null)
        {
            return BridgeWaiting;
        }

        DateTimeOffset current = now ?? DateTimeOffset.Now;
        string time = snapshot.FetchedAt == default ? string.Empty : FormatTimestamp(snapshot.FetchedAt, current);

        if (!snapshot.Succeeded)
        {
            // 失效原因由桥接摄入时提供，缺失时补充中性提示。
            return string.IsNullOrWhiteSpace(snapshot.ErrorMessage)
                ? "本次同步失败，请在浏览器中重新登录对应站点后等待下一次同步。"
                : snapshot.ErrorMessage!;
        }

        if (snapshot.IsExpiredAt(current))
        {
            if (string.IsNullOrWhiteSpace(snapshot.ErrorMessage))
            {
                return time.Length == 0
                    ? BridgeWaiting
                    : string.Create(CultureInfo.InvariantCulture, $"{BridgeWaiting} · 缓存于 {time}");
            }

            // 存在采集时间时以中文括号追加缓存时刻，无时间时保留原因原文与句末句号。
            return time.Length == 0
                ? snapshot.ErrorMessage!.Trim()
                : FormatStaleReason(snapshot.ErrorMessage!, time);
        }

        return snapshot.FetchedAt == default
            ? string.Empty
            : FormatFreshUpdateText(snapshot.FetchedAt, current);
    }

    public static string FormatSyncFooter(
        AiQuotaProviderKind kind,
        AiQuotaSnapshot? snapshot,
        DateTimeOffset? now = null,
        string? clientKind = null)
    {
        string method = SyncMethodOf(kind, clientKind);
        string prefix = char.IsAscii(method[0]) ? string.Concat("经 ", method, " 同步") : string.Concat("经", method, "同步");

        return string.Concat(
            prefix,
            " · ",
            FormatSnapshotTime(snapshot, now) is string time && time.Length > 0 ? time : NoSyncRecord);
    }

    public static string SyncMethodOf(AiQuotaProviderKind kind, string? clientKind = null)
    {
        if (kind == AiQuotaProviderKind.OpenCodeGo)
        {
            return SyncMethodApiKey;
        }

        return QuotaBridgeProtocol.NormalizeClientKind(clientKind) switch
        {
            QuotaBridgeProtocol.ClientKindExtension => SyncMethodExtension,
            QuotaBridgeProtocol.ClientKindUserscript => SyncMethodUserscript,
            _ => SyncMethodBrowser,
        };
    }

    public static string FormatSyncStatus(
        AiQuotaProviderKind kind,
        AiQuotaSnapshot? snapshot,
        DateTimeOffset? now = null)
        => kind == AiQuotaProviderKind.OpenCodeGo
            ? FormatSnapshotStatus(snapshot, now)
            : FormatBridgeIssueStatus(snapshot, now);

    public static string FormatBridgeIssueStatus(AiQuotaSnapshot? snapshot, DateTimeOffset? now = null)
    {
        if (snapshot is null)
        {
            return BridgeWaiting;
        }

        DateTimeOffset current = now ?? DateTimeOffset.Now;
        return !snapshot.Succeeded || snapshot.IsExpiredAt(current)
            ? FormatBridgeSnapshotStatus(snapshot, current)
            : string.Empty;
    }

    public static string FormatSnapshotTime(AiQuotaSnapshot? snapshot, DateTimeOffset? now = null)
    {
        if (snapshot is null)
        {
            return string.Empty;
        }

        if (snapshot.FetchedAt == default)
        {
            return HasSyncError(snapshot) ? "同步失败" : string.Empty;
        }

        DateTimeOffset current = now ?? DateTimeOffset.Now;

        if (HasSyncError(snapshot))
        {
            return string.Concat("缓存于 ", FormatTimestamp(snapshot.FetchedAt, current), " · 同步失败");
        }

        return snapshot.IsExpiredAt(current)
            ? string.Concat("缓存于 ", FormatTimestamp(snapshot.FetchedAt, current), " · 数据已过期")
            : FormatFreshUpdateText(snapshot.FetchedAt, current);
    }

    /// <summary>
    /// 格式化未过期数据的相对更新时间
    /// </summary>
    public static string FormatRelativeTime(DateTimeOffset value, DateTimeOffset now)
    {
        TimeSpan elapsed = now - value;
        if (elapsed < TimeSpan.FromMinutes(1))
        {
            return "刚刚";
        }

        if (elapsed < TimeSpan.FromHours(1))
        {
            return string.Create(CultureInfo.InvariantCulture, $"{(int)elapsed.TotalMinutes} 分钟前");
        }

        if (elapsed < TimeSpan.FromDays(1))
        {
            return string.Create(CultureInfo.InvariantCulture, $"{(int)elapsed.TotalHours} 小时前");
        }

        return FormatTimestamp(value, now);
    }

    /// <summary>
    /// 格式化未过期数据的更新状态短语
    /// </summary>
    public static string FormatFreshUpdateText(DateTimeOffset value, DateTimeOffset now)
    {
        string relative = FormatRelativeTime(value, now);
        if (relative == "刚刚")
        {
            return "刚刚更新";
        }

        return relative.EndsWith('前')
            ? string.Concat(relative, "更新")
            : string.Concat("更新于 ", relative);
    }

    /// <summary>
    /// 按与当前日期的跨度格式化时间文本
    /// </summary>
    public static string FormatTimestamp(DateTimeOffset value, DateTimeOffset now)
    {
        DateTimeOffset local = value.ToLocalTime();
        DateTimeOffset nowLocal = now.ToLocalTime();

        if (local.Date == nowLocal.Date)
        {
            return local.ToString("HH:mm", CultureInfo.InvariantCulture);
        }

        return local.Year == nowLocal.Year
            ? local.ToString("M月d日 HH:mm", CultureInfo.InvariantCulture)
            : local.ToString("yyyy年M月d日 HH:mm", CultureInfo.InvariantCulture);
    }

    private static string FormatStaleReason(string reason, string time)
        => string.Create(
            CultureInfo.InvariantCulture,
            $"{reason.TrimEnd('。', ' ', '\r', '\n')}（缓存于 {time}）。");

    private static string FormatCompactWindows(AiQuotaSnapshot snapshot)
    {
        var parts = new List<string>(2);
        bool isBalance = CapsuleSummary.IsBalanceProvider(snapshot.Provider);

        foreach (QuotaWindow window in snapshot.VisibleWindows())
        {
            if (window is null || parts.Count == 2)
            {
                continue;
            }

            if (isBalance)
            {
                if (window.RemainingAmount is double amount && double.IsFinite(amount))
                {
                    string text = window.TotalAmount is double total && double.IsFinite(total) && total > 0.0
                        ? string.Concat(
                            CapsuleSummary.FormatAmount(amount, window.Unit),
                            " / ",
                            CapsuleSummary.FormatAmount(total, window.Unit))
                        : CapsuleSummary.FormatAmount(amount, window.Unit);
                    parts.Add(text);
                }

                continue;
            }

            if (window.RemainingPercent is not double percent || !double.IsFinite(percent))
            {
                continue;
            }

            parts.Add(FormatPercentWithTotal(window, percent));
        }

        return string.Join(" / ", parts);
    }

    private static bool IsExpiryWindowLabel(string? label)
        => string.Equals(label, WorkBuddyQuotaProvider.ExpiringSoonLabel, StringComparison.Ordinal)
            || string.Equals(label, AiStudioBillingWebQuotaProvider.ExpiringSoonLabel, StringComparison.Ordinal)
            || string.Equals(label, AiStudioBillingWebQuotaProvider.AvailableBalanceLabel, StringComparison.Ordinal)
            || string.Equals(label, AiStudioBillingWebQuotaProvider.OtherCreditsLabel, StringComparison.Ordinal);

    private static IReadOnlyList<AiQuotaProviderKind> NormalizeGoogleKinds(IEnumerable<AiQuotaProviderKind> kinds)
    {
        var wanted = new HashSet<AiQuotaProviderKind>(kinds.Where(IsGoogleProvider));

        return [.. GoogleProviders.Where(wanted.Contains)];
    }

    private static string FormatGoogleScopeNames(IEnumerable<AiQuotaProviderKind> attached)
        => string.Join(" / ", NormalizeGoogleKinds(attached).Select(ProviderName));
}

/// <summary>
/// 额度节奏徽章文案与档位
/// </summary>
public readonly record struct QuotaPaceBadge(string Text, QuotaPaceLevel Level);

/// <summary>
/// 浏览器同步脚本当前运行态
/// </summary>
public enum BridgeScriptActivity
{
    Unavailable,
    Idle,
    Online,
    Stale,
}
