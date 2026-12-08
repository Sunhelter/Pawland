using System.Globalization;
using System.Text.Json;
using Pawland.Core.Capsules;

namespace Pawland.Core.AiQuota.Providers;

/// <summary>Antigravity Web 额度源：解析 <c>GetUserQuotaSummary</c> 响应。</summary>
public sealed class AntigravityWebQuotaProvider : IAiQuotaProvider
{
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
        foreach (JsonElement entry in entries.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Array || entry.GetArrayLength() < 4)
            {
                continue;
            }

            string label = entry[1].ValueKind == JsonValueKind.String
                ? entry[1].GetString() ?? string.Empty
                : string.Empty;

            // 第 4 项是剩余比例（0–1）：0.914 → 剩 91.4%。缺值时跳过，不补 0。
            if (label.Length == 0
                || entry[3].ValueKind != JsonValueKind.Number
                || !entry[3].TryGetDouble(out double ratio)
                || !double.IsFinite(ratio))
            {
                continue;
            }

            QuotaWindow window = new()
            {
                Group = groupName.Length > 0 ? groupName : null,
                Label = label,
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

            windows.Add(window);
        }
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
