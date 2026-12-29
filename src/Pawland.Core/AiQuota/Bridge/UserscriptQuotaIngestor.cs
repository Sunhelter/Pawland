using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;

namespace Pawland.Core.AiQuota.Bridge;

/// <summary>
/// 脚本推送处理结论
/// </summary>
public sealed record UserscriptQuotaIngestResult(
    bool Accepted,
    string Provider,
    bool Succeeded,
    string Message,
    AiQuotaSnapshot? Snapshot,
    string AccountId = QuotaEntryKey.DefaultAccountId)
{
    public static UserscriptQuotaIngestResult Reject(
        string provider,
        string message,
        string accountId = QuotaEntryKey.DefaultAccountId)
        => new(false, provider, false, message, null, QuotaEntryKey.NormalizeAccountId(accountId));
}

/// <summary>
/// 脚本推送快照分发器
/// </summary>
public sealed class UserscriptQuotaIngestor
{
    private const string GeminiSite = "gemini.google.com";

    private const string AntigravitySite = "antigravity.google.com";

    private const string GoogleFlowSite = "flow.google.com";

    private const string AiStudioSite = "aistudio.google.com";

    private const string WorkBuddySite = "workbuddy.cn";

    private const string DeepSeekSite = "platform.deepseek.com";

    // 回填到响应中的来源名最大长度，避免超长文本写回给脚本。
    private const int MaxProviderNameLength = 32;

    // 解析失败也算「已接受」，只是快照带有失败原因。
    [SuppressMessage(
        "Performance",
        "CA1822:Mark members as static",
        Justification = "桥接服务以实例形式注入本类，后续按来源补充配置或日志时不必修改调用点。")]
    public UserscriptQuotaIngestResult Dispatch(QuotaBridgeIngestRequest? request, DateTimeOffset now)
    {
        if (request is null)
        {
            return UserscriptQuotaIngestResult.Reject(string.Empty, "请求正文为空。");
        }

        string accountId = QuotaEntryKey.NormalizeAccountId(request.AccountId);
        string rawProvider = Limit(request.Provider?.Trim() ?? string.Empty, MaxProviderNameLength);

        if (rawProvider.Length == 0)
        {
            return UserscriptQuotaIngestResult.Reject(string.Empty, "缺少 provider 字段。", accountId);
        }

        if (!QuotaBridgeProtocol.TryParseProvider(rawProvider, out AiQuotaProviderKind kind))
        {
            return UserscriptQuotaIngestResult.Reject(
                rawProvider,
                $"不支持的额度来源「{rawProvider}」，请升级篡改猴脚本后重试。",
                accountId);
        }

        // 协议字段使用枚举名（脚本据此核对来源），面向用户的文案使用各来源的展示名。
        string providerName = QuotaBridgeProtocol.ProviderName(kind);
        string displayName = QuotaBridgeProtocol.DisplayName(kind);

        if (kind == AiQuotaProviderKind.OpenCodeGo)
        {
            // OpenCode Go 使用个人 API Key 直连刷新，不支持脚本推送。
            return UserscriptQuotaIngestResult.Reject(
                providerName,
                "OpenCode Go 使用个人 API Key 直连刷新，不支持通过篡改猴脚本同步。",
                accountId);
        }

        if (request.StatusCode is int declared && declared is < 100 or > 599)
        {
            return UserscriptQuotaIngestResult.Reject(providerName, "statusCode 必须是 100 到 599 之间的整数。", accountId);
        }

        DateTimeOffset fetchedAt = request.FetchedAt is DateTimeOffset value && value != default ? value : now;
        HttpStatusCode status = (HttpStatusCode)(request.StatusCode ?? 200);

        AiQuotaSnapshot? snapshot;
        try
        {
            snapshot = Parse(kind, request, status, fetchedAt);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return UserscriptQuotaIngestResult.Reject(providerName, $"解析 {displayName} 额度时出现异常，请稍后重试。", accountId);
        }

        if (snapshot is null)
        {
            return UserscriptQuotaIngestResult.Reject(providerName, BuildMissingBodyMessage(kind), accountId);
        }

        snapshot.AccountId = accountId;

        string message = snapshot.Succeeded
            ? BuildSuccessMessage(displayName, snapshot)
            : snapshot.ErrorMessage ?? $"{displayName} 额度解析失败，请稍后重试。";

        return new UserscriptQuotaIngestResult(true, providerName, snapshot.Succeeded, message, snapshot, accountId);
    }

    private static AiQuotaSnapshot? Parse(
        AiQuotaProviderKind kind,
        QuotaBridgeIngestRequest request,
        HttpStatusCode status,
        DateTimeOffset fetchedAt) => kind switch
    {
        AiQuotaProviderKind.GeminiWeb => ParseGemini(request, status, fetchedAt),
        AiQuotaProviderKind.AntigravityWeb => ParseWithBody(
            kind, AntigravitySite, request.Body, status, fetchedAt,
            body => AntigravityWebQuotaProvider.ParseQuotaSummary(body, fetchedAt)),
        AiQuotaProviderKind.WorkBuddy => ParseWithBody(
            kind, WorkBuddySite, request.Body, status, fetchedAt,
            body => WorkBuddyQuotaProvider.ParseResourceSummary(
                body,
                request.FreePackagesBody,
                request.PaidPackagesBody,
                fetchedAt)),
        AiQuotaProviderKind.DeepSeekWeb => ParseDeepSeek(request, status, fetchedAt),
        AiQuotaProviderKind.StitchWeb => ParseStitch(request, status, fetchedAt),
        AiQuotaProviderKind.GoogleFlowWeb => ParseWithBody(
            kind, GoogleFlowSite, request.Body, status, fetchedAt,
            body => GoogleFlowWebQuotaProvider.ParseBatchExecuteResponse(body, fetchedAt)),
        AiQuotaProviderKind.AiStudioBillingWeb => ParseAiStudioBilling(request, status, fetchedAt),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "未知的额度来源。"),
    };

    private static AiQuotaSnapshot? ParseWithBody(
        AiQuotaProviderKind kind,
        string site,
        string? body,
        HttpStatusCode status,
        DateTimeOffset fetchedAt,
        Func<string, AiQuotaSnapshot> parse)
    {
        AiQuotaSnapshot? failure = MapHttpFailure(kind, site, status, fetchedAt);
        if (failure is not null)
        {
            return failure;
        }

        return HasText(body) ? parse(body) : null;
    }

    // 状态码交给解析器判定会话状态，失效时的提示换成「回浏览器重新登录」。
    private static AiQuotaSnapshot? ParseGemini(
        QuotaBridgeIngestRequest request,
        HttpStatusCode status,
        DateTimeOffset fetchedAt)
    {
        if (IsSuccess(status) && !HasText(request.Body))
        {
            return null;
        }

        GeminiGraphQlResult parsed = GeminiWebQuotaProvider.ParseGraphQlResponse(
            request.Body,
            status,
            request.AccountHint,
            fetchedAt);

        AiQuotaSnapshot snapshot = parsed.Snapshot;

        if (parsed.State == GeminiSessionState.Expired)
        {
            snapshot.ErrorMessage = ExpiredMessage(QuotaBridgeProtocol.DisplayName(AiQuotaProviderKind.GeminiWeb), GeminiSite);
        }

        return snapshot;
    }

    // 三个接口状态码同源，正文缺一即视为请求不完整。
    private static AiQuotaSnapshot? ParseDeepSeek(
        QuotaBridgeIngestRequest request,
        HttpStatusCode status,
        DateTimeOffset fetchedAt)
    {
        AiQuotaSnapshot? failure = MapHttpFailure(AiQuotaProviderKind.DeepSeekWeb, DeepSeekSite, status, fetchedAt);
        if (failure is not null)
        {
            return failure;
        }

        if (!HasText(request.SummaryBody) || !HasText(request.AmountBody) || !HasText(request.CostBody))
        {
            return null;
        }

        return DeepSeekWebQuotaProvider.ParseSnapshot(
            request.SummaryBody,
            request.AmountBody,
            request.CostBody,
            fetchedAt);
    }

    private static AiQuotaSnapshot? ParseStitch(
        QuotaBridgeIngestRequest request,
        HttpStatusCode status,
        DateTimeOffset fetchedAt)
    {
        if (IsSuccess(status) && !HasText(request.Body))
        {
            return null;
        }

        return StitchWebQuotaProvider.ParseBatchExecuteResponse(request.Body, status, fetchedAt);
    }

    private static AiQuotaSnapshot? ParseAiStudioBilling(
        QuotaBridgeIngestRequest request,
        HttpStatusCode status,
        DateTimeOffset fetchedAt)
    {
        AiQuotaSnapshot? failure = MapHttpFailure(AiQuotaProviderKind.AiStudioBillingWeb, AiStudioSite, status, fetchedAt);
        if (failure is not null)
        {
            return failure;
        }

        if (!HasText(request.Body) && !HasText(request.CostBody) && !HasText(request.PrepayBody))
        {
            return null;
        }

        return AiStudioBillingWebQuotaProvider.ParseBillingResponse(
            request.Body,
            request.CostBody,
            request.PrepayBody,
            fetchedAt);
    }

    // 2xx 返回 null，表示可以继续解析正文。
    private static AiQuotaSnapshot? MapHttpFailure(
        AiQuotaProviderKind kind,
        string site,
        HttpStatusCode status,
        DateTimeOffset fetchedAt)
    {
        string displayName = QuotaBridgeProtocol.DisplayName(kind);
        int code = (int)status;

        if (code is 401 or 403)
        {
            return AiQuotaSnapshot.CreateFailure(kind, displayName, fetchedAt, ExpiredMessage(displayName, site));
        }

        if (code == 429)
        {
            return AiQuotaSnapshot.CreateFailure(kind, displayName, fetchedAt, $"{displayName} 额度接口返回 HTTP 429，请求过于频繁，请稍后重试。");
        }

        if (code is < 200 or >= 300)
        {
            return AiQuotaSnapshot.CreateFailure(
                kind,
                displayName,
                fetchedAt,
                $"{displayName} 额度接口返回 HTTP {code.ToString(CultureInfo.InvariantCulture)}，请稍后重试。");
        }

        return null;
    }

    private static string ExpiredMessage(string displayName, string site)
        => $"{displayName} 网页登录已失效，请在浏览器中重新登录 {site} 后重新同步。";

    private static string BuildSuccessMessage(string displayName, AiQuotaSnapshot snapshot)
        => snapshot.Windows.Count > 0
            ? $"已同步 {displayName} 的 {snapshot.Windows.Count.ToString(CultureInfo.InvariantCulture)} 项额度。"
            : $"已同步 {displayName} 的额度。";

    private static string BuildMissingBodyMessage(AiQuotaProviderKind kind) => kind switch
    {
        AiQuotaProviderKind.DeepSeekWeb => "DeepSeek 同步请求需要同时提供 summaryBody、amountBody 与 costBody 字段。",
        _ => $"{QuotaBridgeProtocol.DisplayName(kind)} 同步请求缺少 body 字段。",
    };

    private static bool IsSuccess(HttpStatusCode status) => (int)status is >= 200 and < 300;

    private static bool HasText([NotNullWhen(true)] string? value) => !string.IsNullOrWhiteSpace(value);

    private static string Limit(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..maxLength];
}
