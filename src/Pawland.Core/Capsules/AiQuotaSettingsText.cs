using System.Globalization;
using System.Text;
using Pawland.Core.AiQuota;
using Pawland.Core.AiQuota.Bridge;

namespace Pawland.Core.Capsules;

/// <summary>
/// 设置窗口「模型用量」页的文案与状态判定（ADR-0006、ADR-0007、ADR-0008）。
/// </summary>
/// <remarks>
/// <para>这里只产出纯文本与布尔结果，不引用任何 WPF 类型，便于单元测试直接覆盖：
/// 凭据只有「已配置 / 未配置」两种可见状态，任何情况下都不回显明文；网页源只展示同步时刻与来源。</para>
/// <para>额度明细与灵动岛双环分工（ADR-0006）：设置页用横向进度条展示每个百分比窗口，
/// 所以这里只需要窗口的标签、已用比例与按精度格式化的重置倒计时，不再挑选双环窗口。</para>
/// </remarks>
public static class AiQuotaSettingsText
{
    /// <summary>API Key 已保存时展示的状态。</summary>
    public const string ApiKeyConfigured = "已配置（Windows 本地加密）";

    /// <summary>API Key 未保存时展示的状态。</summary>
    public const string ApiKeyMissing = "未配置";

    /// <summary>篡改猴脚本尚未配对时的状态行。</summary>
    public const string BridgeUnpaired = "未配对 · 请先安装脚本并点击一键配对";

    /// <summary>篡改猴脚本已配对但本轮还没同步过时的状态行。</summary>
    public const string BridgeWaiting = "等待篡改猴脚本同步…";

    /// <summary>OpenCode Go 的同步方式展示名：个人 API Key 直连接口，不经过篡改猴脚本。</summary>
    public const string SyncMethodApiKey = "API Key";

    /// <summary>网页源的同步方式展示名：篡改猴脚本在浏览器内读取后经本机桥接推送。</summary>
    public const string SyncMethodUserscript = "篡改猴脚本";

    /// <summary>从来没有同步过（或本机没有缓存）时的更新时间写法。</summary>
    public const string NoSyncRecord = "尚无同步记录";

    /// <summary>已排进手动更新队列、等待脚本下一次轮询时同步的状态行。</summary>
    public const string BridgeQueued = "已加入更新队列，将在篡改猴脚本下一次轮询时同步。";

    /// <summary>无法推算脚本下一次轮询触发时刻时的排队提示。</summary>
    public const string BridgeQueueWaiting = "已加入更新队列（等待浏览器脚本轮询…）";

    /// <summary>Google 聚合卡片的标题。</summary>
    public const string GoogleAccountTitle = "Google 账号";

    /// <summary>额度数值缺失时的占位符。</summary>
    public const string ValuePlaceholder = "--";

    /// <summary>
    /// 各来源在设置页里的展示名，与「添加账号」弹窗的服务下拉框、灵动岛「固定来源」下拉框同一套。
    /// </summary>
    /// <param name="kind">AI 额度来源。</param>
    /// <returns>形如 <c>Gemini</c>、<c>OpenCode Go</c>、<c>DeepSeek</c>。</returns>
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

    /// <summary>
    /// 各来源在设置页里的排列顺序，「已接入账号」列表与两个来源下拉框共用这一份。
    /// </summary>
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
    /// Google 家族的子产品（ADR-0008 演进）：三者共享 <c>.google.com</c> 登录态，
    /// 设置页据此合并为一张聚合卡片与一个统一入口。
    /// </summary>
    /// <remarks>顺序即聚合卡片内子产品的展示顺序，新增 Google 子产品时只改这一处。</remarks>
    public static IReadOnlyList<AiQuotaProviderKind> GoogleProviders { get; } =
    [
        AiQuotaProviderKind.GeminiWeb,
        AiQuotaProviderKind.AntigravityWeb,
        AiQuotaProviderKind.StitchWeb,
    ];

    /// <summary>判断某个来源是否属于共享 Google 登录态的家族。</summary>
    /// <param name="kind">AI 额度来源。</param>
    /// <returns>Gemini / Antigravity / Stitch 返回 <see langword="true"/>。</returns>
    public static bool IsGoogleProvider(AiQuotaProviderKind kind)
        => GoogleProviders.Contains(kind);

    /// <summary>Google 聚合卡片的主标题：有共享备注时用间隔号拼在标题后。</summary>
    /// <param name="label">共享备注，可以为 <see langword="null"/> 或空白。</param>
    /// <returns>形如 <c>Google 账号</c> 或 <c>Google 账号 · 个人</c>。</returns>
    public static string FormatGoogleTitle(string? label)
        => string.IsNullOrWhiteSpace(label)
            ? GoogleAccountTitle
            : string.Concat(GoogleAccountTitle, " · ", label.Trim());

    /// <summary>格式化已接入的 Google 子产品范围文案。</summary>
    /// <param name="attached">已接入（已添加过账号）的 Google 子产品，按任意顺序传入。</param>
    /// <returns>
    /// 形如 <c>已接入 Gemini / Stitch</c>；顺序按 <see cref="GoogleProviders"/> 归一，
    /// 一个都没有时为 <c>尚未接入子服务</c>。
    /// </returns>
    /// <remarks>传入非 Google 来源会被忽略，避免调用方把整份已接入清单直接丢进来。</remarks>
    public static string FormatGoogleScope(IEnumerable<AiQuotaProviderKind> attached)
    {
        ArgumentNullException.ThrowIfNull(attached);

        string names = FormatGoogleScopeNames(attached);

        return names.Length == 0 ? "尚未接入子服务" : string.Concat("已接入 ", names);
    }

    /// <summary>
    /// 格式化 Google 聚合卡片的副标题：各已接入子产品的最新额度摘要。
    /// </summary>
    /// <param name="attached">已接入的 Google 子产品。</param>
    /// <param name="snapshots">各来源的最新快照，缺项按「没有数据」处理。</param>
    /// <returns>
    /// 形如 <c>Gemini 64% / 92% · Stitch 16%（65 / 400）</c>；
    /// 一个子产品都没有可用数值时退回 <see cref="FormatGoogleScope"/> 的接入范围文案。
    /// </returns>
    /// <remarks>
    /// 每个子产品最多取两个百分比窗口，够区分「5 小时」与「每周」；
    /// 带「已用 / 上限」的积分类窗口补一段紧凑明细，与卡片内进度条标题同口径。
    /// </remarks>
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

    /// <summary>取 Google 家族里最近一次同步的时刻，供聚合卡片底部展示。</summary>
    /// <param name="attached">已接入的 Google 子产品。</param>
    /// <param name="snapshots">各来源的最新快照，缺项按「没有数据」处理。</param>
    /// <returns>各子产品 <see cref="AiQuotaSnapshot.FetchedAt"/> 的最大值；都没有时返回 <see langword="null"/>。</returns>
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

    /// <summary>格式化 Google 聚合卡片底部的最近同步时刻。</summary>
    /// <param name="attached">已接入的 Google 子产品。</param>
    /// <param name="snapshots">各来源的最新快照，缺项按「没有数据」处理。</param>
    /// <returns>
    /// 形如 <c>经篡改猴脚本同步 · 更新于 15:42</c>；
    /// 还没有任何同步记录时为 <c>等待篡改猴脚本同步…</c>。
    /// </returns>
    /// <remarks>
    /// 接入范围已经由标题下的额度摘要和各子产品分块说清了，底部不再重复「接入范围：…」，
    /// 这里只留同步方式与时间，与单来源卡片保持同一句式。
    /// </remarks>
    public static string FormatGoogleFooter(
        IEnumerable<AiQuotaProviderKind> attached,
        IReadOnlyDictionary<AiQuotaProviderKind, AiQuotaSnapshot>? snapshots)
    {
        ArgumentNullException.ThrowIfNull(attached);

        if (FindLatestGoogleSync(attached, snapshots) is not DateTimeOffset latest)
        {
            return BridgeWaiting;
        }

        string time = latest.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);

        return string.Concat("经", SyncMethodUserscript, "同步 · 更新于 ", time);
    }

    /// <summary>
    /// 把一个来源的各窗口压成一段紧凑摘要，供聚合卡片副标题使用。
    /// </summary>
    /// <param name="snapshot">来源快照。</param>
    /// <returns>形如 <c>64% / 92%</c> 或 <c>16%（65 / 400）</c>；没有可用百分比窗口时为空串。</returns>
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

            string value = CapsuleSummary.FormatPercent(QuotaUsage.UsedPercent(percent));

            parts.Add(FormatUsedTotal(window) is string pair
                ? string.Concat(value, "（", pair, "）")
                : value);
        }

        return string.Join(" / ", parts);
    }

    /// <summary>把传入的来源收敛成「只含 Google 子产品、按展示顺序、去重」的列表。</summary>
    /// <param name="kinds">任意来源集合。</param>
    private static IReadOnlyList<AiQuotaProviderKind> NormalizeGoogleKinds(IEnumerable<AiQuotaProviderKind> kinds)
    {
        var wanted = new HashSet<AiQuotaProviderKind>(kinds.Where(IsGoogleProvider));

        return [.. GoogleProviders.Where(wanted.Contains)];
    }

    /// <summary>把已接入的 Google 子产品名按展示顺序拼成 <c>Gemini / Stitch</c>。</summary>
    /// <param name="attached">任意来源集合，非 Google 来源会被忽略。</param>
    /// <returns>没有任何 Google 子产品时为空串。</returns>
    private static string FormatGoogleScopeNames(IEnumerable<AiQuotaProviderKind> attached)
        => string.Join(" / ", NormalizeGoogleKinds(attached).Select(ProviderName));

    /// <summary>格式化 API Key 的可见状态，永不包含密钥内容。</summary>
    /// <param name="configured">凭据槽位里是否已保存 Key。</param>
    /// <returns>「已配置（Windows 本地加密）」或「未配置」。</returns>
    public static string FormatApiKeyState(bool configured) => configured ? ApiKeyConfigured : ApiKeyMissing;

    /// <summary>
    /// 计算「立即刷新」排队任务预计还要等多少秒才会被篡改猴脚本带走。
    /// </summary>
    /// <param name="lastPlanCheckAt">脚本最近一次通过鉴权的计划检查时刻；从未检查过时为 <see langword="null"/>。</param>
    /// <param name="scriptPollIntervalSeconds">
    /// 脚本上报的轮询间隔；未上报（<see langword="null"/>）时按
    /// <see cref="QuotaBridgeProtocol.DefaultPollIntervalSeconds"/> 计，越界值按上下限裁剪。
    /// </param>
    /// <param name="now">当前时刻。</param>
    /// <returns>
    /// 向上取整的剩余秒数；从未检查过、或预计触发时刻已过（脚本该来没来）时为 <see langword="null"/>，
    /// 由调用方退回「等待浏览器脚本唤醒」的说法。
    /// </returns>
    /// <remarks>
    /// 脚本按自己的间隔轮询计划，排队中的来源只有在下一次计划请求里才会被带走；
    /// 这里只做纯时间推算，不启动任何计时器，界面按需调用即可。
    /// </remarks>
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

    /// <summary>格式化排队状态行：能推算出生效时刻时给出倒计时，否则说明在等脚本唤醒。</summary>
    /// <param name="lastPlanCheckAt">脚本最近一次通过鉴权的计划检查时刻。</param>
    /// <param name="scriptPollIntervalSeconds">脚本上报的轮询间隔，未上报时按默认 60 秒。</param>
    /// <param name="now">当前时刻。</param>
    /// <returns>
    /// 形如 <c>已加入更新队列（约 23 秒后触发）</c>；无法推算时为
    /// <see cref="BridgeQueueWaiting"/>。
    /// </returns>
    public static string FormatBridgeQueueStatus(
        DateTimeOffset? lastPlanCheckAt,
        int? scriptPollIntervalSeconds,
        DateTimeOffset now)
        => ComputeBridgeQueueCountdown(lastPlanCheckAt, scriptPollIntervalSeconds, now) is int seconds
            ? string.Create(CultureInfo.InvariantCulture, $"已加入更新队列（约 {seconds} 秒后触发）")
            : BridgeQueueWaiting;

    /// <summary>
    /// 「立即刷新」按钮在排队期间的文案：能推算触发时刻时附带剩余秒数。
    /// </summary>
    /// <param name="lastPlanCheckAt">最近一次通过鉴权的计划检查时刻。</param>
    /// <param name="scriptPollIntervalSeconds">脚本上报的轮询间隔（秒）。</param>
    /// <param name="now">当前时刻。</param>
    public static string FormatBridgeQueueButton(
        DateTimeOffset? lastPlanCheckAt,
        int? scriptPollIntervalSeconds,
        DateTimeOffset now)
        => ComputeBridgeQueueCountdown(lastPlanCheckAt, scriptPollIntervalSeconds, now) is int seconds
            ? string.Create(CultureInfo.InvariantCulture, $"已加入更新队列（{seconds} 秒）")
            : QueueButtonWaiting;

    /// <summary>按钮在排队但算不出触发时刻时的写法。</summary>
    public const string QueueButtonWaiting = "已加入更新队列";

    /// <summary>
    /// 格式化「浏览器同步脚本」卡片首行的状态行（ADR-0008）。
    /// </summary>
    /// <param name="paired">是否已配对（本地存有有效令牌）。</param>
    /// <param name="port">本地桥接端口，未启动时传 0。</param>
    /// <param name="failureReason">桥接启动失败的中文原因，正常时为 <see langword="null"/>。</param>
    /// <param name="lastSyncAt">最近一次被接受的脚本同步时刻。</param>
    /// <param name="lastProvider">最近一次同步所属来源。</param>
    /// <param name="scriptVersion">最近一次同步所带脚本版本。</param>
    /// <param name="scriptPollIntervalSeconds">脚本经 <c>X-Pawland-Poll-Seconds</c> 上报的轮询间隔（秒）；未上报或非正数时省略。</param>
    /// <returns>形如 <c>已配对 · 运行在 127.0.0.1:19820 · 脚本每 60 秒检查 · 最近同步 15:42（Gemini · v0.3.0）</c> 的状态行。</returns>
    /// <remarks>端口绑定失败等启动错误优先于配对状态展示；已配对且脚本已上报轮询间隔时附带显示检查频率。</remarks>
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

        // 端口为 0 说明桥接没跑起来，baseText 已经退回「未配对」，后面不能再接同步时刻。
        if (!paired || port <= 0)
        {
            return baseText;
        }

        var status = new StringBuilder(baseText);

        if (scriptPollIntervalSeconds is int pollSeconds and > 0)
        {
            status.Append(CultureInfo.InvariantCulture, $" · 脚本每 {pollSeconds} 秒检查");
        }

        if (lastSyncAt is not DateTimeOffset synced)
        {
            return status.ToString();
        }

        string time = synced.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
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
            ? string.Concat(status, " · 最近同步 ", time)
            : string.Concat(status, " · 最近同步 ", time, "（", detail, "）");
    }

    /// <summary>判断桥接状态行是否应呈现为告警态（启动失败）。</summary>
    /// <param name="failureReason">桥接启动失败的中文原因，正常时为 <see langword="null"/>。</param>
    /// <returns>需要告警配色时为 <see langword="true"/>。</returns>
    public static bool IsBridgeAlarm(string? failureReason) => !string.IsNullOrWhiteSpace(failureReason);

    /// <summary>格式化来源卡片的一行摘要，供收起态标题下的一句话使用。</summary>
    /// <param name="snapshot">来源快照，可以为 <see langword="null"/>。</param>
    /// <returns>形如 <c>5 小时 64% · 每周 92%</c>；最多取前三个窗口，没有数据时为空串。</returns>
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
                string summary = string.Concat(
                    label,
                    " ",
                    CapsuleSummary.FormatPercent(QuotaUsage.UsedPercent(percent)));

                // 带「已用 / 上限」的窗口补一段紧凑明细，例如「今日积分 16%（65 / 400）」。
                if (FormatUsedTotal(window) is string pair)
                {
                    summary = string.Concat(summary, "（", pair, "）");
                }

                parts.Add(summary);
                continue;
            }

            if (window.RemainingAmount is double amount && double.IsFinite(amount))
            {
                parts.Add(string.Concat(label, " ", CapsuleSummary.FormatAmount(amount, window.Unit)));
            }
        }

        return string.Join(" · ", parts);
    }

    /// <returns>
    /// 百分比类形如 <c>78%</c>（已用比例，与进度条填充、三档语义色同一口径），
    /// 数额类形如 <c>¥24.5</c>；没有可用数值时为 <c>--</c>。
    /// </returns>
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

    /// <summary>格式化额度窗口的明细行，数值与重置倒计时用间隔号连接。</summary>
    /// <param name="window">额度窗口。</param>
    /// <param name="now">当前时刻，用于把重置时刻换算成倒计时。</param>
    /// <returns>形如 <c>78% · 2 小时 15 分后重置</c>；没有重置信息时只有数值。</returns>
    public static string FormatWindowDetail(QuotaWindow window, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(window);

        string value = FormatWindowValue(window);
        string countdown = QuotaResetFormatter.FormatCountdown(window, now);

        return countdown.Length == 0 ? value : string.Concat(value, " · ", countdown);
    }

    /// <summary>格式化进度条上方那一行：窗口标签 + 绝对重置时刻。</summary>
    /// <param name="window">额度窗口。</param>
    /// <param name="now">当前时刻，用于决定显示时分、周几还是日期。</param>
    /// <returns>
    /// 形如 <c>5 小时 · 20:15 重置</c>；带「已用 / 上限」明细时形如
    /// <c>今日积分 · 65 / 400 · 20:15 重置</c>；没有重置时刻时只有标签。
    /// </returns>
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
    /// 把窗口的「已用 / 上限」拼成一段明细文本，只对同时带合法数值的进度条窗口生效。
    /// </summary>
    /// <param name="window">额度窗口。</param>
    /// <returns>形如 <c>65 / 400</c>；缺字段、非有限数、负数或上限不为正时为 <see langword="null"/>。</returns>
    /// <remarks>整数不带小数：积分这类计数保留 <c>65</c> 比 <c>65.00</c> 更贴近页面原文。</remarks>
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

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{FormatCount(used)} / {FormatCount(total)}");
    }

    /// <summary>把计数值格式化成不带小数的文本。</summary>
    /// <param name="value">已确认是有限数的计数值。</param>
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

    /// <summary>判断某个窗口是否应以横向进度条展示（只有百分比类窗口有进度可言）。</summary>
    /// <returns>剩余比例为有限数时为 <see langword="true"/>。</returns>
    public static bool IsProgressWindow(QuotaWindow window)
    {
        ArgumentNullException.ThrowIfNull(window);

        return window.RemainingPercent is double percent && double.IsFinite(percent);
    }

    /// <summary>把已用比例裁到进度条可用的区间。</summary>
    /// <returns>0 到 100 的填充值；没有百分比时为 0。</returns>
    public static double ProgressValue(QuotaWindow window)
    {
        ArgumentNullException.ThrowIfNull(window);

        return QuotaUsage.FillPercent(window.RemainingPercent);
    }

    /// <summary>格式化来源的状态提示：失败给原因，过期给缓存时刻，正常返回空串。</summary>
    /// <remarks>
    /// 刷新失败时快照会退化成「上次成功数据的过期副本」，此时 <see cref="AiQuotaSnapshot.Succeeded"/>
    /// 仍为 <see langword="true"/>，失败原因只留在 <see cref="AiQuotaSnapshot.ErrorMessage"/>。
    /// 因此过期分支必须先看原因，否则会话失效这类问题在界面上完全看不出来。
    /// </remarks>
    /// <param name="snapshot">来源快照，可以为 <see langword="null"/>。</param>
    /// <returns>一到两句中文提示；没有异常状态时为空串。</returns>
    public static string FormatSnapshotStatus(AiQuotaSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return "尚未采集，点下方的按钮连接一次。";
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

        string time = snapshot.FetchedAt.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);

        if (!string.IsNullOrWhiteSpace(snapshot.ErrorMessage))
        {
            // 退化成缓存时把失效原因放在前面，时刻只作补充说明。
            string reason = snapshot.ErrorMessage!.TrimEnd('。', ' ', '\r', '\n');

            return string.Create(
                CultureInfo.InvariantCulture,
                $"{reason}；当前显示 {time} 的数据。");
        }

        return string.Create(
            CultureInfo.InvariantCulture,
            $"显示 {time} 的缓存数据");
    }

    /// <summary>
    /// 来源开关被关掉后的状态提示：明确说明已经停止更新，并给上次数据的时刻，
    /// 避免把旧数据当成刚拉到的新结果。
    /// </summary>
    /// <param name="snapshot">来源快照，可以为 <see langword="null"/>。</param>
    /// <returns>形如 <c>已暂停更新，显示 14:05 的数据</c>；从未采集过时为 <c>已暂停更新</c>。</returns>
    public static string FormatPausedStatus(AiQuotaSnapshot? snapshot)
    {
        if (snapshot is null || snapshot.FetchedAt == default)
        {
            return "已暂停更新，打开开关后重新采集。";
        }

        return string.Create(
            CultureInfo.InvariantCulture,
            $"已暂停更新，显示 {snapshot.FetchedAt.ToLocalTime():HH:mm} 的数据");
    }

    /// <summary>
    /// 格式化网页源的状态行：口径是「篡改猴脚本同步」，不再提浏览器会话或重新连接（ADR-0008）。
    /// </summary>
    /// <param name="snapshot">来源快照，可以为 <see langword="null"/>。</param>
    /// <returns>
    /// 有新鲜数据时只给 <c>更新于 15:42</c>（同步方式由卡片底部统一说明）；尚未同步时为
    /// <c>等待篡改猴脚本同步…</c>；失效时给出回浏览器重新登录的引导。
    /// </returns>
    public static string FormatBridgeSnapshotStatus(AiQuotaSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return BridgeWaiting;
        }

        string time = snapshot.FetchedAt == default
            ? string.Empty
            : snapshot.FetchedAt.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);

        if (!snapshot.Succeeded)
        {
            // 失效原因由桥接摄入时给出（已含「回浏览器重新登录」的引导），没有原因时补一句中性说明。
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
                    : string.Create(CultureInfo.InvariantCulture, $"{BridgeWaiting}当前显示 {time} 的同步数据。");
            }

            // 与 FormatSnapshotStatus 同口径：去掉句号后用分号接上「当前显示…」，避免两句粘在一起。
            string reason = snapshot.ErrorMessage!.TrimEnd('。', ' ', '\r', '\n');

            return time.Length == 0
                ? reason
                : string.Create(CultureInfo.InvariantCulture, $"{reason}；当前显示 {time} 的同步数据。");
        }

        return time.Length == 0
            ? string.Empty
            : string.Create(CultureInfo.InvariantCulture, $"更新于 {time}");
    }

    /// <summary>
    /// 卡片底部统一的更新时间行：「经 &lt;更新方式&gt; 同步 · 更新于 &lt;时刻&gt;」。
    /// </summary>
    /// <param name="kind">AI 额度来源，决定更新方式文案。</param>
    /// <param name="snapshot">来源快照，可以为 <see langword="null"/>。</param>
    /// <returns>
    /// OpenCode Go 形如 <c>经 API Key 同步 · 更新于 20:36</c>，网页源形如
    /// <c>经篡改猴脚本同步 · 更新于 20:34</c>；没有同步记录时为
    /// <c>经 API Key 同步 · 尚无同步记录</c>。
    /// </returns>
    /// <remarks>
    /// 卡片里原来分两处写「经…同步」与「更新于…」，读起来像两条互不相干的信息；
    /// 现在合并成同一句，标题下那行摘要也只留额度数值。
    /// </remarks>
    public static string FormatSyncFooter(AiQuotaProviderKind kind, AiQuotaSnapshot? snapshot)
    {
        string method = SyncMethodOf(kind);
        string prefix = char.IsAscii(method[0]) ? string.Concat("经 ", method, " 同步") : string.Concat("经", method, "同步");

        return string.Concat(
            prefix,
            " · ",
            FormatSnapshotTime(snapshot) is string time && time.Length > 0 ? time : NoSyncRecord);
    }

    /// <summary>取来源的同步方式展示名，供卡片文案与测试共用。</summary>
    /// <param name="kind">AI 额度来源。</param>
    /// <returns>OpenCode Go 为 <c>API Key</c>，其余网页源为 <c>篡改猴脚本</c>。</returns>
    public static string SyncMethodOf(AiQuotaProviderKind kind)
        => kind == AiQuotaProviderKind.OpenCodeGo ? SyncMethodApiKey : SyncMethodUserscript;

    /// <summary>
    /// 卡片中间那行状态提示：只讲问题（失败原因、缓存时刻、尚未同步），
    /// 同步成功时返回空串——更新时间统一由 <see cref="FormatSyncFooter"/> 在底部给。
    /// </summary>
    /// <param name="kind">AI 额度来源。</param>
    /// <param name="snapshot">来源快照，可以为 <see langword="null"/>。</param>
    /// <returns>需要提示时的中文文案；一切正常时为空串。</returns>
    public static string FormatSyncStatus(AiQuotaProviderKind kind, AiQuotaSnapshot? snapshot)
        => kind == AiQuotaProviderKind.OpenCodeGo
            ? FormatSnapshotStatus(snapshot)
            : FormatBridgeIssueStatus(snapshot);

    /// <summary>
    /// 网页源的状态提示，同步成功时返回空串（不再复述「经篡改猴脚本同步」）。
    /// </summary>
    /// <param name="snapshot">来源快照，可以为 <see langword="null"/>。</param>
    /// <returns>尚未同步时为等待提示；失败与过期沿用 <see cref="FormatBridgeSnapshotStatus"/> 的口径。</returns>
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

    /// <param name="snapshot">来源快照，可以为 <see langword="null"/>。</param>
    /// <returns>形如 <c>更新于 14:05</c>；没有采集时间时为空串。</returns>
    public static string FormatSnapshotTime(AiQuotaSnapshot? snapshot)
        => snapshot is null || snapshot.FetchedAt == default
            ? string.Empty
            : string.Create(
                CultureInfo.InvariantCulture,
                $"更新于 {snapshot.FetchedAt.ToLocalTime():HH:mm}");
}
