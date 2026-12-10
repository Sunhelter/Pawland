using System.Globalization;

namespace Pawland.Core.Capsules;

/// <summary>
/// 多源模型用量的聚合结果（ADR-0007）：收起态胶囊只展示最紧的百分比窗口，展开态再按来源展示明细。
/// 调用方只应传入已启用的来源快照，本类型不读取配置，避免聚合器反向依赖设置模型。
/// </summary>
public sealed class AiQuotaAggregate
{
    /// <summary>没有任何可用窗口或来源时的空聚合结果。</summary>
    public static AiQuotaAggregate Empty { get; } = new();

    /// <summary>最紧窗口所属的来源；没有百分比窗口时为 <see langword="null"/>。</summary>
    public AiQuotaProviderKind? TightestProvider { get; private init; }

    /// <summary>最紧窗口的标签；没有百分比窗口时为 <see langword="null"/>。</summary>
    public string? TightestLabel { get; private init; }

    /// <summary>最紧窗口的剩余百分比（0 到 100）。</summary>
    public double? TightestRemainingPercent { get; private init; }

    /// <summary>最紧窗口的剩余比例（0 到 1），供进度条直接使用。</summary>
    public double? TightestRemainingRatio { get; private init; }

    /// <summary>参与聚合的来源数量（按 <see cref="AiQuotaSnapshot.Provider"/> 去重）。</summary>
    public int ProviderCount { get; private init; }

    /// <summary>其中采集失败的来源数量。</summary>
    public int FailedProviderCount { get; private init; }

    /// <summary>
    /// 聚合若干来源快照，取出所有百分比窗口中最小的剩余比例；没有任何可用窗口时返回空结果而不抛异常。
    /// </summary>
    public static AiQuotaAggregate Create(IEnumerable<AiQuotaSnapshot> snapshots)
    {
        ArgumentNullException.ThrowIfNull(snapshots);

        var providers = new HashSet<AiQuotaProviderKind>();
        var failedProviders = new HashSet<AiQuotaProviderKind>();
        double? tightestPercent = null;
        AiQuotaProviderKind? tightestProvider = null;
        string? tightestLabel = null;

        foreach (AiQuotaSnapshot snapshot in snapshots)
        {
            if (snapshot is null)
            {
                continue;
            }

            providers.Add(snapshot.Provider);

            if (!snapshot.Succeeded)
            {
                failedProviders.Add(snapshot.Provider);
                continue;
            }

            foreach (QuotaWindow window in snapshot.Windows)
            {
                if (window?.RemainingPercent is not double percent || !double.IsFinite(percent))
                {
                    continue;
                }

                double clamped = Math.Clamp(percent, 0.0, 100.0);
                if (tightestPercent is null || clamped < tightestPercent.Value)
                {
                    tightestPercent = clamped;
                    tightestProvider = snapshot.Provider;
                    tightestLabel = window.Label;
                }
            }
        }

        return new AiQuotaAggregate
        {
            TightestProvider = tightestProvider,
            TightestLabel = tightestLabel,
            TightestRemainingPercent = tightestPercent,
            TightestRemainingRatio = tightestPercent is null ? null : tightestPercent.Value / 100.0,
            ProviderCount = providers.Count,
            FailedProviderCount = failedProviders.Count,
        };
    }
}

/// <summary>额度窗口在灵动岛双环上的角色（ADR-0007）。</summary>
public enum QuotaWindowRole
{
    Unknown = 0,
    Rolling = 1,
    Weekly = 2,
    Monthly = 3,
}

/// <summary>双环要展示的两个窗口：外环（滚动 / 5 小时）与内环（每周），缺失的一环为 <see langword="null"/>。</summary>
public readonly record struct RingWindows(QuotaWindow? Rolling, QuotaWindow? Weekly);

/// <summary>
/// 双环窗口选取器（ADR-0007）。各站点的窗口标签随界面语言变化（「滚动 5 小时」「每周」
/// 「Five Hour Limit Remaining」「Weekly Limit Remaining」），此处统一按语义归类，
/// 无法识别时按接口顺序回退，确保圆环始终拥有可展示的窗口。
/// </summary>
public static class QuotaWindowClassifier
{
    /// <summary>按标签判断窗口的周期角色；标签为空或无法识别时为 <see cref="QuotaWindowRole.Unknown"/>。</summary>
    public static QuotaWindowRole Classify(QuotaWindow window)
    {
        ArgumentNullException.ThrowIfNull(window);

        string label = window.Label;
        if (string.IsNullOrWhiteSpace(label))
        {
            return QuotaWindowRole.Unknown;
        }

        // 先判周与月：中文「每周」含「周」、「每月」含「月」，与时长词无交集；
        // 英文 weekly / monthly 也不会命中 hour。
        if (ContainsAny(label, "周", "week"))
        {
            return QuotaWindowRole.Weekly;
        }

        if (ContainsAny(label, "月", "month"))
        {
            return QuotaWindowRole.Monthly;
        }

        if (ContainsAny(label, "小时", "hour", "rolling", "滚动", "5h", "short"))
        {
            return QuotaWindowRole.Rolling;
        }

        return QuotaWindowRole.Unknown;
    }

    /// <summary>
    /// 从来源窗口中选取外环（5 小时 / 滚动）与内环（每周）窗口；仅有一个可用窗口时内环为空。
    /// </summary>
    public static RingWindows SelectRingWindows(IReadOnlyList<QuotaWindow> windows)
    {
        ArgumentNullException.ThrowIfNull(windows);

        QuotaWindow? shortWindow = null;
        QuotaWindow? weeklyWindow = null;

        foreach (QuotaWindow window in windows)
        {
            if (window?.RemainingPercent is not double percent || !double.IsFinite(percent))
            {
                continue;
            }

            switch (Classify(window))
            {
                case QuotaWindowRole.Rolling when shortWindow is null:
                    shortWindow = window;
                    break;
                case QuotaWindowRole.Weekly when weeklyWindow is null:
                    weeklyWindow = window;
                    break;
                default:
                    break;
            }
        }

        // 标签无法识别或窗口未命名时按接口顺序回退：首个窗口作外环、第二个作内环。
        foreach (QuotaWindow window in windows)
        {
            if (shortWindow is null && IsUsable(window, except: weeklyWindow))
            {
                shortWindow = window;
                continue;
            }

            if (weeklyWindow is null && IsUsable(window, except: shortWindow))
            {
                weeklyWindow = window;
            }
        }

        return new RingWindows(shortWindow, weeklyWindow);
    }

    /// <summary>判断窗口是否可用于双环，并排除已经被另一环占用的实例。</summary>
    private static bool IsUsable(QuotaWindow? window, QuotaWindow? except)
        => window is not null
            && !ReferenceEquals(window, except)
            && window.RemainingPercent is double percent
            && double.IsFinite(percent);

    /// <summary>判断文本是否包含任意一个片段（忽略大小写）。</summary>
    private static bool ContainsAny(string text, params string[] markers)
    {
        foreach (string marker in markers)
        {
            if (text.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// 额度窗口重置倒计时的格式化器（ADR-0007）。按 <see cref="QuotaWindow.ResetPrecision"/> 决定展示粒度，
/// 不虚构页面未提供的精度（例如仅提供「15:36」时不显示秒）。
/// </summary>
/// <remarks>
/// 倒计时优先根据 <see cref="QuotaWindow.ResetsAt"/> 与当前时刻实时计算：快照中的
/// <see cref="QuotaWindow.ResetCountdown"/> 仅反映采集时刻的存量，界面停留时不会递减。
/// 精度未知且无重置时刻、或已过重置时刻时返回空串，由界面隐藏倒计时。
/// </remarks>
public static class QuotaResetFormatter
{
    /// <summary>倒计时文案的统一后缀。</summary>
    public const string Suffix = "后重置";

    public static string FormatCountdown(QuotaWindow window, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(window);

        return FormatCountdown(window.ResetCountdown, window.ResetsAt, window.ResetPrecision, now);
    }

    /// <summary>
    /// 将重置时刻或存量倒计时格式化为面向用户的文案，形如 <c>2 小时 15 分后重置</c>；
    /// 无可用重置信息时返回空串。
    /// </summary>
    public static string FormatCountdown(
        TimeSpan? countdown,
        DateTimeOffset? resetsAt,
        ResetTimePrecision precision,
        DateTimeOffset now)
    {
        // 精度与时刻均缺失时界面隐藏倒计时，不虚构展示文本。
        if (precision == ResetTimePrecision.Unknown && resetsAt is null)
        {
            return string.Empty;
        }

        TimeSpan remaining;
        if (resetsAt is DateTimeOffset at)
        {
            remaining = at - now;
        }
        else if (countdown is TimeSpan stored)
        {
            remaining = stored;
        }
        else
        {
            return string.Empty;
        }

        if (remaining <= TimeSpan.Zero)
        {
            // 已过重置时刻表明数据过期，交由界面展示缓存时刻，不显示负倒计时。
            return string.Empty;
        }

        // 仅提供时刻且无精度标注时按分钟展示：拥有时刻的来源至少精确到分钟。
        ResetTimePrecision level = precision == ResetTimePrecision.Unknown
            ? ResetTimePrecision.Minute
            : precision;

        return level switch
        {
            ResetTimePrecision.Day => FormatDays(remaining),
            ResetTimePrecision.Hour => FormatHours(remaining),
            ResetTimePrecision.Minute => FormatMinutes(remaining),
            _ => FormatSeconds(remaining),
        };
    }

    /// <summary>仅精确到天：不足一天时显示「不足 1 天」，避免展示可能被误读的小时数。</summary>
    private static string FormatDays(TimeSpan remaining)
    {
        int days = (int)Math.Floor(remaining.TotalDays);
        return days >= 1
            ? string.Create(CultureInfo.InvariantCulture, $"{days} 天{Suffix}")
            : string.Create(CultureInfo.InvariantCulture, $"不足 1 天{Suffix}");
    }

    /// <summary>精确到小时：超过一天时附加天数，不足一小时时显示「不足 1 小时」。</summary>
    private static string FormatHours(TimeSpan remaining)
    {
        int days = (int)Math.Floor(remaining.TotalDays);
        int hours = remaining.Hours;

        if (days >= 1)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{days} 天 {hours} 小时{Suffix}");
        }

        return hours >= 1
            ? string.Create(CultureInfo.InvariantCulture, $"{hours} 小时{Suffix}")
            : string.Create(CultureInfo.InvariantCulture, $"不足 1 小时{Suffix}");
    }

    /// <summary>精确到分钟：按「天 / 小时 / 分钟」逐级收敛，省略为 0 的高位单位。</summary>
    private static string FormatMinutes(TimeSpan remaining)
    {
        int days = (int)Math.Floor(remaining.TotalDays);
        int hours = remaining.Hours;
        int minutes = remaining.Minutes;

        if (days >= 1)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{days} 天 {hours} 小时{Suffix}");
        }

        if (hours >= 1)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{hours} 小时 {minutes} 分{Suffix}");
        }

        return minutes >= 1
            ? string.Create(CultureInfo.InvariantCulture, $"{minutes} 分钟{Suffix}")
            : string.Create(CultureInfo.InvariantCulture, $"不足 1 分钟{Suffix}");
    }

    /// <summary>精确到秒：仅在接口直接提供时间戳时使用。</summary>
    private static string FormatSeconds(TimeSpan remaining)
    {
        int days = (int)Math.Floor(remaining.TotalDays);
        int hours = remaining.Hours;
        int minutes = remaining.Minutes;
        int seconds = remaining.Seconds;

        if (days >= 1)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{days} 天 {hours} 小时{Suffix}");
        }

        if (hours >= 1)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{hours} 小时 {minutes} 分{Suffix}");
        }

        if (minutes >= 1)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{minutes} 分 {seconds} 秒{Suffix}");
        }

        return seconds >= 1
            ? string.Create(CultureInfo.InvariantCulture, $"{seconds} 秒{Suffix}")
            : string.Create(CultureInfo.InvariantCulture, $"不足 1 秒{Suffix}");
    }
}
