using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Pawland.Core.Capsules;

namespace Pawland.Core.AiQuota;

/// <summary>额度解析公共助手：快照构造、比例归一化、倒计时对齐、邮箱脱敏与大小写不敏感 JSON 读取。</summary>
internal static partial class AiQuotaText
{
    internal const string AntiHijackPrefix = ")]}'";

    [GeneratedRegex(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}")]
    private static partial Regex EmailPattern();

    internal static AiQuotaSnapshot CreateSnapshot(
        AiQuotaProviderKind kind,
        string displayName,
        DateTimeOffset fetchedAt) => new()
        {
            Provider = kind,
            DisplayName = displayName,
            FetchedAt = fetchedAt,
        };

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

    internal static TimeSpan AlignDown(TimeSpan value, ResetTimePrecision precision) => precision switch
    {
        ResetTimePrecision.Day => TimeSpan.FromDays(Math.Floor(value.TotalDays)),
        ResetTimePrecision.Hour => TimeSpan.FromHours(Math.Floor(value.TotalHours)),
        ResetTimePrecision.Minute => TimeSpan.FromMinutes(Math.Floor(value.TotalMinutes)),
        ResetTimePrecision.Second => TimeSpan.FromSeconds(Math.Floor(value.TotalSeconds)),
        _ => value,
    };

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
