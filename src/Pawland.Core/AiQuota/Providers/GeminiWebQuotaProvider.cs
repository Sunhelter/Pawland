using System.Net;
using System.Text.Json;
using Pawland.Core.Capsules;

namespace Pawland.Core.AiQuota.Providers;

/// <summary>Gemini 会话在本次解析后的处置结论（ADR-0008）。</summary>
public enum GeminiSessionState
{
    /// <summary>会话可用，额度已解析或只是本次数据为空。</summary>
    Valid = 0,

    /// <summary>会话已失效（401/403、登录页 HTML 或 GraphQL 状态码 16），需要回浏览器重新登录。</summary>
    Expired = 1,

    /// <summary>账号没有访问用量接口的权限（GraphQL 状态码 7），账号本身仍然有效。</summary>
    Forbidden = 2,

    /// <summary>被限流（HTTP 429），稍后重试即可。</summary>
    RateLimited = 3,

    /// <summary>其他无法归类的失败（网络、结构变更等）。</summary>
    Unknown = 4,
}

/// <summary>Gemini GraphQL 响应的一次解析结果：快照与需要上游处理的会话状态。</summary>
/// <param name="Snapshot">本次解析出的快照。</param>
/// <param name="State">会话状态，<see cref="GeminiSessionState.Expired"/> 表示需要回浏览器重新登录。</param>
public readonly record struct GeminiGraphQlResult(AiQuotaSnapshot Snapshot, GeminiSessionState State);

/// <summary>
/// Gemini Web 额度源（ADR-0008）：提供 GraphQL 响应的纯函数解析与协议常量。
/// </summary>
/// <remarks>
/// <para>数据由篡改猴脚本在浏览器内请求 <c>GEMINI_WEB_GRAPHQL</c> 的 <c>executeQuery</c> 后推送，
/// 应用不持有凭据也不发起外部请求。</para>
/// <para>接口协议与字段路径参考 <c>xiaotang-daozai</c>（MIT），出处见
/// <c>THIRD_PARTY_NOTICES.md</c>；本仓库不包含对方源代码。</para>
/// </remarks>
public sealed class GeminiWebQuotaProvider : IAiQuotaProvider
{
    /// <summary>用量页地址，用于引导用户在浏览器中重新登录。</summary>
    public const string UsagePageUrl = "https://gemini.google.com/usage";

    /// <summary>5 小时窗口的额度池标识。</summary>
    public const string FiveHourPool = "GXU_FIVE_HOURLY";

    /// <summary>每周窗口的额度池标识。</summary>
    public const string WeeklyPool = "GXU_WEEKLY";

    /// <summary>5 小时窗口的展示标签。</summary>
    public const string FiveHourLabel = "5 小时";

    /// <summary>每周窗口的展示标签。</summary>
    public const string WeeklyLabel = "本周";

    /// <summary>登录失效时的统一引导文案。</summary>
    public const string ExpiredHint = "请在浏览器中重新登录 gemini.google.com 后重新同步。";

    /// <summary>接口状态码：需要重新登录。</summary>
    private const int StatusCodeUnauthenticated = 16;

    /// <summary>接口状态码：无访问权限。</summary>
    private const int StatusCodePermissionDenied = 7;

    /// <summary>订阅档位 <c>TIER1</c> 对应的套餐名。</summary>
    private const string TierOnePlanName = "AI Pro";

    /// <inheritdoc />
    public AiQuotaProviderKind Kind => AiQuotaProviderKind.GeminiWeb;

    /// <inheritdoc />
    public string DisplayName => "Gemini";

    /// <summary>剥离响应前缀 <c>)]}'</c> 并移除首尾空白。</summary>
    /// <param name="body">接口响应正文，可以为 <see langword="null"/>。</param>
    /// <returns>可直接用于 JSON 解析的文本。</returns>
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

    /// <summary>解析 Gemini 用量接口响应正文并判定会话状态。</summary>
    /// <param name="body">响应正文（可带 <c>)]}'</c> 前缀）。</param>
    /// <param name="statusCode">HTTP 状态码。</param>
    /// <param name="email">会话登录邮箱，用于生成脱敏账号标识。</param>
    /// <param name="fetchedAt">快照时刻。</param>
    /// <returns>快照与会话状态；状态为 <see cref="GeminiSessionState.Expired"/> 时需引导回浏览器重新登录。</returns>
    public static GeminiGraphQlResult ParseGraphQlResponse(
        string? body,
        HttpStatusCode statusCode,
        string? email,
        DateTimeOffset fetchedAt)
    {
        AiQuotaSnapshot snapshot = NewSnapshot(fetchedAt, email);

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

        if (!IsSuccess(statusCode))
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
                    snapshot.AsFailure($"Gemini 额度接口未返回 5 小时或本周额度{hint}，接口结构可能已变更。"),
                    GeminiSessionState.Unknown);
            }

            snapshot.Windows = windows;
            snapshot.PlanName = planName;
            return new(snapshot, GeminiSessionState.Valid);
        }
    }

    /// <summary>把 <c>getUsageInfo.pools</c> 里的两个额度池转成窗口。</summary>
    /// <param name="usageInfo">用量信息对象。</param>
    /// <param name="windows">目标窗口列表。</param>
    /// <param name="fetchedAt">快照时刻，用于换算倒计时。</param>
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
            QuotaWindow? window = id switch
            {
                FiveHourPool => BuildWindow(pool, FiveHourLabel, fiveHour, fetchedAt),
                WeeklyPool => BuildWindow(pool, WeeklyLabel, weekly, fetchedAt),
                _ => null,
            };

            if (window is null)
            {
                continue;
            }

            if (id == FiveHourPool)
            {
                fiveHour = window;
            }
            else
            {
                weekly = window;
            }
        }

        // 固定顺序：5 小时在前、本周在后，与界面上的短窗优先展示一致。
        if (fiveHour is not null)
        {
            windows.Add(fiveHour);
        }

        if (weekly is not null)
        {
            windows.Add(weekly);
        }
    }

    /// <summary>把单个额度池转成窗口。</summary>
    /// <param name="pool">额度池对象。</param>
    /// <param name="label">窗口标签。</param>
    /// <param name="existing">同一标签已解析出的窗口，用于避免重复追加。</param>
    /// <param name="fetchedAt">快照时刻，用于换算倒计时。</param>
    /// <returns>窗口；缺 <c>percentageUsed</c> 时为 <see langword="null"/>。</returns>
    private static QuotaWindow? BuildWindow(
        JsonElement pool,
        string label,
        QuotaWindow? existing,
        DateTimeOffset fetchedAt)
    {
        if (existing is not null)
        {
            return null;
        }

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

        QuotaWindow window = new()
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

    /// <summary>在额度池对象中查找池标识。</summary>
    /// <returns><see cref="FiveHourPool"/> / <see cref="WeeklyPool"/>；未识别时为空串。</returns>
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

    /// <summary>递归枚举对象里的字符串值（限深 3 层），用于兼容字段名的细微差异。</summary>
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

    /// <summary>读取响应项里的 GraphQL 错误状态码。</summary>
    /// <param name="item">响应项（数组中的一项，或唯一的根对象）。</param>
    /// <returns><c>errors[].extensions.status.code</c>；没有错误时为 <see langword="null"/>。</returns>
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

    /// <summary>取出响应项里的 <c>getUsageInfo</c> 对象。</summary>
    /// <returns>找到时为 <see langword="true"/>。</returns>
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

    /// <summary>按订阅档位给出套餐名。</summary>
    /// <returns>套餐名；档位未知时为空串（不猜测）。</returns>
    private static string ResolvePlanName(JsonElement usageInfo)
    {
        if (!AiQuotaText.TryGetProperty(usageInfo, "subscriptionTier", out JsonElement tier)
            || tier.ValueKind != JsonValueKind.String)
        {
            return string.Empty;
        }

        return string.Equals(tier.GetString(), "TIER1", StringComparison.Ordinal) ? TierOnePlanName : string.Empty;
    }

    /// <summary>把响应根元素展开成可遍历的项：数组逐项返回，对象当作唯一一项。</summary>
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

    /// <summary>判断状态码是否属于成功范围。</summary>
    /// <param name="statusCode">HTTP 状态码。</param>
    private static bool IsSuccess(HttpStatusCode statusCode)
        => (int)statusCode is >= 200 and < 300;

    /// <summary>创建用于展示的初始快照。</summary>
    /// <param name="fetchedAt">快照时刻。</param>
    /// <param name="email">登录邮箱，用于脱敏账号标识。</param>
    private static AiQuotaSnapshot NewSnapshot(DateTimeOffset fetchedAt, string? email) => new()
    {
        Provider = AiQuotaProviderKind.GeminiWeb,
        DisplayName = "Gemini",
        FetchedAt = fetchedAt,
        AccountLabel = AiQuotaText.MaskEmail(email),
    };
}
