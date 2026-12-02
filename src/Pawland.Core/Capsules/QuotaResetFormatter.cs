using System.Globalization;

namespace Pawland.Core.Capsules;

/// <summary>
/// 额度窗口重置倒计时的格式化（ADR-0007）。按 <see cref="QuotaWindow.ResetPrecision"/>
/// 决定展示到哪一级，不把页面并未提供的精度编出来（例如页面只写「15:36」时不显示秒）。
/// </summary>
/// <remarks>
/// <para>倒计时优先由 <see cref="QuotaWindow.ResetsAt"/> 与当前时刻实时计算：
/// 快照里的 <see cref="QuotaWindow.ResetCountdown"/> 只是采集那一刻的存量，卡片开着不动时不会自己减少。</para>
/// <para>精度为 <see cref="ResetTimePrecision.Unknown"/> 且没有重置时刻时返回空串，
/// 界面据此隐藏倒计时，而不是显示一个「未知」占位。</para>
/// </remarks>
public static class QuotaResetFormatter
{
    /// <summary>倒计时文案的统一后缀。</summary>
    public const string Suffix = "后重置";

    /// <summary>格式化某个额度窗口的重置倒计时。</summary>
    /// <param name="window">额度窗口。</param>
    /// <param name="now">当前时刻，用于把重置时刻换算成剩余时长。</param>
    /// <returns>形如 <c>2 小时 15 分后重置</c> 的文本；没有可用重置信息时为空串。</returns>
    public static string FormatCountdown(QuotaWindow window, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(window);

        return FormatCountdown(window.ResetCountdown, window.ResetsAt, window.ResetPrecision, now);
    }

    /// <summary>格式化重置倒计时。</summary>
    /// <param name="countdown">快照生成时的剩余时长，可以为 <see langword="null"/>。</param>
    /// <param name="resetsAt">重置时刻，可以为 <see langword="null"/>；有值时优先用它实时换算。</param>
    /// <param name="precision">该重置信息的可信精度。</param>
    /// <param name="now">当前时刻。</param>
    /// <returns>形如 <c>3 天后重置</c> 的文本；没有可用重置信息时为空串。</returns>
    public static string FormatCountdown(
        TimeSpan? countdown,
        DateTimeOffset? resetsAt,
        ResetTimePrecision precision,
        DateTimeOffset now)
    {
        // 没有精度也没有时刻：页面上根本没有重置信息，界面不该凭空补一个。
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
            // 已过重置时刻：说明数据本身已经过时，让界面去标注「缓存时间」，不显示负倒计时。
            return string.Empty;
        }

        // 只有时刻没有精度时按分钟展示：能拿到时刻的来源至少精确到分钟。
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

    /// <summary>只精确到天：不足一天时说「不到 1 天」，不展示会被误读为准确值的小时数。</summary>
    /// <param name="remaining">剩余时长。</param>
    private static string FormatDays(TimeSpan remaining)
    {
        int days = (int)Math.Floor(remaining.TotalDays);
        return days >= 1
            ? string.Create(CultureInfo.InvariantCulture, $"{days} 天{Suffix}")
            : string.Create(CultureInfo.InvariantCulture, $"不到 1 天{Suffix}");
    }

    /// <summary>精确到小时：超过一天时带上天数，不足一小时时说「不到 1 小时」。</summary>
    /// <param name="remaining">剩余时长。</param>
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
            : string.Create(CultureInfo.InvariantCulture, $"不到 1 小时{Suffix}");
    }

    /// <summary>精确到分钟：按「天 / 小时 / 分」逐级收敛，去掉为 0 的高位单位。</summary>
    /// <param name="remaining">剩余时长。</param>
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
            ? string.Create(CultureInfo.InvariantCulture, $"{minutes} 分{Suffix}")
            : string.Create(CultureInfo.InvariantCulture, $"不到 1 分{Suffix}");
    }

    /// <summary>精确到秒：只在接口直接给出时间戳时使用。</summary>
    /// <param name="remaining">剩余时长。</param>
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
            : string.Create(CultureInfo.InvariantCulture, $"不到 1 秒{Suffix}");
    }
}
