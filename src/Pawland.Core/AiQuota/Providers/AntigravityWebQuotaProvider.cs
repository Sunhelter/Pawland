using System.Globalization;
using System.Text.Json;
using Pawland.Core.Capsules;

namespace Pawland.Core.AiQuota.Providers;

/// <summary>
/// Antigravity 网页额度源
/// </summary>
public sealed class AntigravityWebQuotaProvider : IAiQuotaProvider
{
    public const string WeeklyLabel = "每周";
    public const string FiveHourLabel = "5 小时";

    private const string DefaultGroupName = "Gemini Models";
    private const string RemainingSuffix = " Remaining";

    public AiQuotaProviderKind Kind => AiQuotaProviderKind.AntigravityWeb;

    public string DisplayName => "Antigravity";

    public static AiQuotaSnapshot ParseQuotaSummary(string? json, DateTimeOffset fetchedAt)
    {
        AiQuotaSnapshot snapshot =
            AiQuotaText.CreateSnapshot(AiQuotaProviderKind.AntigravityWeb, "Antigravity", fetchedAt);

        if (string.IsNullOrWhiteSpace(json))
        {
            return snapshot.AsFailure("Antigravity 额度接口未返回内容，请稍后重试。");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return snapshot.AsFailure("Antigravity 额度接口返回的内容无法解析，接口结构可能已变更。");
        }

        using (document)
        {
            if (!TryFindGroups(document.RootElement, out JsonElement groups))
            {
                return snapshot.AsFailure("Antigravity 额度接口返回的数据结构无法识别，接口结构可能已变更。");
            }

            var windows = new List<QuotaWindow>();

            foreach (JsonElement group in groups.EnumerateArray())
            {
                if (group.ValueKind != JsonValueKind.Array
                    || group.GetArrayLength() < 2
                    || group[0].ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                string groupName = group[1].ValueKind == JsonValueKind.String
                    ? group[1].GetString() ?? string.Empty
                    : string.Empty;

                AppendWindows(group[0], groupName, windows, fetchedAt);
            }

            if (windows.Count == 0)
            {
                return snapshot.AsFailure("Antigravity 额度接口未返回可用的额度行。");
            }

            snapshot.Windows = windows;
            return snapshot;
        }
    }

    private static void AppendWindows(
        JsonElement entries,
        string groupName,
        List<QuotaWindow> windows,
        DateTimeOffset fetchedAt)
    {
        var groupWindows = new List<QuotaWindow>();

        foreach (JsonElement entry in entries.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Array || entry.GetArrayLength() < 4)
            {
                continue;
            }

            string rawLabel = entry[1].ValueKind == JsonValueKind.String
                ? entry[1].GetString() ?? string.Empty
                : string.Empty;

            // 第 4 项是剩余比例（0–1）：0.914 → 剩 91.4%。缺值时跳过，不补 0。
            if (string.IsNullOrWhiteSpace(rawLabel)
                || entry[3].ValueKind != JsonValueKind.Number
                || !entry[3].TryGetDouble(out double ratio)
                || !double.IsFinite(ratio))
            {
                continue;
            }

            string? period = entry[2].ValueKind == JsonValueKind.String
                ? entry[2].GetString()
                : null;

            QuotaWindow window = new()
            {
                Group = groupName.Length > 0 ? groupName : null,
                Label = NormalizeLabel(rawLabel, period),
                RemainingPercent = Math.Clamp(ratio, 0.0, 1.0) * 100.0,
            };

            // 第 6 项是 Unix 秒重置时刻，缺重置信息时留空。
            if (entry.GetArrayLength() >= 6
                && entry[5].ValueKind == JsonValueKind.Array
                && TryReadEpoch(entry[5], out DateTimeOffset resetsAt))
            {
                window.ResetsAt = resetsAt;
                window.ResetPrecision = ResetTimePrecision.Second;

                TimeSpan countdown = resetsAt - fetchedAt;
                window.ResetCountdown = countdown > TimeSpan.Zero
                    ? AiQuotaText.AlignDown(countdown, ResetTimePrecision.Second)
                    : null;
            }

            groupWindows.Add(window);
        }

        // 与 Gemini 保持一致：短周期（5 小时）在前、每周在后。
        windows.AddRange(OrderWindowsByPeriod(groupWindows));
    }

    internal static bool IsOmittedDisplayGroup(string? group)
        => !string.IsNullOrWhiteSpace(group)
            && string.Equals(group.Trim(), DefaultGroupName, StringComparison.OrdinalIgnoreCase);

    internal static List<QuotaWindow> OrderWindowsByPeriod(IReadOnlyList<QuotaWindow> source)
    {
        var rolling = new List<QuotaWindow>(source.Count);
        var weekly = new List<QuotaWindow>(source.Count);
        var others = new List<QuotaWindow>(source.Count);

        foreach (QuotaWindow window in source)
        {
            switch (QuotaWindowClassifier.Classify(window))
            {
                case QuotaWindowRole.Rolling:
                    rolling.Add(window);
                    break;
                case QuotaWindowRole.Weekly:
                    weekly.Add(window);
                    break;
                default:
                    others.Add(window);
                    break;
            }
        }

        var ordered = new List<QuotaWindow>(source.Count);
        ordered.AddRange(rolling);
        ordered.AddRange(weekly);
        ordered.AddRange(others);
        return ordered;
    }

    internal static string NormalizeCachedLabel(string label)
    {
        string trimmed = label.Trim();
        if (trimmed.Equals("Weekly Limit Remaining", StringComparison.OrdinalIgnoreCase))
        {
            return WeeklyLabel;
        }

        if (trimmed.Equals("Five Hour Limit Remaining", StringComparison.OrdinalIgnoreCase))
        {
            return FiveHourLabel;
        }

        return trimmed;
    }

    // 界面统一按已用比例渲染进度条与数值，将接口原生的「Remaining」英文标签转为中性中文周期名。
    private static string NormalizeLabel(string rawLabel, string? period)
    {
        if (string.Equals(period, "weekly", StringComparison.OrdinalIgnoreCase))
        {
            return WeeklyLabel;
        }

        if (string.Equals(period, "5h", StringComparison.OrdinalIgnoreCase))
        {
            return FiveHourLabel;
        }

        string trimmed = rawLabel.Trim();
        if (trimmed.Contains("weekly", StringComparison.OrdinalIgnoreCase))
        {
            return WeeklyLabel;
        }

        if (trimmed.Contains("five hour", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("5-hour", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("5 hour", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("5h", StringComparison.OrdinalIgnoreCase))
        {
            return FiveHourLabel;
        }

        if (trimmed.EndsWith(RemainingSuffix, StringComparison.OrdinalIgnoreCase))
        {
            string stripped = trimmed[..^RemainingSuffix.Length].Trim();
            if (stripped.Length > 0)
            {
                return stripped;
            }
        }

        return trimmed;
    }

    private static bool TryReadEpoch(JsonElement container, out DateTimeOffset value)
    {
        value = default;

        if (container.GetArrayLength() == 0)
        {
            return false;
        }

        JsonElement first = container[0];
        string? raw = first.ValueKind switch
        {
            JsonValueKind.String => first.GetString(),
            JsonValueKind.Number => first.GetRawText(),
            _ => null,
        };

        if (!long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long epoch)
            || epoch <= 0)
        {
            return false;
        }

        try
        {
            value = DateTimeOffset.FromUnixTimeSeconds(epoch);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    private static bool TryFindGroups(JsonElement root, out JsonElement groups)
    {
        groups = default;
        JsonElement current = root;

        for (int depth = 0; depth < 4; depth++)
        {
            if (current.ValueKind != JsonValueKind.Array || current.GetArrayLength() == 0)
            {
                return false;
            }

            if (current.GetArrayLength() >= 2
                && current[0].ValueKind == JsonValueKind.Null
                && current[1].ValueKind == JsonValueKind.Array)
            {
                groups = current[1];
                return true;
            }

            current = current[0];
        }

        return false;
    }
}
