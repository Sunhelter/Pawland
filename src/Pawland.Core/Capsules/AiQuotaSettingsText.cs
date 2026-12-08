using System.Globalization;
using System.Text;
using Pawland.Core.AiQuota.Bridge;

namespace Pawland.Core.Capsules;

/// <summary>
/// 设置窗口「模型用量」页的文案与状态判定（ADR-0006、ADR-0007、ADR-0008）。
/// </summary>
/// <remarks>
/// 这里只产出纯文本与布尔结果，不引用任何 WPF 类型，便于单元测试直接覆盖：凭据只有
/// 「已配置 / 未配置」两种可见状态，任何情况下都不回显明文。额度明细由设置页的横向进度条承载，
/// 因此本类只需窗口标签、已用比例与按精度格式化的重置倒计时，双环窗口挑选不属于本类职责。
/// </remarks>
public static class AiQuotaSettingsText
{
    /// <summary>API Key 已保存时展示的状态。</summary>
    public const string ApiKeyConfigured = "已配置（Windows 本地加密）";

    /// <summary>API Key 未保存时展示的状态。</summary>
    public const string ApiKeyMissing = "未配置";

    /// <summary>篡改猴脚本尚未配对时的状态行。</summary>
    public const string BridgeUnpaired = "未配对 · 请安装脚本并点击「一键配对」";

    /// <summary>篡改猴脚本已配对但本轮尚未同步时的状态行。</summary>
    public const string BridgeWaiting = "等待篡改猴脚本同步…";

    /// <summary>OpenCode Go 的同步方式展示名：个人 API Key 直连接口，不经过篡改猴脚本。</summary>
    public const string SyncMethodApiKey = "API Key";

    /// <summary>网页源的同步方式展示名：篡改猴脚本在浏览器内读取后经本机桥接推送。</summary>
    public const string SyncMethodUserscript = "篡改猴脚本";

    /// <summary>从来没有同步过（或本机没有缓存）时的更新时间写法。</summary>
    public const string NoSyncRecord = "尚无同步记录";

    /// <summary>Google 聚合卡片的标题。</summary>
    public const string GoogleAccountTitle = "Google 账号";

    /// <summary>额度数值缺失时的占位符。</summary>
    public const string ValuePlaceholder = "--";

    /// <summary>按钮在排队但无法推算触发时刻时的默认文案。</summary>
    public const string QueueButtonWaiting = "已加入更新队列";

    /// <summary>手动任务已被脚本取走、等待结果回传时的按钮文案。</summary>
    public const string QueueButtonDispatched = "等待脚本同步…";

    /// <summary>
    /// 各来源在设置页里的展示名，与「添加账号」弹窗的服务下拉框、灵动岛「固定来源」下拉框同一套。
    /// </summary>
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

    /// <summary>各来源在设置页里的排列顺序，「已接入账号」列表与两个来源下拉框共用这一份。</summary>
    public static IReadOnlyList<AiQuotaProviderKind> ProviderDisplayOrder { get; } =
    [
        AiQuotaProviderKind.GeminiWeb,
        AiQuotaProviderKind.OpenCodeGo,
        AiQuotaProviderKind.AntigravityWeb,
        AiQuotaProviderKind.StitchWeb,
        AiQuotaProviderKind.WorkBuddy,
        AiQuotaProviderKind.DeepSeekWeb,
    ];

    /// <summary>
    /// Google 家族的子产品（ADR-0008）：三者共享 <c>.google.com</c> 登录态，
    /// 设置页据此合并为一张聚合卡片与一个统一入口；顺序即聚合卡片内的展示顺序。
    /// </summary>
    public static IReadOnlyList<AiQuotaProviderKind> GoogleProviders { get; } =
    [
        AiQuotaProviderKind.GeminiWeb,
        AiQuotaProviderKind.AntigravityWeb,
        AiQuotaProviderKind.StitchWeb,
    ];

    /// <summary>判断某个来源是否属于共享 Google 登录态的家族。</summary>
    public static bool IsGoogleProvider(AiQuotaProviderKind kind)
        => GoogleProviders.Contains(kind);

    /// <summary>Google 聚合卡片的主标题：存在共享备注时以间隔号拼接在标题后。</summary>
    public static string FormatGoogleTitle(string? label)
        => string.IsNullOrWhiteSpace(label)
            ? GoogleAccountTitle
            : string.Concat(GoogleAccountTitle, " · ", label.Trim());

    /// <summary>
    /// 格式化已接入的 Google 子产品范围文案：顺序按 <see cref="GoogleProviders"/> 归一化，
    /// 无子产品时为 <c>尚未接入子服务</c>；传入的非 Google 来源被忽略。
    /// </summary>
    public static string FormatGoogleScope(IEnumerable<AiQuotaProviderKind> attached)
    {
        ArgumentNullException.ThrowIfNull(attached);

        string names = FormatGoogleScopeNames(attached);

        return names.Length == 0 ? "尚未接入子服务" : string.Concat("已接入 ", names);
    }

    /// <summary>
    /// 格式化 Google 聚合卡片的副标题：各已接入子产品的最新额度摘要，
    /// 一个子产品都没有可用数值时退回 <see cref="FormatGoogleScope"/> 的接入范围文案。
    /// </summary>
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

    /// <summary>取 Google 家族里最近一次同步的时刻，供聚合卡片底部展示；都没有时返回 <see langword="null"/>。</summary>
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

    /// <summary>
    /// 格式化 Google 聚合卡片底部的最近同步时刻：形如 <c>经篡改猴脚本同步 · 更新于 15:42</c>，
    /// 尚未有同步记录时为 <c>等待篡改猴脚本同步…</c>。接入范围由标题下摘要与各子产品分块展示。
    /// </summary>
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

    /// <summary>格式化 API Key 的可见状态，永不包含密钥内容。</summary>
    public static string FormatApiKeyState(bool configured) => configured ? ApiKeyConfigured : ApiKeyMissing;

    /// <summary>
    /// 计算「立即刷新」排队任务预计等待多少秒后由篡改猴脚本拉取。脚本按自身间隔轮询计划，
    /// 排队来源将在下一次计划请求中派发；此处仅执行纯时间推算，不启动计时器。
    /// </summary>
    /// <returns>向上取整的剩余秒数；从未检查或预计触发时刻已过时为 <see langword="null"/>。</returns>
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

    /// <summary>「立即刷新」按钮在排队期间的文案：可推算触发时刻时附带剩余秒数。</summary>
    public static string FormatBridgeQueueButton(
        DateTimeOffset? lastPlanCheckAt,
        int? scriptPollIntervalSeconds,
        DateTimeOffset now)
        => ComputeBridgeQueueCountdown(lastPlanCheckAt, scriptPollIntervalSeconds, now) is int seconds
            ? string.Create(CultureInfo.InvariantCulture, $"已加入更新队列（{seconds} 秒）")
            : QueueButtonWaiting;

    /// <summary>
    /// 格式化「浏览器同步脚本」卡片首行的状态行（ADR-0008）：端口绑定失败等启动错误优先于配对状态展示，
    /// 已配对且脚本已上报轮询间隔时附带显示轮询频率。
    /// </summary>
    /// <returns>
    /// 形如 <c>已配对 · 运行在 127.0.0.1:19820 · 脚本每 60 秒轮询 · 最近同步 15:42（Gemini · v0.3.0）</c> 的状态行。
    /// </returns>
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

    /// <summary>判断桥接状态行是否应呈现为告警态（启动失败）。</summary>
    public static bool IsBridgeAlarm(string? failureReason) => !string.IsNullOrWhiteSpace(failureReason);

    /// <summary>
    /// 格式化来源卡片的一行摘要，供收起态标题下的一句话使用：最多取前三个窗口，没有数据时为空串。
    /// </summary>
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
    /// 将单个额度窗口的核心数值格式化为简短文本：百分比类为已用比例（与进度条填充、三档语义色一致），
    /// 数额类形如 <c>¥24.5</c>，无可用数值时为 <c>--</c>。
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

    /// <summary>
    /// 格式化额度窗口的明细行，数值与重置倒计时用间隔号连接，形如 <c>78% · 2 小时 15 分后重置</c>；
    /// 没有重置信息时只有数值。
    /// </summary>
    public static string FormatWindowDetail(QuotaWindow window, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(window);

        string value = FormatWindowValue(window);
        string countdown = QuotaResetFormatter.FormatCountdown(window, now);

        return countdown.Length == 0 ? value : string.Concat(value, " · ", countdown);
    }

    /// <summary>
    /// 格式化进度条上方那一行：分组与窗口标签、可选的「已用 / 上限」明细，以及绝对重置时刻，
    /// 形如 <c>今日积分 · 65 / 400 · 20:15 重置</c>；没有重置时刻时只保留标签与明细。
    /// </summary>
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

    /// <summary>
    /// 把窗口的已用百分比与「已用 / 上限」明细拼成一段文本，形如 <c>64%</c> 或 <c>16%（65 / 400）</c>。
    /// </summary>
    private static string FormatPercentWithTotal(QuotaWindow window, double remainingPercent)
    {
        string value = CapsuleSummary.FormatPercent(QuotaUsage.UsedPercent(remainingPercent));

        return FormatUsedTotal(window) is string pair
            ? string.Concat(value, "（", pair, "）")
            : value;
    }

    /// <summary>
    /// 把窗口的「已用 / 上限」拼成一段明细文本，只对同时带合法数值的进度条窗口生效；
    /// 整数不带小数，积分这类计数保留 <c>65</c> 比 <c>65.00</c> 更贴近页面原文。
    /// </summary>
    /// <returns>形如 <c>65 / 400</c>；缺字段、非有限数、负数或上限不为正时为 <see langword="null"/>。</returns>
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

    /// <summary>把已确认是有限数的计数值格式化成不带小数的文本。</summary>
    private static string FormatCount(double value)
        => Math.Round(value, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture);

    /// <summary>把重置时刻格式化成「当天只给时分，七天内给周几，再远给日期」。</summary>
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

    /// <summary>判断窗口是否应以横向进度条展示（仅百分比类窗口有进度）。</summary>
    public static bool IsProgressWindow(QuotaWindow window)
    {
        ArgumentNullException.ThrowIfNull(window);

        return window.RemainingPercent is double percent && double.IsFinite(percent);
    }

    /// <summary>将已用比例裁剪至进度条有效区间；无百分比时为 0。</summary>
    public static double ProgressValue(QuotaWindow window)
    {
        ArgumentNullException.ThrowIfNull(window);

        return QuotaUsage.FillPercent(window.RemainingPercent);
    }

    /// <summary>
    /// 格式化来源的状态提示：失败返回原因，过期返回缓存时刻，正常返回空串。刷新失败时快照会保留上次
    /// 成功数据并标记为过期，此时 <see cref="AiQuotaSnapshot.Succeeded"/> 仍为 <see langword="true"/>，
    /// 失败原因记录于 <see cref="AiQuotaSnapshot.ErrorMessage"/>，因此过期分支须优先读取失败原因。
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

        return string.IsNullOrWhiteSpace(snapshot.ErrorMessage)
            ? string.Create(CultureInfo.InvariantCulture, $"缓存于 {time}")
            : FormatStaleReason(snapshot.ErrorMessage!, time);
    }

    /// <summary>
    /// 格式化网页源的状态行（ADR-0008）：新鲜数据返回 <c>更新于 15:42</c>（同步方式由卡片底部统一说明），
    /// 尚未同步返回 <c>等待篡改猴脚本同步…</c>，失效时引导返回浏览器重新登录。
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

    /// <summary>
    /// 卡片底部统一的更新时间行「经 &lt;更新方式&gt; 同步 · 更新于 &lt;时刻&gt;」，同步方式与时刻合并为一行，
    /// 使标题副文本只保留额度数值摘要。
    /// </summary>
    public static string FormatSyncFooter(AiQuotaProviderKind kind, AiQuotaSnapshot? snapshot)
    {
        string method = SyncMethodOf(kind);
        string prefix = char.IsAscii(method[0]) ? string.Concat("经 ", method, " 同步") : string.Concat("经", method, "同步");

        return string.Concat(
            prefix,
            " · ",
            FormatSnapshotTime(snapshot) is string time && time.Length > 0 ? time : NoSyncRecord);
    }

    /// <summary>获取来源的同步方式展示名，供卡片文案与测试共用。</summary>
    public static string SyncMethodOf(AiQuotaProviderKind kind)
        => kind == AiQuotaProviderKind.OpenCodeGo ? SyncMethodApiKey : SyncMethodUserscript;

    /// <summary>
    /// 卡片中间的状态提示行：仅在存在失败原因、缓存时刻或尚未同步时返回内容，
    /// 同步成功时返回空串（更新时间统一由 <see cref="FormatSyncFooter"/> 在底部展示）。
    /// </summary>
    public static string FormatSyncStatus(AiQuotaProviderKind kind, AiQuotaSnapshot? snapshot)
        => kind == AiQuotaProviderKind.OpenCodeGo
            ? FormatSnapshotStatus(snapshot)
            : FormatBridgeIssueStatus(snapshot);

    /// <summary>网页源的状态提示，同步成功时返回空串；失败与过期复用 <see cref="FormatBridgeSnapshotStatus"/> 的口径。</summary>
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

    /// <summary>格式化快照的更新时间行，形如 <c>更新于 14:05</c>；无采集时间时为空串。</summary>
    public static string FormatSnapshotTime(AiQuotaSnapshot? snapshot)
        => snapshot is null || snapshot.FetchedAt == default
            ? string.Empty
            : string.Concat("更新于 ", ClockText(snapshot.FetchedAt));

    /// <summary>将时刻换算为本地时区的 <c>HH:mm</c>。</summary>
    private static string ClockText(DateTimeOffset value)
        => value.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>把失效原因与缓存时刻拼成「原因（缓存于 HH:mm）。」，原因末尾的句号与空白先行剔除。</summary>
    private static string FormatStaleReason(string reason, string time)
        => string.Create(
            CultureInfo.InvariantCulture,
            $"{reason.TrimEnd('。', ' ', '\r', '\n')}（缓存于 {time}）。");

    /// <summary>将一个来源的各窗口压缩为紧凑摘要，供聚合卡片副标题展示；无可用百分比窗口时为空串。</summary>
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

    /// <summary>将传入来源收敛为「仅含 Google 子产品、按展示顺序排列、去重」的列表。</summary>
    private static IReadOnlyList<AiQuotaProviderKind> NormalizeGoogleKinds(IEnumerable<AiQuotaProviderKind> kinds)
    {
        var wanted = new HashSet<AiQuotaProviderKind>(kinds.Where(IsGoogleProvider));

        return [.. GoogleProviders.Where(wanted.Contains)];
    }

    /// <summary>将已接入的 Google 子产品名称按展示顺序拼接为 <c>Gemini / Stitch</c>，无子产品时为空串。</summary>
    private static string FormatGoogleScopeNames(IEnumerable<AiQuotaProviderKind> attached)
        => string.Join(" / ", NormalizeGoogleKinds(attached).Select(ProviderName));
}
