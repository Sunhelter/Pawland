using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Pawland.Core.Capsules;

namespace Pawland.Core.AiQuota;

/// <summary>
/// 额度解析公共助手：提供比例归一化、倒计时精度对齐、邮箱脱敏与大小写不敏感 JSON 读取。
/// </summary>
internal static partial class AiQuotaText
{
    /// <summary>Google 系列接口响应体开头的防劫持前缀。</summary>
    internal const string AntiHijackPrefix = ")]}'";

    /// <summary>匹配邮箱地址，用于提取脱敏账号标识。</summary>
    [GeneratedRegex(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}")]
    private static partial Regex EmailPattern();

    /// <summary>
    /// 将可能是 0–1 比例或 0–100 百分比的数值归一化为百分比。
    /// </summary>
    /// <param name="value">原始比例或百分比数值。</param>
    /// <returns>0 到 100 的百分比；入参非有限数时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// 服务端接口同时存在 <c>0.82</c> 与 <c>82</c> 两种表示法。
    /// 区间 <c>(0, 1]</c> 按比例换算，0 保留为 0，避免将满额状态误判为接近耗尽。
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

    /// <summary>将时长按给定精度向下取整对齐，避免展示高于来源精度的倒计时单位。</summary>
    /// <param name="value">原始时长。</param>
    /// <param name="precision">目标精度等级。</param>
    /// <returns>对齐到该精度单位的时长。</returns>
    internal static TimeSpan AlignDown(TimeSpan value, ResetTimePrecision precision) => precision switch
    {
        ResetTimePrecision.Day => TimeSpan.FromDays(Math.Floor(value.TotalDays)),
        ResetTimePrecision.Hour => TimeSpan.FromHours(Math.Floor(value.TotalHours)),
        ResetTimePrecision.Minute => TimeSpan.FromMinutes(Math.Floor(value.TotalMinutes)),
        ResetTimePrecision.Second => TimeSpan.FromSeconds(Math.Floor(value.TotalSeconds)),
        _ => value,
    };

    /// <summary>将文本中的首个邮箱地址脱敏为「前缀 + *** + 域名」。</summary>
    /// <param name="text">可能包含邮箱的文本，可以为 <see langword="null"/>。</param>
    /// <returns>脱敏后的账号标识；未匹配到邮箱时为空串。</returns>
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

    /// <summary>按字段名忽略大小写读取 JSON 对象属性。</summary>
    /// <param name="parent">父级 JSON 元素。</param>
    /// <param name="name">目标属性名。</param>
    /// <param name="value">匹配到的属性值。</param>
    /// <returns>对象中存在该属性时为 <see langword="true"/>。</returns>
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

    /// <summary>按候选字段名顺序读取非空字符串。</summary>
    /// <param name="parent">父级 JSON 对象。</param>
    /// <param name="names">按优先级排列的候选字段名。</param>
    /// <returns>首个非空字符串；均未读取到时为空串。</returns>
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

    /// <summary>按候选字段名顺序读取有限数值，兼容数字及数字字符串。</summary>
    /// <param name="parent">父级 JSON 对象。</param>
    /// <param name="names">按优先级排列的候选字段名。</param>
    /// <returns>首个可解析的有限数值；均未读取到时为 <see langword="null"/>。</returns>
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

            if (raw is null)
            {
                continue;
            }

            // 优先按不变文化千分位解析（例如「1,200」/「1,500.50」），失败后按欧式小数逗号（例如「7,5」）回退。
            if (double.TryParse(
                    raw,
                    NumberStyles.Float | NumberStyles.AllowThousands,
                    CultureInfo.InvariantCulture,
                    out double parsed)
                && double.IsFinite(parsed))
            {
                return parsed;
            }

            if (double.TryParse(
                    raw.Replace(',', '.'),
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out double european)
                && double.IsFinite(european))
            {
                return european;
            }
        }

        return null;
    }

    /// <summary>按候选字段名顺序读取时刻，兼容 ISO 文本与 Unix 时间戳。</summary>
    /// <param name="parent">父级 JSON 对象。</param>
    /// <param name="names">按优先级排列的候选字段名。</param>
    /// <returns>解析后的时刻；读取失败或格式无法识别时为 <see langword="null"/>。</returns>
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

    /// <summary>将秒或毫秒级 Unix 时间戳换算为时刻。</summary>
    /// <returns>换算后的时刻；数值不在有效区间时为 <see langword="null"/>。</returns>
    private static DateTimeOffset? TryFromUnixTimestamp(long value)
    {
        // 10 位为秒级，13 位为毫秒级，其余量级视为无效输入。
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
