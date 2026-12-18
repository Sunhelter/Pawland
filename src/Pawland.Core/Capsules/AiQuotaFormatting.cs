using System.Globalization;

namespace Pawland.Core.Capsules;

/// <summary>
/// 多源模型用量聚合结果
/// </summary>
public sealed class AiQuotaAggregate
{
    public static AiQuotaAggregate Empty { get; } = new();

    public QuotaEntryKey? TightestEntry { get; private init; }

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

        var entries = new HashSet<QuotaEntryKey>();
        var failedEntries = new HashSet<QuotaEntryKey>();
        double? tightestPercent = null;
        QuotaEntryKey? tightestEntry = null;
        AiQuotaProviderKind? tightestProvider = null;
        string? tightestLabel = null;

        foreach (AiQuotaSnapshot snapshot in snapshots)
        {
            if (snapshot is null)
            {
                continue;
            }

            QuotaEntryKey key = snapshot.EntryKey;
            entries.Add(key);

            if (!snapshot.Succeeded)
            {
                failedEntries.Add(key);
                continue;
            }

            foreach (QuotaWindow window in snapshot.VisibleWindows())
            {
                if (window?.RemainingPercent is not double percent || !double.IsFinite(percent))
                {
                    continue;
                }

                double clamped = Math.Clamp(percent, 0.0, 100.0);
                if (tightestPercent is null || clamped < tightestPercent.Value)
                {
                    tightestPercent = clamped;
                    tightestEntry = key;
                    tightestProvider = snapshot.Provider;
                    tightestLabel = window.Label;
                }
            }
        }

        return new AiQuotaAggregate
        {
            TightestEntry = tightestEntry,
            TightestProvider = tightestProvider,
            TightestLabel = tightestLabel,
            TightestRemainingPercent = tightestPercent,
            TightestRemainingRatio = tightestPercent is null ? null : tightestPercent.Value / 100.0,
            ProviderCount = entries.Count,
            FailedProviderCount = failedEntries.Count,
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
    /// 选取剩余额度最紧的分组窗口
    /// </summary>
    public static IReadOnlyList<QuotaWindow> SelectTightestGroup(IReadOnlyList<QuotaWindow> windows)
        => SelectTightestGroup(windows, out _);

    /// <summary>
    /// 选取剩余额度最紧的分组窗口并返回最紧窗口
    /// </summary>
    public static IReadOnlyList<QuotaWindow> SelectTightestGroup(IReadOnlyList<QuotaWindow> windows, out QuotaWindow? tightest)
    {
        ArgumentNullException.ThrowIfNull(windows);

        tightest = null;
        foreach (QuotaWindow window in windows)
        {
            if (window?.RemainingPercent is double percent
                && double.IsFinite(percent)
                && (tightest is null || percent < tightest.RemainingPercent!.Value))
            {
                tightest = window;
            }
        }

        if (tightest?.Group is not string group || group.Length == 0)
        {
            return windows;
        }

        var scope = new List<QuotaWindow>(windows.Count);
        foreach (QuotaWindow window in windows)
        {
            if (window is not null && string.Equals(window.Group, group, StringComparison.Ordinal))
            {
                scope.Add(window);
            }
        }

        return scope.Count == 0 ? windows : scope;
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

/// <summary>
/// 双环时间刻度进度推算
/// </summary>
public static class QuotaCyclePace
{
    private const int DefaultRollingHours = 5;

    private const int MaxRollingHours = 168;

    /// <summary>
    /// 推算当前周期已流逝百分比
    /// </summary>
    public static double? ElapsedPercent(QuotaWindow window, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(window);

        if (PeriodOf(window) is not TimeSpan cycle || cycle <= TimeSpan.Zero)
        {
            return null;
        }

        TimeSpan? remaining = window.ResetsAt is DateTimeOffset resetsAt ? resetsAt - now : window.ResetCountdown;

        // 缺少重置时刻、已过期或剩余时间超出周期时不给刻度，改用缓存时刻提示数据过期。
        if (remaining is not TimeSpan left || left <= TimeSpan.Zero || left > cycle)
        {
            return null;
        }

        double elapsed = (cycle - left).TotalMilliseconds / cycle.TotalMilliseconds * 100.0;
        return Math.Clamp(elapsed, 0.0, 100.0);
    }

    private static TimeSpan? PeriodOf(QuotaWindow window) => QuotaWindowClassifier.Classify(window) switch
    {
        QuotaWindowRole.Rolling => TimeSpan.FromHours(RollingHoursOf(window.Label)),
        QuotaWindowRole.Weekly => TimeSpan.FromDays(7),
        QuotaWindowRole.Monthly => TimeSpan.FromDays(30),
        _ => null,
    };

    private static int RollingHoursOf(string label)
    {
        int hours = 0;
        bool started = false;

        foreach (char ch in label)
        {
            if (char.IsAsciiDigit(ch))
            {
                started = true;
                hours = Math.Min((hours * 10) + (ch - '0'), MaxRollingHours);
                continue;
            }

            if (started)
            {
                break;
            }
        }

        return started && hours > 0 ? hours : DefaultRollingHours;
    }
}

/// <summary>
/// Bento 积木网格跨度计算
/// </summary>
public static class BentoLayout
{
    public const int ColumnCount = 6;

    public const int DefaultSpan = 2;

    public const int WideSpan = 3;

    /// <summary>
    /// 按余额卡位置分配 2 列或 3 列跨度
    /// </summary>
    public static int[] ComputeSpans(IReadOnlyList<bool> isBalanceItems)
    {
        ArgumentNullException.ThrowIfNull(isBalanceItems);

        var spans = new int[isBalanceItems.Count];
        Array.Fill(spans, DefaultSpan);

        int column = 0;
        for (int index = 0; index < isBalanceItems.Count; index++)
        {
            bool current = isBalanceItems[index];
            bool next = index + 1 < isBalanceItems.Count && isBalanceItems[index + 1];
            bool afterNext = index + 2 < isBalanceItems.Count && isBalanceItems[index + 2];

            // 只有行首且连续两张余额卡后不再紧跟余额卡时，才并排铺成两张宽卡填满一行。
            if (column == 0 && current && next && !afterNext)
            {
                spans[index] = WideSpan;
                spans[index + 1] = WideSpan;
                index++;
                column = 0;
                continue;
            }

            column = (column + DefaultSpan) % ColumnCount;
        }

        return spans;
    }
}
