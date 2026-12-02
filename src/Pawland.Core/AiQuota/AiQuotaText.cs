using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Pawland.Core.AiQuota;

/// <summary>
/// 额度解析用的文本与 JSON 取值助手。四个 Web 源的页面文案、接口字段名都不统一，
/// 这里统一处理「百分比 / 剩余与已用的方向 / 重置倒计时 / 邮箱脱敏」这类公共判断。
/// </summary>
/// <remarks>
/// 所有方法对空值、非有限数、越界百分比都返回「未知」而不是 <c>0</c>：
/// 采集失败不能被展示成「额度已用尽」。
/// </remarks>
internal static partial class AiQuotaText
{
    /// <summary>重置文案的保留长度，避免把整段页面文字塞进快照。</summary>
    private const int MaxResetTextLength = 80;

    /// <summary>倒计时可接受的最大跨度，超过说明解析到了无关数字。</summary>
    private static readonly TimeSpan MaxDuration = TimeSpan.FromDays(400);

    /// <summary>表示「已使用」的文案片段；命中后需要把百分比换算成剩余。</summary>
    private static readonly string[] UsedMarkers =
    [
        "已使用", "已用", "已消耗", "已花费", "used", "consumed", "spent",
    ];

    /// <summary>表示「重置」的文案片段。</summary>
    private static readonly string[] ResetMarkers =
    [
        "重置", "刷新", "恢复", "reset", "resets", "refresh", "refreshes", "renew",
    ];

    /// <summary>匹配百分比数字，例如 <c>72%</c>、<c>48.5 %</c>。</summary>
    [GeneratedRegex(@"(?<![\d.])(?<value>\d{1,3}(?:[.,]\d+)?)\s*%")]
    private static partial Regex PercentPattern();

    /// <summary>匹配「数字 + 时间单位」，用于把倒计时文案换算成时刻。</summary>
    [GeneratedRegex(@"(?<value>\d{1,4})\s*(?<unit>天|小时|分鐘|分钟|分|秒|days?|day|hours?|hour|hrs?|hr|minutes?|minute|mins?|min|seconds?|secs?|sec)")]
    private static partial Regex DurationPattern();

    /// <summary>匹配邮箱地址，用于从页面文本里取账号标识。</summary>
    [GeneratedRegex(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}")]
    private static partial Regex EmailPattern();

    /// <summary>匹配普通数值（排除百分比与小数字符串里的碎块），用于读「剩余积分」这类金额。</summary>
    [GeneratedRegex(@"(?<![\d.,])(?<value>\d{1,3}(?:,\d{3})*(?:\.\d+)?)(?![\d.,]*\s*%)")]
    private static partial Regex AmountPattern();

    /// <summary>读取一行文本里的普通数值（不是百分比）。</summary>
    /// <param name="line">待解析的文本，可以为 <see langword="null"/>。</param>
    /// <returns>解析到的数值；没有或不是有限数时为 <see langword="null"/>。</returns>
    internal static double? TryReadAmount(string? line)
    {
        if (string.IsNullOrEmpty(line))
        {
            return null;
        }

        Match match = AmountPattern().Match(line);
        if (!match.Success)
        {
            return null;
        }

        string raw = match.Groups["value"].Value.Replace(",", string.Empty, StringComparison.Ordinal);
        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            && double.IsFinite(value)
            ? value
            : null;
    }

    /// <summary>读取一行文本里的百分比数字。</summary>
    /// <param name="line">待解析的文本，可以为 <see langword="null"/>。</param>
    /// <returns>解析到的百分比；没有百分比或不是有限数时为 <see langword="null"/>。</returns>
    internal static double? TryReadPercent(string? line)
    {
        if (string.IsNullOrEmpty(line))
        {
            return null;
        }

        Match match = PercentPattern().Match(line);
        if (!match.Success)
        {
            return null;
        }

        string raw = match.Groups["value"].Value.Replace(',', '.');
        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            && double.IsFinite(value)
            ? value
            : null;
    }

    /// <summary>把「百分比 + 文案方向」换算成剩余百分比。</summary>
    /// <param name="line">原始文本行，用于判断是「已使用」还是「剩余」。</param>
    /// <param name="percent">文本里的百分比。</param>
    /// <returns>0 到 100 的剩余百分比；入参不是有限数时为 <see langword="null"/>。</returns>
    /// <remarks>文案没有明确方向时按「剩余」处理：三个额度面板的主指标都是剩余量。</remarks>
    internal static double? ToRemainingPercent(string? line, double percent)
    {
        if (!double.IsFinite(percent))
        {
            return null;
        }

        double clamped = Math.Clamp(percent, 0.0, 100.0);
        return MentionsAny(line, UsedMarkers) ? 100.0 - clamped : clamped;
    }

    /// <summary>把任意来源的百分比裁剪到 [0, 100]。</summary>
    /// <param name="value">原始数值，可以为 <see langword="null"/>。</param>
    /// <returns>裁剪后的百分比；入参为空或非有限数时为 <see langword="null"/>。</returns>
    internal static double? ClampPercent(double? value)
        => value is double percent && double.IsFinite(percent) ? Math.Clamp(percent, 0.0, 100.0) : null;

    /// <summary>
    /// 把「可能是 0 到 1 比例、也可能是 0 到 100 百分比」的数值归一成百分比。
    /// </summary>
    /// <param name="value">原始数值。</param>
    /// <returns>0 到 100 的百分比；入参非有限数时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// 官方结构里两种写法都出现过：<c>0.82</c> 与 <c>82</c>。小于等于 1 且大于 0 的取值
    /// 按比例处理（0 仍是 0），因此「真的只剩 0.5%」会被读成 50%；这种取值在实际界面里
    /// 基本只会以 <c>0%</c> 出现，权衡后按比例解释更不容易把满额误读成告急。
    /// </remarks>
    internal static double? FromRatioOrPercent(double value)
    {
        if (!double.IsFinite(value))
        {
            return null;
        }

        if (value <= 0.0)
        {
            return 0.0;
        }

        return Math.Min(value <= 1.0 ? value * 100.0 : value, 100.0);
    }

    /// <summary>从文本里提取重置相关的一句话。</summary>
    /// <param name="line">待检查的文本行。</param>
    /// <returns>重置文案；不是重置行或没有时间信息时为 <see langword="null"/>。</returns>
    internal static string? ExtractResetText(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)
            || !MentionsAny(line, ResetMarkers)
            || !DurationPattern().IsMatch(line))
        {
            return null;
        }

        string trimmed = line.Trim();
        return trimmed.Length <= MaxResetTextLength ? trimmed : trimmed[..MaxResetTextLength];
    }

    /// <summary>把倒计时文案换算成重置时刻。</summary>
    /// <param name="resetText">倒计时文案，例如「2 小时 15 分后重置」。</param>
    /// <param name="now">当前时刻。</param>
    /// <returns>重置时刻；文案里没有可解析的时长时为 <see langword="null"/>。</returns>
    internal static DateTimeOffset? TryParseResetAt(string? resetText, DateTimeOffset now)
        => TryParseDuration(resetText, out TimeSpan duration) ? now + duration : null;

    /// <summary>解析中英文倒计时文案里的时长。</summary>
    /// <param name="text">待解析的文本，可以为 <see langword="null"/>。</param>
    /// <param name="duration">解析到的时长。</param>
    /// <returns>至少解析出一段有效时长且不超过 <see cref="MaxDuration"/> 时为 <see langword="true"/>。</returns>
    internal static bool TryParseDuration(string? text, out TimeSpan duration)
    {
        duration = TimeSpan.Zero;

        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        bool found = false;
        foreach (Match match in DurationPattern().Matches(text))
        {
            if (!int.TryParse(match.Groups["value"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
                || value <= 0)
            {
                continue;
            }

            TimeSpan unit = ToUnit(match.Groups["unit"].Value);
            if (unit <= TimeSpan.Zero)
            {
                continue;
            }

            duration += unit * value;
            found = true;
        }

        if (!found || duration <= TimeSpan.Zero || duration > MaxDuration)
        {
            duration = TimeSpan.Zero;
            return false;
        }

        return true;
    }

    /// <summary>把时间单位文本换算成一段时长。</summary>
    /// <param name="unit">单位文本，可能带大小写差异。</param>
    /// <returns>一个单位对应的时长；无法识别时为 <see cref="TimeSpan.Zero"/>。</returns>
    private static TimeSpan ToUnit(string unit)
    {
        string normalized = unit.Trim().ToLowerInvariant();

        return normalized switch
        {
            "天" or "day" or "days" => TimeSpan.FromDays(1),
            "小时" or "hour" or "hours" or "hr" or "hrs" => TimeSpan.FromHours(1),
            "分" or "分钟" or "分鐘" or "min" or "mins" or "minute" or "minutes" => TimeSpan.FromMinutes(1),
            "秒" or "sec" or "secs" or "second" or "seconds" => TimeSpan.FromSeconds(1),
            _ => TimeSpan.Zero,
        };
    }

    /// <summary>去掉文本里的时长片段，用于判断一行除了倒计时之外是否还带额度标签。</summary>
    /// <param name="text">待处理的文本。</param>
    /// <returns>移除时长后的文本。</returns>
    internal static string RemoveDurations(string? text)
        => string.IsNullOrEmpty(text) ? string.Empty : DurationPattern().Replace(text, " ");

    /// <summary>把邮箱脱敏成「前两位 + *** + 域名」。</summary>
    /// <param name="text">可能包含邮箱的文本，可以为 <see langword="null"/>。</param>
    /// <returns>脱敏后的账号标识；找不到邮箱时为空串。</returns>
    internal static string MaskEmail(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        Match match = EmailPattern().Match(text);
        if (!match.Success)
        {
            return string.Empty;
        }

        string email = match.Value;
        int at = email.IndexOf('@', StringComparison.Ordinal);
        if (at <= 0 || at == email.Length - 1)
        {
            return string.Empty;
        }

        string local = email[..at];
        string domain = email[(at + 1)..];
        string head = local.Length <= 2 ? local[..1] : local[..2];

        return $"{head}***@{domain}";
    }

    /// <summary>判断文本是否包含任意一个片段。</summary>
    /// <param name="text">待检查的文本，可以为 <see langword="null"/>。</param>
    /// <param name="markers">片段集合。</param>
    /// <returns>命中任意片段时为 <see langword="true"/>。</returns>
    private static bool MentionsAny(string? text, string[] markers)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        foreach (string marker in markers)
        {
            if (text.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>按字段名忽略大小写地读取属性，兼容站点接口的大小写差异。</summary>
    /// <param name="parent">父对象。</param>
    /// <param name="name">字段名。</param>
    /// <param name="value">读到的值。</param>
    /// <returns>对象里存在该字段时为 <see langword="true"/>。</returns>
    internal static bool TryGetProperty(JsonElement parent, string name, out JsonElement value)
    {
        value = default;

        if (parent.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        if (parent.TryGetProperty(name, out value))
        {
            return true;
        }

        foreach (JsonProperty property in parent.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        return false;
    }

    /// <summary>按候选字段名依次读取字符串。</summary>
    /// <param name="parent">父对象。</param>
    /// <param name="names">候选字段名，按优先级排列。</param>
    /// <returns>第一个非空字符串；都读不到时为空串。</returns>
    internal static string ReadString(JsonElement parent, params string[] names)
    {
        foreach (string name in names)
        {
            if (TryGetProperty(parent, name, out JsonElement value))
            {
                if (value.ValueKind == JsonValueKind.String)
                {
                    string text = value.GetString() ?? string.Empty;
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        return text.Trim();
                    }
                }
                else if (value.ValueKind == JsonValueKind.Number)
                {
                    return value.GetRawText();
                }
            }
        }

        return string.Empty;
    }

    /// <summary>按候选字段名依次读取有限数值，数字与数字字符串都接受。</summary>
    /// <param name="parent">父对象。</param>
    /// <param name="names">候选字段名，按优先级排列。</param>
    /// <returns>第一个可解析的有限数值；都读不到时为 <see langword="null"/>。</returns>
    internal static double? ReadNumber(JsonElement parent, params string[] names)
    {
        foreach (string name in names)
        {
            if (!TryGetProperty(parent, name, out JsonElement value))
            {
                continue;
            }

            string? raw = value.ValueKind switch
            {
                JsonValueKind.Number => value.GetRawText(),
                JsonValueKind.String => value.GetString(),
                _ => null,
            };

            if (raw is not null
                && double.TryParse(raw.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed)
                && double.IsFinite(parsed))
            {
                return parsed;
            }
        }

        return null;
    }

    /// <summary>按候选字段名依次读取时刻，支持 ISO 文本与 Unix 时间戳。</summary>
    /// <param name="parent">父对象。</param>
    /// <param name="names">候选字段名，按优先级排列。</param>
    /// <returns>解析到的时刻；读不到或格式不认识时为 <see langword="null"/>。</returns>
    internal static DateTimeOffset? ReadTimestamp(JsonElement parent, params string[] names)
    {
        foreach (string name in names)
        {
            if (!TryGetProperty(parent, name, out JsonElement value))
            {
                continue;
            }

            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long epoch))
            {
                if (TryFromUnixTimestamp(epoch) is DateTimeOffset fromNumber)
                {
                    return fromNumber;
                }

                continue;
            }

            if (value.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(
                    value.GetString(),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal,
                    out DateTimeOffset parsed))
            {
                return parsed;
            }
        }

        return null;
    }

    /// <summary>把秒或毫秒时间戳换算成时刻。</summary>
    /// <param name="value">时间戳数值。</param>
    /// <returns>换算后的时刻；数值不在合理区间时为 <see langword="null"/>。</returns>
    private static DateTimeOffset? TryFromUnixTimestamp(long value)
    {
        // 10 位为秒、13 位为毫秒，其余量级一律视为无法识别。
        try
        {
            return value switch
            {
                >= 1_000_000_000_000 and <= 9_999_999_999_999 => DateTimeOffset.FromUnixTimeMilliseconds(value),
                >= 1_000_000_000 and <= 9_999_999_999 => DateTimeOffset.FromUnixTimeSeconds(value),
                _ => null,
            };
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }
}
