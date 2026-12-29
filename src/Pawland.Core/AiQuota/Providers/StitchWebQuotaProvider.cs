using System.Globalization;
using System.Net;
using System.Text.Json;
using Pawland.Core.Capsules;

namespace Pawland.Core.AiQuota.Providers;

/// <summary>
/// Stitch 网页额度源
/// </summary>
public sealed class StitchWebQuotaProvider : IAiQuotaProvider
{
    // 协议常量：设置页地址、批量执行端点与读取每日积分的 RPC 标识。
    public const string SettingsPageUrl = "https://stitch.google.com/settings";
    public const string BatchExecuteUrl =
        "https://stitch.google.com/_/Nemo/data/batchexecute?rpcids=N5xENe&source-path=%2Fsettings&rt=c";
    public const string RpcId = "N5xENe";
    public const string DailyCreditsLabel = "今日积分";
    public const string CreditsUnit = "积分";

    private const int UsedIndex = 8;
    private const int TotalIndex = 9;
    private const double DefaultDailyCreditsLimit = 400.0;

    private const string ExpiredMessage = "Stitch 网页登录已失效，请在浏览器中重新登录 stitch.google.com 后重新同步。";

    private const string NotEnabledMessage =
        "Stitch 未向该 Google 账号返回额度数据，请确认该账号已访问并开通 stitch.google.com 后重新同步。";

    private const string StructureMessage =
        "Stitch 额度接口返回的数据结构无法识别，接口结构可能已变更，请稍后重试。";

    public AiQuotaProviderKind Kind => AiQuotaProviderKind.StitchWeb;

    public string DisplayName => "Stitch";

    public static AiQuotaSnapshot ParseBatchExecuteResponse(
        string? body,
        HttpStatusCode statusCode,
        DateTimeOffset fetchedAt)
    {
        AiQuotaSnapshot snapshot = AiQuotaText.CreateSnapshot(AiQuotaProviderKind.StitchWeb, "Stitch", fetchedAt);

        if (DescribeHttpFailure(statusCode) is string httpFailure)
        {
            return snapshot.AsFailure(httpFailure);
        }

        if (string.IsNullOrWhiteSpace(body))
        {
            return snapshot.AsFailure("Stitch 额度接口未返回内容，请稍后重试。");
        }

        string text = body.Trim();

        // 未登录时服务端直接返回登录页 HTML 而非 401。
        if (text.StartsWith('<'))
        {
            return snapshot.AsFailure(ExpiredMessage);
        }

        if (text.StartsWith(AiQuotaText.AntiHijackPrefix, StringComparison.Ordinal))
        {
            text = text[AiQuotaText.AntiHijackPrefix.Length..];
        }

        if (!WizBatchExecuteParser.TryFindRpcEntry(text, RpcId, ReadRpcEntry, out StitchCredits credits))
        {
            // 仅在未解析出额度时将 Google 账号域名视为登录页佐证，避免误判有效分片。
            return snapshot.AsFailure(WizBatchExecuteParser.LooksLikeLoginPage(text) ? ExpiredMessage : StructureMessage);
        }

        if (credits.Failure is string failure)
        {
            return snapshot.AsFailure(failure);
        }

        double total = credits.Limit;
        double used = credits.Used;
        double remainingPercent = Math.Clamp((total - used) / total * 100.0, 0.0, 100.0);

        snapshot.Windows =
        [
            new QuotaWindow
            {
                Label = DailyCreditsLabel,
                RemainingPercent = remainingPercent,
                UsedAmount = used,
                TotalAmount = total,
                RemainingAmount = Math.Max(0.0, total - used),
                Unit = CreditsUnit,
            },
        ];

        return snapshot;
    }

    private static string? DescribeHttpFailure(HttpStatusCode statusCode)
    {
        int code = (int)statusCode;

        if (code is 401 or 403)
        {
            return ExpiredMessage;
        }

        if (code == 429)
        {
            return string.Create(
                CultureInfo.InvariantCulture,
                $"Stitch 额度接口返回 HTTP {code}，请求过于频繁，请稍后重试。");
        }

        return code is < 200 or >= 300
            ? string.Create(CultureInfo.InvariantCulture, $"Stitch 额度接口返回 HTTP {code}，请稍后重试。")
            : null;
    }

    private static (bool Found, StitchCredits Value) ReadRpcEntry(JsonElement entry)
    {
        // 第 6 个元素为 Wiz 的错误码数组（例如 [3]），与空载荷一样按「该账号未开通」处理。
        bool hasErrorCode = entry.GetArrayLength() > 5
            && entry[5].ValueKind == JsonValueKind.Array
            && entry[5].GetArrayLength() > 0;

        if (hasErrorCode || entry[2].ValueKind != JsonValueKind.String)
        {
            return (true, Unusable(NotEnabledMessage));
        }

        return (true, ReadDailyCredits(entry[2].GetString()));
    }

    private static StitchCredits ReadDailyCredits(string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            return DefaultZeroCredits();
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(payload);
            JsonElement data = document.RootElement;

            // 常规响应为单层数组；若外层多包一层则解包一次。
            if (data.ValueKind == JsonValueKind.Array
                && data.GetArrayLength() == 1
                && data[0].ValueKind == JsonValueKind.Array)
            {
                data = data[0];
            }

            if (data.ValueKind != JsonValueKind.Array)
            {
                return Unusable(StructureMessage);
            }

            // 今日使用量为 0 时接口可能返回空数组或把已用/上限省略为 null，按 0/400 回退。
            if (data.GetArrayLength() == 0)
            {
                return DefaultZeroCredits();
            }

            if (data.GetArrayLength() <= TotalIndex)
            {
                return Unusable(StructureMessage);
            }

            double? used = data[UsedIndex].ValueKind == JsonValueKind.Null
                ? 0.0
                : ReadCount(data[UsedIndex]);

            double? total = data[TotalIndex].ValueKind == JsonValueKind.Null
                ? DefaultDailyCreditsLimit
                : ReadCount(data[TotalIndex]);

            if (used is not double usedValue || total is not double totalValue)
            {
                return Unusable(StructureMessage);
            }

            return usedValue < 0.0 || totalValue <= 0.0
                ? Unusable(StructureMessage)
                : new StitchCredits(usedValue, totalValue, null);
        }
        catch (JsonException)
        {
            return Unusable(StructureMessage);
        }
    }

    private static double? ReadCount(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Number)
        {
            return value.TryGetDouble(out double number) && double.IsFinite(number) ? number : null;
        }

        if (value.ValueKind == JsonValueKind.String
            && double.TryParse(
                value.GetString(),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out double parsed)
            && double.IsFinite(parsed))
        {
            return parsed;
        }

        return null;
    }

    private static StitchCredits DefaultZeroCredits() => new(0.0, DefaultDailyCreditsLimit, null);

    private static StitchCredits Unusable(string failure) => new(0.0, 0.0, failure);

    private readonly record struct StitchCredits(double Used, double Limit, string? Failure);
}
