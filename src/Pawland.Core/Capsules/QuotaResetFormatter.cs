using System.Globalization;

namespace Pawland.Core.Capsules;

/// <summary>
/// 额度窗口重置倒计时的格式化器（ADR-0007）。按 <see cref="QuotaWindow.ResetPrecision"/>
/// 决定展示粒度，不虚构页面未提供的精度（例如仅提供「15:36」时不显示秒）。
/// </summary>
/// <remarks>
/// <para>倒计时优先根据 <see cref="QuotaWindow.ResetsAt"/> 与当前时刻实时计算：
/// 快照中的 <see cref="QuotaWindow.ResetCountdown"/> 仅反映采集时刻的存量，界面停留时不会递减。</para>
/// <para>精度为 <see cref="ResetTimePrecision.Unknown"/> 且无重置时刻时返回空串，
/// 界面据此隐藏倒计时，而非展示占位文案。</para>
/// </remarks>
public static class QuotaResetFormatter
{
    /// <summary>倒计时文案的统一后缀。</summary>
    public const string Suffix = "后重置";

    /// <summary>将额度窗口的重置信息格式化为倒计时文本。</summary>
    /// <param name="window">额度窗口。</param>
    /// <param name="now">当前时刻，用于将重置时刻换算为剩余时长。</param>
    /// <returns>形如 <c>2 小时 15 分后重置</c> 的文本；无可用重置信息时为空串。</returns>
    public static string FormatCountdown(QuotaWindow window, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(window);

        return FormatCountdown(window.ResetCountdown, window.ResetsAt, window.ResetPrecision, now);
    }

    /// <summary>将重置时刻或存量倒计时格式化为面向用户的倒计时文本。</summary>
    /// <param name="countdown">快照生成时的剩余时长，可以为 <see langword="null"/>。</param>
    /// <param name="resetsAt">重置时刻，可以为 <see langword="null"/>；有值时优先实时换算。</param>
    /// <param name="precision">该重置信息的可信精度。</param>
    /// <param name="now">当前时刻。</param>
    /// <returns>形如 <c>3 天后重置</c> 的文本；无可用重置信息时为空串。</returns>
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
