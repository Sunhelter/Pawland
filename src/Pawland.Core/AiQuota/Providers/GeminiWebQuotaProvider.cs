using System.Net;
using System.Text.Json;
using Pawland.Core.Capsules;

namespace Pawland.Core.AiQuota.Providers;

/// <summary>
/// Gemini 会话解析状态
/// </summary>
public enum GeminiSessionState
{
    Valid = 0,

    Expired = 1,

    Forbidden = 2,

    RateLimited = 3,

    Unknown = 4,
}

/// <summary>
/// Gemini 响应解析结果
/// </summary>
public readonly record struct GeminiGraphQlResult(AiQuotaSnapshot Snapshot, GeminiSessionState State);

/// <summary>
/// Gemini 网页额度源
/// </summary>
public sealed class GeminiWebQuotaProvider : IAiQuotaProvider
{
    // 协议常量：用量页地址、额度池标识与展示标签。
    public const string UsagePageUrl = "https://gemini.google.com/usage";
    public const string FiveHourPool = "GXU_FIVE_HOURLY";
    public const string WeeklyPool = "GXU_WEEKLY";
    public const string FiveHourLabel = "5 小时";
    public const string WeeklyLabel = "每周";

    public const string ExpiredHint = "请在浏览器中重新登录 gemini.google.com 后重新同步。";

    private const int StatusCodeUnauthenticated = 16;

    private const int StatusCodePermissionDenied = 7;

    private const string TierOnePlanName = "AI Pro";

    private const string TierTwoPlanName = "AI Ultra";

    private const string PlusPlanName = "AI Plus";

    public AiQuotaProviderKind Kind => AiQuotaProviderKind.GeminiWeb;

    public string DisplayName => "Gemini";

    public static string StripAntiHijackPrefix(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return string.Empty;
        }

        string text = body.TrimStart();

        return text.StartsWith(AiQuotaText.AntiHijackPrefix, StringComparison.Ordinal)
            ? text[AiQuotaText.AntiHijackPrefix.Length..].TrimStart()
            : text;
    }

    public static GeminiGraphQlResult ParseGraphQlResponse(
        string? body,
        HttpStatusCode statusCode,
        string? email,
        DateTimeOffset fetchedAt)
    {
        AiQuotaSnapshot snapshot = AiQuotaText.CreateSnapshot(AiQuotaProviderKind.GeminiWeb, "Gemini", fetchedAt);
        snapshot.AccountLabel = string.IsNullOrWhiteSpace(email) ? string.Empty : email.Trim();

        if (statusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            return new(
                snapshot.AsFailure($"Gemini 网页登录已失效，{ExpiredHint}"),
                GeminiSessionState.Expired);
        }

        if (statusCode == HttpStatusCode.TooManyRequests)
        {
            return new(
                snapshot.AsFailure("Gemini 额度接口返回 HTTP 429，请求过于频繁，请稍后重试。"),
                GeminiSessionState.RateLimited);
        }

        if ((int)statusCode is < 200 or >= 300)
        {
            return new(
                snapshot.AsFailure($"Gemini 额度接口返回 HTTP {(int)statusCode}，请稍后重试。"),
                GeminiSessionState.Unknown);
        }

        string payload = StripAntiHijackPrefix(body);
        if (payload.Length == 0)
        {
            return new(snapshot.AsFailure("Gemini 额度接口未返回内容，请稍后重试。"), GeminiSessionState.Unknown);
        }

        // 登录失效时服务端会返回登录页 HTML 而非 JSON。
        if (payload[0] == '<')
        {
            return new(
                snapshot.AsFailure($"Gemini 网页登录已失效，{ExpiredHint}"),
                GeminiSessionState.Expired);
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(payload);
        }
        catch (JsonException)
        {
            return new(
                snapshot.AsFailure("Gemini 额度接口返回的内容无法解析，接口结构可能已变更。"),
                GeminiSessionState.Unknown);
        }

        using (document)
        {
            JsonElement root = document.RootElement;

            int? graphQlStatus = null;
            var windows = new List<QuotaWindow>(2);
            string planName = string.Empty;

            foreach (JsonElement item in EnumerateItems(root))
            {
                int? itemStatus = ReadGraphQlStatus(item);
                if (itemStatus is int code)
                {
                    if (code == StatusCodeUnauthenticated)
                    {
                        return new(
                            snapshot.AsFailure($"Gemini 网页登录已失效，{ExpiredHint}"),
                            GeminiSessionState.Expired);
                    }

                    if (code == StatusCodePermissionDenied)
                    {
                        // 权限不足与登录失效区分归类，避免误判有效账号。
                        return new(
                            snapshot.AsFailure("当前 Google 账号无权访问 Gemini 用量接口，请确认账号已开通相应套餐。"),
                            GeminiSessionState.Forbidden);
                    }

                    graphQlStatus ??= code;
                }

                if (!TryFindUsageInfo(item, out JsonElement usageInfo))
                {
                    continue;
                }

                planName = ResolvePlanName(usageInfo);
                AppendPools(usageInfo, windows, fetchedAt);
            }

            if (windows.Count == 0)
            {
                string hint = graphQlStatus is int failedCode
                    ? $"（状态码 {failedCode}）"
                    : string.Empty;

                return new(
                    snapshot.AsFailure($"Gemini 额度接口未返回 5 小时或每周额度{hint}，接口结构可能已变更。"),
                    GeminiSessionState.Unknown);
            }

            snapshot.Windows = windows;
            snapshot.PlanName = planName;
            return new(snapshot, GeminiSessionState.Valid);
        }
    }

    private static void AppendPools(JsonElement usageInfo, List<QuotaWindow> windows, DateTimeOffset fetchedAt)
    {
        if (!AiQuotaText.TryGetProperty(usageInfo, "pools", out JsonElement pools)
            || pools.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        QuotaWindow? fiveHour = null;
        QuotaWindow? weekly = null;

        foreach (JsonElement pool in pools.EnumerateArray())
        {
            if (pool.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            string id = FindPoolId(pool);
            if (id.Length == 0)
            {
                continue;
            }

            bool isFiveHour = id == FiveHourPool;
            if ((isFiveHour ? fiveHour : weekly) is not null)
            {
                continue;
            }

            QuotaWindow? window = BuildWindow(pool, isFiveHour ? FiveHourLabel : WeeklyLabel, fetchedAt);
            if (isFiveHour)
            {
                fiveHour = window;
            }
            else
            {
                weekly = window;
            }
        }

        // 固定顺序：5 小时在前、每周在后，与界面上的短窗优先展示一致。
        if (fiveHour is not null)
        {
            windows.Add(fiveHour);
        }

        if (weekly is not null)
        {
            windows.Add(weekly);
        }
    }

    private static QuotaWindow? BuildWindow(JsonElement pool, string label, DateTimeOffset fetchedAt)
    {
        // 具体数值在 gxu 子对象里；结构变化时退回池对象本身。
        bool hasGxu = AiQuotaText.TryGetProperty(pool, "gxu", out JsonElement gxu)
            && gxu.ValueKind == JsonValueKind.Object;
        JsonElement source = hasGxu ? gxu : pool;

        double? used = AiQuotaText.ReadNumber(source, "percentageUsed");
        if (used is null && hasGxu)
        {
            used = AiQuotaText.ReadNumber(pool, "percentageUsed");
        }

        if (AiQuotaText.FromRatioOrPercent(used ?? double.NaN) is not double usedPercent)
        {
            return null;
        }

        var window = new QuotaWindow
        {
            Label = label,
            RemainingPercent = Math.Clamp(100.0 - usedPercent, 0.0, 100.0),
        };

        DateTimeOffset? resetsAt = AiQuotaText.ReadTimestamp(source, "windowRefreshesAt", "windowRefreshAt");
        if (resetsAt is null && hasGxu)
        {
            resetsAt = AiQuotaText.ReadTimestamp(pool, "windowRefreshesAt", "windowRefreshAt");
        }

        if (resetsAt is DateTimeOffset at)
        {
            window.ResetsAt = at;
            window.ResetPrecision = ResetTimePrecision.Second;

            TimeSpan countdown = at - fetchedAt;
            window.ResetCountdown = countdown > TimeSpan.Zero
                ? AiQuotaText.AlignDown(countdown, ResetTimePrecision.Second)
                : null;
        }

        return window;
    }

    private static string FindPoolId(JsonElement pool)
    {
        foreach (string candidate in EnumerateStrings(pool, 0))
        {
            if (candidate is FiveHourPool or WeeklyPool)
            {
                return candidate;
            }
        }

        return string.Empty;
    }

    private static IEnumerable<string> EnumerateStrings(JsonElement element, int depth)
    {
        if (depth > 3)
        {
            yield break;
        }

        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                yield return element.GetString() ?? string.Empty;
                break;

            case JsonValueKind.Object:
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    foreach (string value in EnumerateStrings(property.Value, depth + 1))
                    {
                        yield return value;
                    }
                }

                break;

            case JsonValueKind.Array:
                foreach (JsonElement item in element.EnumerateArray())
                {
                    foreach (string value in EnumerateStrings(item, depth + 1))
                    {
                        yield return value;
                    }
                }

                break;
        }
    }

    private static int? ReadGraphQlStatus(JsonElement item)
    {
        if (!AiQuotaText.TryGetProperty(item, "errors", out JsonElement errors)
            || errors.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (JsonElement error in errors.EnumerateArray())
        {
            if (error.ValueKind != JsonValueKind.Object
                || !AiQuotaText.TryGetProperty(error, "extensions", out JsonElement extensions)
                || extensions.ValueKind != JsonValueKind.Object
                || !AiQuotaText.TryGetProperty(extensions, "status", out JsonElement status)
                || status.ValueKind != JsonValueKind.Object
                || AiQuotaText.ReadNumber(status, "code") is not double code)
            {
                continue;
            }

            return (int)code;
        }

        return null;
    }

    private static bool TryFindUsageInfo(JsonElement item, out JsonElement usageInfo)
    {
        usageInfo = default;

        if (!AiQuotaText.TryGetProperty(item, "data", out JsonElement data)
            || data.ValueKind != JsonValueKind.Object
            || !AiQuotaText.TryGetProperty(data, "viewer", out JsonElement viewer)
            || viewer.ValueKind != JsonValueKind.Object
            || !AiQuotaText.TryGetProperty(viewer, "rpcs", out JsonElement rpcs)
            || rpcs.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        return AiQuotaText.TryGetProperty(rpcs, "getUsageInfo", out usageInfo)
            && usageInfo.ValueKind == JsonValueKind.Object;
    }

    private static string ResolvePlanName(JsonElement usageInfo)
    {
        if (!AiQuotaText.TryGetProperty(usageInfo, "subscriptionTier", out JsonElement tier)
            || tier.ValueKind != JsonValueKind.String)
        {
            return string.Empty;
        }

        string normalized = (tier.GetString() ?? string.Empty).Trim().ToUpperInvariant();
        if (normalized.Length == 0)
        {
            return string.Empty;
        }

        if (normalized is "TIER2" or "TIER_2" || normalized.Contains("ULTRA", StringComparison.Ordinal))
        {
            return TierTwoPlanName;
        }

        if (normalized is "TIER1" or "TIER_1" || normalized.Contains("PRO", StringComparison.Ordinal))
        {
            return TierOnePlanName;
        }

        if (normalized.Contains("PLUS", StringComparison.Ordinal))
        {
            return PlusPlanName;
        }

        return string.Empty;
    }

    private static IEnumerable<JsonElement> EnumerateItems(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in root.EnumerateArray())
            {
                yield return item;
            }

            yield break;
        }

        yield return root;
    }
}
