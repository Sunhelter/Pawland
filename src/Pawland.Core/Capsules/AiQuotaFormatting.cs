using System.Globalization;

namespace Pawland.Core.Capsules;

/// <summary>
/// 多源模型用量聚合结果
/// </summary>
public sealed class AiQuotaAggregate
{
    public static AiQuotaAggregate Empty { get; } = new();

    public AiQuotaProviderKind? TightestProvider { get; private init; }

    public string? TightestLabel { get; private init; }

    public double? TightestRemainingPercent { get; private init; }

    public double? TightestRemainingRatio { get; private init; }

    public int ProviderCount { get; private init; }

    public int FailedProviderCount { get; private init; }

    /// <summary>
    /// 聚合最紧百分比窗口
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

/// <summary>
/// 额度窗口周期角色
/// </summary>
public enum QuotaWindowRole
{
    Unknown = 0,
    Rolling = 1,
    Weekly = 2,
    Monthly = 3,
}

/// <summary>
/// 双环展示窗口对
/// </summary>
public readonly record struct RingWindows(QuotaWindow? Rolling, QuotaWindow? Weekly);

/// <summary>
/// 双环窗口选取器
/// </summary>
public static class QuotaWindowClassifier
{
    /// <summary>
    /// 按标签归类窗口周期角色
    /// </summary>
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
    /// 选取外环与内环窗口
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

    private static bool IsUsable(QuotaWindow? window, QuotaWindow? except)
        => window is not null
            && !ReferenceEquals(window, except)
            && window.RemainingPercent is double percent
            && double.IsFinite(percent);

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
/// 重置倒计时格式化器
/// </summary>
public static class QuotaResetFormatter
{
    public const string Suffix = "后重置";

    public static string FormatCountdown(QuotaWindow window, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(window);

        return FormatCountdown(window.ResetCountdown, window.ResetsAt, window.ResetPrecision, now);
    }

    /// <summary>
    /// 按精度格式化重置倒计时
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

    private static string FormatDays(TimeSpan remaining)
    {
        int days = (int)Math.Floor(remaining.TotalDays);
        return days >= 1
            ? string.Create(CultureInfo.InvariantCulture, $"{days} 天{Suffix}")
            : string.Create(CultureInfo.InvariantCulture, $"不足 1 天{Suffix}");
    }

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
