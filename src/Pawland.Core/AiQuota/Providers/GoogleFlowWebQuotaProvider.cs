using System.Globalization;
using System.Text.Json;
using Pawland.Core.Capsules;

namespace Pawland.Core.AiQuota.Providers;

/// <summary>
/// Google Flow 网页额度源
/// </summary>
public sealed class GoogleFlowWebQuotaProvider : IAiQuotaProvider
{
    public const string UsagePageUrl = "https://flow.google.com/";
    public const string RpcId = "nzlxg";
    public const string CreditsUnit = "点";
    public const string RemainingCreditsLabel = "剩余点数";

    private const int CreditsIndex = 0;
    private const int TierEnumIndex = 3;
    private const int ResetTimestampIndex = 6;

    private const string ExpiredMessage = "Google Flow 网页登录已失效，请在浏览器中重新登录 flow.google.com 后重新同步。";

    private const string NotEnabledMessage =
        "Google Flow 未向该 Google 账号返回点数数据，请确认该账号已访问并开通 flow.google.com 后重新同步。";

    private const string StructureMessage =
        "Google Flow 额度接口返回的数据结构无法识别，接口结构可能已变更，请稍后重试。";

    public AiQuotaProviderKind Kind => AiQuotaProviderKind.GoogleFlowWeb;

    public string DisplayName => "Google Flow";

    /// <summary>
    /// 解析 Google Flow batchexecute 响应为剩余点数与套餐等级快照
    /// </summary>
    public static AiQuotaSnapshot ParseBatchExecuteResponse(string? body, DateTimeOffset fetchedAt)
    {
        AiQuotaSnapshot snapshot = AiQuotaText.CreateSnapshot(AiQuotaProviderKind.GoogleFlowWeb, "Google Flow", fetchedAt);

        if (string.IsNullOrWhiteSpace(body))
        {
            return snapshot.AsFailure(ExpiredMessage);
        }

        string text = body.Trim();
        if (text.StartsWith('<'))
        {
            return snapshot.AsFailure(ExpiredMessage);
        }

        if (text.StartsWith(AiQuotaText.AntiHijackPrefix, StringComparison.Ordinal))
        {
            text = text[AiQuotaText.AntiHijackPrefix.Length..];
        }

        if (!WizBatchExecuteParser.TryFindRpcEntry(text, RpcId, entry => ReadRpcEntry(entry, fetchedAt), out FlowCredits parsed))
        {
            return snapshot.AsFailure(
                WizBatchExecuteParser.LooksLikeLoginPage(text) ? ExpiredMessage : StructureMessage);
        }

        if (parsed.Failure is string failure)
        {
            return snapshot.AsFailure(failure);
        }

        snapshot.PlanName = parsed.PlanName;
        snapshot.Windows =
        [
            new QuotaWindow
            {
                Label = RemainingCreditsLabel,
                RemainingAmount = parsed.Credits,
                Unit = CreditsUnit,
                ResetsAt = parsed.ResetsAt,
                ResetCountdown = parsed.ResetCountdown,
                ResetPrecision = parsed.ResetsAt.HasValue ? ResetTimePrecision.Second : ResetTimePrecision.Unknown,
            },
        ];

        return snapshot;
    }

    private static (bool Found, FlowCredits Value) ReadRpcEntry(JsonElement entry, DateTimeOffset fetchedAt)
    {
        bool hasErrorCode = entry.GetArrayLength() > 5
            && entry[5].ValueKind == JsonValueKind.Array
            && entry[5].GetArrayLength() > 0;

        if (hasErrorCode)
        {
            return (true, Unusable(NotEnabledMessage));
        }

        if (entry[2].ValueKind == JsonValueKind.String)
        {
            string? inner = entry[2].GetString();
            if (string.IsNullOrWhiteSpace(inner))
            {
                return (true, Unusable(NotEnabledMessage));
            }

            try
            {
                using JsonDocument innerDoc = JsonDocument.Parse(inner);
                return (true, ParseInnerArray(innerDoc.RootElement, fetchedAt));
            }
            catch (JsonException)
            {
                return (true, Unusable(StructureMessage));
            }
        }

        if (entry[2].ValueKind == JsonValueKind.Array)
        {
            return (true, ParseInnerArray(entry[2], fetchedAt));
        }

        return (true, Unusable(NotEnabledMessage));
    }

    private static FlowCredits ParseInnerArray(JsonElement data, DateTimeOffset fetchedAt)
    {
        if (data.ValueKind == JsonValueKind.Array
            && data.GetArrayLength() == 1
            && data[0].ValueKind == JsonValueKind.Array)
        {
            data = data[0];
        }

        if (data.ValueKind != JsonValueKind.Array || data.GetArrayLength() <= CreditsIndex)
        {
            return Unusable(StructureMessage);
        }

        if (ReadNonNegativeNumber(data[CreditsIndex]) is not double credits)
        {
            return Unusable(StructureMessage);
        }

        string planName = data.GetArrayLength() > TierEnumIndex
            ? MapTierEnum(ReadInt32(data[TierEnumIndex]))
            : string.Empty;

        DateTimeOffset? resetsAt = null;
        TimeSpan? resetCountdown = null;

        if (data.GetArrayLength() > ResetTimestampIndex
            && data[ResetTimestampIndex].ValueKind == JsonValueKind.Array
            && data[ResetTimestampIndex].GetArrayLength() >= 1
            && ReadInt64(data[ResetTimestampIndex][0]) is long epochSec
            && epochSec > 0)
        {
            try
            {
                DateTimeOffset at = DateTimeOffset.FromUnixTimeSeconds(epochSec);
                resetsAt = at;
                TimeSpan diff = at - fetchedAt;
                resetCountdown = diff > TimeSpan.Zero
                    ? AiQuotaText.AlignDown(diff, ResetTimePrecision.Second)
                    : null;
            }
            catch (ArgumentOutOfRangeException)
            {
                // 超出有效日期范围的重置时间视为缺失，不阻断剩余点数展示。
            }
        }

        return new FlowCredits(credits, planName, resetsAt, resetCountdown, null);
    }

    private static string MapTierEnum(int? tier) => tier switch
    {
        3 => "AI Ultra",
        2 => "AI Pro",
        1 => "AI Plus",
        _ => string.Empty,
    };

    private static double? ReadNonNegativeNumber(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Number
            && element.TryGetDouble(out double number)
            && double.IsFinite(number)
            && number >= 0.0)
        {
            return number;
        }

        if (element.ValueKind == JsonValueKind.String
            && double.TryParse(
                element.GetString(),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out double parsed)
            && double.IsFinite(parsed)
            && parsed >= 0.0)
        {
            return parsed;
        }

        return null;
    }

    private static int? ReadInt32(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out int number))
        {
            return number;
        }

        if (element.ValueKind == JsonValueKind.String
            && int.TryParse(element.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
        {
            return parsed;
        }

        return null;
    }

    private static long? ReadInt64(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out long number))
        {
            return number;
        }

        if (element.ValueKind == JsonValueKind.String
            && long.TryParse(element.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed))
        {
            return parsed;
        }

        return null;
    }

    private static FlowCredits Unusable(string failure) => new(0.0, string.Empty, null, null, failure);

    private readonly record struct FlowCredits(
        double Credits,
        string PlanName,
        DateTimeOffset? ResetsAt,
        TimeSpan? ResetCountdown,
        string? Failure);
}
