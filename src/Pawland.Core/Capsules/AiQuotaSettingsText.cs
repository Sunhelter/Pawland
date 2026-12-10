using System.Globalization;
using System.Text;
using Pawland.Core.AiQuota.Bridge;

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
    public const string NoSyncRecord = "尚无同步记录";
    public const string GoogleAccountTitle = "Google 账号";
    public const string ValuePlaceholder = "--";
    public const string QueueButtonWaiting = "已加入更新队列";
    public const string QueueButtonDispatched = "等待脚本同步…";
    public const string SyncMethodApiKey = "API Key";
    public const string SyncMethodUserscript = "篡改猴脚本";

    public static string ProviderName(AiQuotaProviderKind kind) => kind switch
    {
        AiQuotaProviderKind.GeminiWeb => "Gemini",
        AiQuotaProviderKind.OpenCodeGo => "OpenCode Go",
        AiQuotaProviderKind.AntigravityWeb => "Antigravity",
        AiQuotaProviderKind.WorkBuddy => "WorkBuddy",
        AiQuotaProviderKind.DeepSeekWeb => "DeepSeek",
        AiQuotaProviderKind.StitchWeb => "Stitch",
        _ => kind.ToString(),
    };

    public static IReadOnlyList<AiQuotaProviderKind> ProviderDisplayOrder { get; } =
    [
        AiQuotaProviderKind.GeminiWeb,
        AiQuotaProviderKind.OpenCodeGo,
        AiQuotaProviderKind.AntigravityWeb,
        AiQuotaProviderKind.StitchWeb,
        AiQuotaProviderKind.WorkBuddy,
        AiQuotaProviderKind.DeepSeekWeb,
    ];

    // 共享 Google 登录态的子产品顺序即聚合卡片内的展示顺序。
    public static IReadOnlyList<AiQuotaProviderKind> GoogleProviders { get; } =
    [
        AiQuotaProviderKind.GeminiWeb,
        AiQuotaProviderKind.AntigravityWeb,
        AiQuotaProviderKind.StitchWeb,
    ];

    public static bool IsGoogleProvider(AiQuotaProviderKind kind)
        => GoogleProviders.Contains(kind);

    public static string FormatGoogleTitle(string? label)
        => string.IsNullOrWhiteSpace(label)
            ? GoogleAccountTitle
            : string.Concat(GoogleAccountTitle, " · ", label.Trim());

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
        IReadOnlyDictionary<AiQuotaProviderKind, AiQuotaSnapshot>? snapshots)
    {
        ArgumentNullException.ThrowIfNull(attached);

        if (FindLatestGoogleSync(attached, snapshots) is not DateTimeOffset latest)
        {
            return BridgeWaiting;
        }

        return string.Concat("经", SyncMethodUserscript, "同步 · 更新于 ", ClockText(latest));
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
    /// 格式化桥接卡片首行状态
    /// </summary>
    public static string FormatBridgeStatus(
        bool paired,
        int port,
        string? failureReason,
        DateTimeOffset? lastSyncAt,
        AiQuotaProviderKind? lastProvider,
        string? scriptVersion,
        int? scriptPollIntervalSeconds = null)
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

        if (lastSyncAt is not DateTimeOffset synced)
        {
            return status.ToString();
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

        return detail.Length == 0
            ? string.Concat(status, " · 最近同步 ", ClockText(synced))
            : string.Concat(status, " · 最近同步 ", ClockText(synced), "（", detail, "）");
    }

    public static bool IsBridgeAlarm(string? failureReason) => !string.IsNullOrWhiteSpace(failureReason);

    public static string FormatWindowSummary(AiQuotaSnapshot? snapshot)
    {
        if (snapshot is null || snapshot.Windows.Count == 0)
        {
            return string.Empty;
        }

        var parts = new List<string>(3);

        foreach (QuotaWindow window in snapshot.Windows)
        {
            if (window is null || parts.Count == 3)
            {
                continue;
            }

            string label = string.IsNullOrWhiteSpace(window.Label) ? "额度" : window.Label;

            if (window.RemainingPercent is double percent && double.IsFinite(percent))
            {
                parts.Add(string.Concat(label, " ", FormatPercentWithTotal(window, percent)));
                continue;
            }

            if (window.RemainingAmount is double amount && double.IsFinite(amount))
            {
                parts.Add(string.Concat(label, " ", CapsuleSummary.FormatAmount(amount, window.Unit)));
            }
        }

        return string.Join(" · ", parts);
    }

    /// <summary>
    /// 格式化窗口核心数值
    /// </summary>
    public static string FormatWindowValue(QuotaWindow window)
    {
        ArgumentNullException.ThrowIfNull(window);

        if (window.RemainingPercent is double percent && double.IsFinite(percent))
        {
            return CapsuleSummary.FormatPercent(QuotaUsage.UsedPercent(percent));
        }

        return window.RemainingAmount is double amount && double.IsFinite(amount)
            ? CapsuleSummary.FormatAmount(amount, window.Unit)
            : ValuePlaceholder;
    }

    public static string FormatWindowDetail(QuotaWindow window, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(window);

        string value = FormatWindowValue(window);
        string countdown = QuotaResetFormatter.FormatCountdown(window, now);

        return countdown.Length == 0 ? value : string.Concat(value, " · ", countdown);
    }

    public static string FormatWindowCaption(QuotaWindow window, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(window);

        string label = string.IsNullOrWhiteSpace(window.Label) ? "额度" : window.Label;
        if (!string.IsNullOrWhiteSpace(window.Group))
        {
            label = string.Concat(window.Group, " · ", label);
        }

        if (FormatUsedTotal(window) is string pair)
        {
            label = string.Concat(label, " · ", pair);
        }

        string reset = FormatResetPoint(window, now);

        return reset.Length == 0 ? label : string.Concat(label, " · ", reset);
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

    // 当天只给时分，七天内给周几，再远给日期。
    private static string FormatResetPoint(QuotaWindow window, DateTimeOffset now)
    {
        if (window.ResetsAt is not DateTimeOffset resetsAt)
        {
            return string.Empty;
        }

        DateTimeOffset local = resetsAt.ToLocalTime();
        int days = (local.Date - now.ToLocalTime().Date).Days;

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
    public static string FormatSnapshotStatus(AiQuotaSnapshot? snapshot)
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

        if (!snapshot.IsStale)
        {
            return string.Empty;
        }

        string time = ClockText(snapshot.FetchedAt);

        // 过期快照仍保留上次成功结果，因此 Succeeded 为 true，须优先展示失败原因。
        return string.IsNullOrWhiteSpace(snapshot.ErrorMessage)
            ? string.Create(CultureInfo.InvariantCulture, $"缓存于 {time}")
            : FormatStaleReason(snapshot.ErrorMessage!, time);
    }

    /// <summary>
    /// 格式化网页源状态行
    /// </summary>
    public static string FormatBridgeSnapshotStatus(AiQuotaSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return BridgeWaiting;
        }

        string time = snapshot.FetchedAt == default ? string.Empty : ClockText(snapshot.FetchedAt);

        if (!snapshot.Succeeded)
        {
            // 失效原因由桥接摄入时提供，缺失时补充中性提示。
            return string.IsNullOrWhiteSpace(snapshot.ErrorMessage)
                ? "本次同步失败，请在浏览器中重新登录对应站点后等待下一次同步。"
                : snapshot.ErrorMessage!;
        }

        if (snapshot.IsStale)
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

        return time.Length == 0
            ? string.Empty
            : string.Create(CultureInfo.InvariantCulture, $"更新于 {time}");
    }

    public static string FormatSyncFooter(AiQuotaProviderKind kind, AiQuotaSnapshot? snapshot)
    {
        string method = SyncMethodOf(kind);
        string prefix = char.IsAscii(method[0]) ? string.Concat("经 ", method, " 同步") : string.Concat("经", method, "同步");

        return string.Concat(
            prefix,
            " · ",
            FormatSnapshotTime(snapshot) is string time && time.Length > 0 ? time : NoSyncRecord);
    }

    public static string SyncMethodOf(AiQuotaProviderKind kind)
        => kind == AiQuotaProviderKind.OpenCodeGo ? SyncMethodApiKey : SyncMethodUserscript;

    public static string FormatSyncStatus(AiQuotaProviderKind kind, AiQuotaSnapshot? snapshot)
        => kind == AiQuotaProviderKind.OpenCodeGo
            ? FormatSnapshotStatus(snapshot)
            : FormatBridgeIssueStatus(snapshot);

    public static string FormatBridgeIssueStatus(AiQuotaSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return BridgeWaiting;
        }

        return !snapshot.Succeeded || snapshot.IsStale
            ? FormatBridgeSnapshotStatus(snapshot)
            : string.Empty;
    }

    public static string FormatSnapshotTime(AiQuotaSnapshot? snapshot)
        => snapshot is null || snapshot.FetchedAt == default
            ? string.Empty
            : string.Concat("更新于 ", ClockText(snapshot.FetchedAt));

    private static string ClockText(DateTimeOffset value)
        => value.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);

    private static string FormatStaleReason(string reason, string time)
        => string.Create(
            CultureInfo.InvariantCulture,
            $"{reason.TrimEnd('。', ' ', '\r', '\n')}（缓存于 {time}）。");

    private static string FormatCompactWindows(AiQuotaSnapshot snapshot)
    {
        var parts = new List<string>(2);

        foreach (QuotaWindow window in snapshot.Windows)
        {
            if (window is null || parts.Count == 2)
            {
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

    private static IReadOnlyList<AiQuotaProviderKind> NormalizeGoogleKinds(IEnumerable<AiQuotaProviderKind> kinds)
    {
        var wanted = new HashSet<AiQuotaProviderKind>(kinds.Where(IsGoogleProvider));

        return [.. GoogleProviders.Where(wanted.Contains)];
    }

    private static string FormatGoogleScopeNames(IEnumerable<AiQuotaProviderKind> attached)
        => string.Join(" / ", NormalizeGoogleKinds(attached).Select(ProviderName));
}
