using System.Text.Json.Serialization;

namespace Pawland.Core.Capsules;

/// <summary>
/// 模型用量来源（ADR-0008）。Gemini Web、OpenCode Go、Antigravity Web 与 Stitch Web 按额度百分比采集，
/// WorkBuddy 与 DeepSeek Web 取积分或账户余额；网页源由篡改猴脚本推送，OpenCode Go 由应用直连接口。
/// </summary>
public enum AiQuotaProviderKind
{
    GeminiWeb = 0,
    WorkBuddy = 1,
    OpenCodeGo = 2,
    AntigravityWeb = 3,
    DeepSeekWeb = 4,
    StitchWeb = 5,
}

/// <summary>
/// 重置时刻的可信精度（ADR-0007）。各来源给出的信息粒度不同，界面据此决定展示形式：
/// 精确到秒时可显示具体时刻，仅精确到小时或天时只适合显示「约」。
/// </summary>
public enum ResetTimePrecision
{
    Unknown = 0,
    Day = 1,
    Hour = 2,
    Minute = 3,
    Second = 4,
}

/// <summary>额度已用比例的三档语义档位（ADR-0006：语义色严格独立于系统强调色）。</summary>
public enum QuotaUsageTone
{
    /// <summary>已用不足 80%：绿色。</summary>
    Success,

    /// <summary>已用 80%（含）到 100%（不含）：黄色。</summary>
    Caution,

    /// <summary>已用达到或超过 100%：红色。</summary>
    Critical,
}

/// <summary>
/// 额度「已用百分比」的换算与档位判定（ADR-0006、ADR-0007）。接口给出的始终是剩余比例，
/// 而设计规范按已用比例着色：已用 <c>&lt; 80%</c> 绿、<c>80%–99%</c> 黄、<c>≥ 100%</c> 红。
/// 设置页进度条与灵动岛双环共用这一口径，颜色因此不受系统强调色影响。
/// </summary>
public static class QuotaUsage
{
    /// <summary>从绿色转入黄色的已用比例下界。</summary>
    public const double CautionUsedPercent = 80.0;

    /// <summary>从黄色转入红色的已用比例下界。</summary>
    public const double CriticalUsedPercent = 100.0;

    /// <summary>把剩余比例换算成已用比例，不做裁剪；剩余比例缺失或非有限数时返回 <see langword="null"/>。</summary>
    public static double? UsedPercent(double? remainingPercent)
        => remainingPercent is double remaining && double.IsFinite(remaining)
            ? CriticalUsedPercent - remaining
            : null;

    /// <summary>取进度条与圆弧的填充比例：已用比例裁剪到 0–100，没有可用比例时为 0。</summary>
    public static double FillPercent(double? remainingPercent)
        => UsedPercent(remainingPercent) is double used ? Math.Clamp(used, 0.0, 100.0) : 0.0;

    /// <summary>
    /// 按已用比例取档位。非有限值按绿色处理，避免脏数据把整条进度条刷红。
    /// </summary>
    public static QuotaUsageTone FromUsed(double usedPercent)
    {
        if (!double.IsFinite(usedPercent))
        {
            return QuotaUsageTone.Success;
        }

        if (usedPercent >= CriticalUsedPercent)
        {
            return QuotaUsageTone.Critical;
        }

        return usedPercent >= CautionUsedPercent ? QuotaUsageTone.Caution : QuotaUsageTone.Success;
    }

    /// <summary>按剩余比例取档位，供只有剩余值的调用方直接使用；缺失时返回绿色。</summary>
    public static QuotaUsageTone FromRemaining(double? remainingPercent)
        => UsedPercent(remainingPercent) is double used ? FromUsed(used) : QuotaUsageTone.Success;
}

/// <summary>
/// 单个额度窗口（ADR-0007）。一个来源可能同时给出滚动、周、月等多个窗口，
/// 也可能只给剩余数值而非百分比，两种形态都用同一模型表达。
/// </summary>
public sealed class QuotaWindow
{
    /// <summary>所属分组，例如「Gemini Models」；不分组时为 <see langword="null"/>。</summary>
    public string? Group { get; set; }

    /// <summary>窗口标签，例如「5 小时」「每周」。</summary>
    public string Label { get; set; } = string.Empty;

    /// <summary>剩余百分比（0 到 100）；只提供数值额度时为 <see langword="null"/>。</summary>
    public double? RemainingPercent { get; set; }

    /// <summary>剩余数值，配合 <see cref="Unit"/> 使用；只提供百分比时为 <see langword="null"/>。</summary>
    public double? RemainingAmount { get; set; }

    /// <summary>已用数额，例如今日积分「已用 65」；与 <see cref="TotalAmount"/> 同时出现时界面补一段「已用 / 上限」明细。</summary>
    public double? UsedAmount { get; set; }

    /// <summary>总额度上限，例如今日积分「上限 400」；没有上限概念时为 <see langword="null"/>。</summary>
    public double? TotalAmount { get; set; }

    /// <summary>数值额度的单位，例如「次」「积分」；百分比窗口为空串。</summary>
    public string Unit { get; set; } = string.Empty;

    /// <summary>额度重置时刻；未知时为 <see langword="null"/>。</summary>
    public DateTimeOffset? ResetsAt { get; set; }

    /// <summary>
    /// 距快照时刻的剩余时长；没有重置信息时为 <see langword="null"/>。页面文案只给到
    /// 「6 天 4 小时」或「15:36」这种粒度时，倒计时本身也带同样量级的误差，由
    /// <see cref="ResetPrecision"/> 标注可信程度，界面不得当成精确到秒的时间。
    /// </summary>
    public TimeSpan? ResetCountdown { get; set; }

    /// <summary>
    /// <see cref="ResetsAt"/> 与 <see cref="ResetCountdown"/> 的可信精度：接口返回 ISO 时间戳时为
    /// <see cref="ResetTimePrecision.Second"/>，页面只给到分钟或小时时依次降级，没有重置信息时为
    /// <see cref="ResetTimePrecision.Unknown"/>。
    /// </summary>
    public ResetTimePrecision ResetPrecision { get; set; }

    /// <summary>重置倒计时文案，例如「2 小时 15 分后重置」；解析不到时为空串。</summary>
    public string ResetInText { get; set; } = string.Empty;

    /// <summary>该窗口是否以百分比表达，聚合器只取这类窗口计算最紧剩余比例。</summary>
    [JsonIgnore]
    public bool IsPercentage => RemainingPercent.HasValue;
}

/// <summary>
/// 单个模型用量来源的快照（ADR-0007）。同步或拉取失败也须返回实例，
/// 由 <see cref="Succeeded"/> 与 <see cref="ErrorMessage"/> 说明原因，不影响其他来源展示。
/// </summary>
public sealed class AiQuotaSnapshot
{
    private IReadOnlyList<QuotaWindow> _windows = [];

    /// <summary>来源类型标识。</summary>
    public AiQuotaProviderKind Provider { get; set; }

    /// <summary>面向界面的来源展示名称。</summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>套餐名称，例如「Google AI Pro」；未知时为空串。</summary>
    public string PlanName { get; set; } = string.Empty;

    /// <summary>脱敏后的账号标识（邮箱或昵称）；未知时为空串。</summary>
    public string AccountLabel { get; set; } = string.Empty;

    /// <summary>本次快照的数据获取时刻。</summary>
    public DateTimeOffset FetchedAt { get; set; }

    /// <summary>该来源下的所有额度窗口；反序列化到 <see langword="null"/> 时退回空集合。</summary>
    public IReadOnlyList<QuotaWindow> Windows
    {
        get => _windows;
        set => _windows = value ?? [];
    }

    /// <summary>本次同步或拉取是否成功。</summary>
    public bool Succeeded { get; set; } = true;

    /// <summary>失败原因摘要；成功时为 <see langword="null"/>。</summary>
    public string? ErrorMessage { get; set; }

    /// <summary>当前快照是否为失败后回退展示的历史缓存副本。</summary>
    public bool IsStale { get; set; }

    /// <summary>取该来源中百分比窗口的最紧剩余比例；无可用百分比窗口时为 <see langword="null"/>。</summary>
    public double? TightestRemainingPercent()
    {
        double? tightest = null;

        foreach (QuotaWindow window in _windows)
        {
            if (window?.RemainingPercent is not double percent || !double.IsFinite(percent))
            {
                continue;
            }

            double clamped = Math.Clamp(percent, 0.0, 100.0);
            if (tightest is null || clamped < tightest.Value)
            {
                tightest = clamped;
            }
        }

        return tightest;
    }

    /// <summary>将当前快照标记为失败并写入中文原因，窗口集合清空。</summary>
    internal AiQuotaSnapshot AsFailure(string message)
    {
        Succeeded = false;
        ErrorMessage = message;
        Windows = [];
        return this;
    }

    /// <summary>构造带中文失败原因的快照。</summary>
    internal static AiQuotaSnapshot CreateFailure(
        AiQuotaProviderKind provider,
        string displayName,
        DateTimeOffset fetchedAt,
        string message) => new()
        {
            Provider = provider,
            DisplayName = displayName,
            FetchedAt = fetchedAt,
            Succeeded = false,
            ErrorMessage = message,
            Windows = [],
        };
}

/// <summary>
/// 模型用量快照的离线缓存内容（ADR-0007）。仅保存每个来源最近一次「成功」的快照，
/// 不保存错误信息与事件日志，避免缓存文件演化为排障日志。
/// </summary>
public sealed class AiQuotaCacheState
{
    private IReadOnlyList<AiQuotaSnapshot> _snapshots = [];

    /// <summary>缓存写入时刻。</summary>
    public DateTimeOffset SavedAt { get; set; }

    /// <summary>各来源最近一次成功的快照；反序列化到 <see langword="null"/> 时退回空集合。</summary>
    public IReadOnlyList<AiQuotaSnapshot> Snapshots
    {
        get => _snapshots;
        set => _snapshots = value ?? [];
    }

    /// <summary>按来源查找缓存的快照；缓存中不存在时返回 <see langword="null"/>。</summary>
    public AiQuotaSnapshot? Find(AiQuotaProviderKind provider)
    {
        foreach (AiQuotaSnapshot snapshot in _snapshots)
        {
            if (snapshot is not null && snapshot.Provider == provider)
            {
                return snapshot;
            }
        }

        return null;
    }
}
