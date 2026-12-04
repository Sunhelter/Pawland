using System.Globalization;
using System.Net;
using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;

namespace Pawland.Core.AiQuota.Bridge;

/// <summary>一次脚本推送的处理结论。</summary>
/// <param name="Accepted">协议层是否接受（来源受支持、正文齐全、状态码合法）。</param>
/// <param name="Provider">协议里的来源名，请求带了什么就回什么；未知来源时原样回填便于排障。</param>
/// <param name="Succeeded">解析出的快照是否成功。</param>
/// <param name="Message">中文结果或失败原因，可直接展示在脚本菜单与日志里。</param>
/// <param name="Snapshot">解析出的快照；<paramref name="Accepted"/> 为 <see langword="false"/> 时为 <see langword="null"/>。</param>
public sealed record UserscriptQuotaIngestResult(
    bool Accepted,
    string Provider,
    bool Succeeded,
    string Message,
    AiQuotaSnapshot? Snapshot)
{
    /// <summary>构造一条「请求不合法」的结论。</summary>
    /// <param name="provider">请求里带的来源名。</param>
    /// <param name="message">中文原因。</param>
    public static UserscriptQuotaIngestResult Reject(string provider, string message)
        => new(false, provider, false, message, null);
}

/// <summary>
/// 篡改猴脚本推送的原始响应 → 额度快照的纯函数分发器（ADR-0008）。
/// </summary>
/// <remarks>
/// <para>脚本只搬运只读接口的原始正文与状态码，解析全部复用各来源既有的静态解析器，
/// 不在 JS 与 C# 之间维护两套口径：Gemini 走 <see cref="GeminiWebQuotaProvider.ParseGraphQlResponse"/>，
/// Antigravity / WorkBuddy / DeepSeek 各自走自己的 <c>Parse*</c>。</para>
/// <para>HTTP 状态码在进解析器之前统一翻译：401 / 403 提示用户回浏览器重新登录该站点（脚本方案下
/// 没有 CDP 重连，也没有「添加账号」），429 提示限流，其余非 2xx 只报状态码。</para>
/// </remarks>
public sealed class UserscriptQuotaIngestor
{
    /// <summary>来源在提示文案里出现的站点地址，用于引导用户回浏览器重新登录。</summary>
    private const string GeminiSite = "gemini.google.com";

    private const string AntigravitySite = "antigravity.google.com";

    private const string WorkBuddySite = "workbuddy.cn";

    private const string DeepSeekSite = "platform.deepseek.com";

    /// <summary>回填到响应里的来源名最大长度，避免把超长脏字符串带回给脚本。</summary>
    private const int MaxProviderNameLength = 32;

    /// <summary>处理一次脚本推送。</summary>
    /// <param name="request">脚本提交的请求。</param>
    /// <param name="now">服务端当前时刻，请求没有带采集时刻时用它。</param>
    /// <returns>处理结论；解析失败也算「已接受」，只是快照带失败原因。</returns>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Performance",
        "CA1822:Mark members as static",
        Justification = "桥接服务以实例形式注入本类，后续按来源补配置或日志时不必改调用点。")]
    public UserscriptQuotaIngestResult Dispatch(QuotaBridgeIngestRequest? request, DateTimeOffset now)
    {
        if (request is null)
        {
            return UserscriptQuotaIngestResult.Reject(string.Empty, "请求正文为空。");
        }

        string rawProvider = Limit(request.Provider?.Trim() ?? string.Empty, MaxProviderNameLength);

        if (rawProvider.Length == 0)
        {
            return UserscriptQuotaIngestResult.Reject(string.Empty, "缺少 provider 字段。");
        }

        if (!QuotaBridgeProtocol.TryParseProvider(rawProvider, out AiQuotaProviderKind kind))
        {
            return UserscriptQuotaIngestResult.Reject(
                rawProvider,
                $"不支持的额度来源「{rawProvider}」，请升级篡改猴脚本后重试。");
        }

        // 协议字段用枚举名（脚本据此核对来源），面向用户的文案用各来源的展示名。
        string providerName = QuotaBridgeProtocol.ProviderName(kind);
        string displayName = QuotaBridgeProtocol.DisplayName(kind);

        if (kind == AiQuotaProviderKind.OpenCodeGo)
        {
            // OpenCode Go 走个人 API Key 直连，不需要也不接受脚本推送（ADR-0008）。
            return UserscriptQuotaIngestResult.Reject(
                providerName,
                "OpenCode Go 使用个人 API Key 直连刷新，不支持通过篡改猴脚本同步。");
        }

        if (request.StatusCode is int declared && declared is < 100 or > 599)
        {
            return UserscriptQuotaIngestResult.Reject(
                providerName,
                "statusCode 必须是 100 到 599 之间的整数。");
        }

        DateTimeOffset fetchedAt = request.FetchedAt is DateTimeOffset value && value != default ? value : now;
        var status = (HttpStatusCode)(request.StatusCode ?? 200);

        AiQuotaSnapshot? snapshot;
        try
        {
            snapshot = Parse(kind, request, status, fetchedAt);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return UserscriptQuotaIngestResult.Reject(
                providerName,
                $"解析 {displayName} 额度时出现异常，请稍后重试。");
        }

        if (snapshot is null)
        {
            return UserscriptQuotaIngestResult.Reject(providerName, BuildMissingBodyMessage(kind));
        }

        string message = snapshot.Succeeded
            ? BuildSuccessMessage(displayName, snapshot)
            : snapshot.ErrorMessage ?? $"{displayName} 额度解析失败，请稍后重试。";

        return new UserscriptQuotaIngestResult(true, providerName, snapshot.Succeeded, message, snapshot);
    }

    /// <summary>按来源分发到各自的静态解析器。</summary>
    /// <param name="kind">来源。</param>
    /// <param name="request">脚本请求。</param>
    /// <param name="status">HTTP 状态码。</param>
    /// <param name="fetchedAt">快照时刻。</param>
    /// <returns>解析出的快照；非 2xx 时是带中文原因的失败快照。</returns>
    private static AiQuotaSnapshot? Parse(
        AiQuotaProviderKind kind,
        QuotaBridgeIngestRequest request,
        HttpStatusCode status,
        DateTimeOffset fetchedAt) => kind switch
    {
        AiQuotaProviderKind.GeminiWeb => ParseGemini(request, status, fetchedAt),
        AiQuotaProviderKind.AntigravityWeb => ParseAntigravity(request, status, fetchedAt),
        AiQuotaProviderKind.WorkBuddy => ParseWorkBuddy(request, status, fetchedAt),
        AiQuotaProviderKind.DeepSeekWeb => ParseDeepSeek(request, status, fetchedAt),
        AiQuotaProviderKind.StitchWeb => ParseStitch(request, status, fetchedAt),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "未知的额度来源。"),
    };

    /// <summary>Gemini：状态码交给解析器判定会话状态，失效时把引导换成「回浏览器重新登录」。</summary>
    /// <returns>快照；2xx 但没有正文时为 <see langword="null"/>。</returns>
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

        // 解析器给的失效引导面向「设置页重新连接」，脚本方案下应改为回浏览器重新登录。
        if (parsed.State == GeminiSessionState.Expired)
        {
            snapshot.ErrorMessage = ExpiredMessage(QuotaBridgeProtocol.DisplayName(AiQuotaProviderKind.GeminiWeb), GeminiSite);
        }

        return snapshot;
    }

    /// <summary>Antigravity：先翻译状态码，再交给 <c>ParseQuotaSummary</c>。</summary>
    private static AiQuotaSnapshot? ParseAntigravity(
        QuotaBridgeIngestRequest request,
        HttpStatusCode status,
        DateTimeOffset fetchedAt)
    {
        string displayName = QuotaBridgeProtocol.DisplayName(AiQuotaProviderKind.AntigravityWeb);

        AiQuotaSnapshot? failure = MapHttpFailure(AiQuotaProviderKind.AntigravityWeb, displayName, AntigravitySite, status, fetchedAt);
        if (failure is not null)
        {
            return failure;
        }

        if (!HasText(request.Body))
        {
            return null;
        }

        return AntigravityWebQuotaProvider.ParseQuotaSummary(request.Body, fetchedAt);
    }

    /// <summary>WorkBuddy：先翻译状态码，再交给 <c>ParseResourceSummary</c>。</summary>
    private static AiQuotaSnapshot? ParseWorkBuddy(
        QuotaBridgeIngestRequest request,
        HttpStatusCode status,
        DateTimeOffset fetchedAt)
    {
        string displayName = QuotaBridgeProtocol.DisplayName(AiQuotaProviderKind.WorkBuddy);

        AiQuotaSnapshot? failure = MapHttpFailure(AiQuotaProviderKind.WorkBuddy, displayName, WorkBuddySite, status, fetchedAt);
        if (failure is not null)
        {
            return failure;
        }

        if (!HasText(request.Body))
        {
            return null;
        }

        return WorkBuddyQuotaProvider.ParseResourceSummary(request.Body, fetchedAt);
    }

    /// <summary>DeepSeek：三个接口的状态码同源，先翻译状态码，再交给 <c>ParseSnapshot</c>。</summary>
    private static AiQuotaSnapshot? ParseDeepSeek(
        QuotaBridgeIngestRequest request,
        HttpStatusCode status,
        DateTimeOffset fetchedAt)
    {
        string displayName = QuotaBridgeProtocol.DisplayName(AiQuotaProviderKind.DeepSeekWeb);

        AiQuotaSnapshot? failure = MapHttpFailure(AiQuotaProviderKind.DeepSeekWeb, displayName, DeepSeekSite, status, fetchedAt);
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

    /// <summary>Stitch：状态码与结构判定都交给解析器，它自己会给出登录失效 / 未开通 / 改版的中文原因。</summary>
    /// <returns>快照；2xx 但没有正文时为 <see langword="null"/>。</returns>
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

    /// <summary>把 HTTP 状态码翻译成失败快照；2xx 返回 <see langword="null"/> 表示可以继续解析。</summary>
    /// <param name="kind">来源。</param>
    /// <param name="displayName">来源展示名，用于提示文案。</param>
    /// <param name="site">站点地址，用于引导回浏览器重新登录。</param>
    /// <param name="status">HTTP 状态码。</param>
    /// <param name="fetchedAt">快照时刻。</param>
    private static AiQuotaSnapshot? MapHttpFailure(
        AiQuotaProviderKind kind,
        string displayName,
        string site,
        HttpStatusCode status,
        DateTimeOffset fetchedAt)
    {
        int code = (int)status;

        if (code is 401 or 403)
        {
            return CreateFailure(kind, displayName, fetchedAt, ExpiredMessage(displayName, site));
        }

        if (code == 429)
        {
            return CreateFailure(kind, displayName, fetchedAt, $"{displayName} 额度接口返回 HTTP 429，请求过于频繁，请稍后重试。");
        }

        if (code is < 200 or >= 300)
        {
            return CreateFailure(
                kind,
                displayName,
                fetchedAt,
                $"{displayName} 额度接口返回 HTTP {code.ToString(CultureInfo.InvariantCulture)}，请稍后重试。");
        }

        return null;
    }

    /// <summary>会话失效的统一引导：回浏览器重新登录该站点再同步一次。</summary>
    /// <param name="displayName">来源展示名。</param>
    /// <param name="site">站点地址。</param>
    private static string ExpiredMessage(string displayName, string site)
        => $"{displayName} 网页登录已失效，请在浏览器中重新登录 {site} 后重新同步。";

    /// <summary>解析成功时的中文摘要。</summary>
    /// <param name="displayName">来源展示名。</param>
    /// <param name="snapshot">解析出的快照。</param>
    private static string BuildSuccessMessage(string displayName, AiQuotaSnapshot snapshot)
        => snapshot.Windows.Count > 0
            ? $"已同步 {displayName} 的 {snapshot.Windows.Count.ToString(CultureInfo.InvariantCulture)} 项额度。"
            : $"已同步 {displayName} 的额度。";

    /// <summary>缺少必需正文时的中文提示。</summary>
    /// <param name="kind">来源。</param>
    private static string BuildMissingBodyMessage(AiQuotaProviderKind kind) => kind switch
    {
        AiQuotaProviderKind.DeepSeekWeb => "DeepSeek 同步请求需要同时提供 summaryBody、amountBody 与 costBody 字段。",
        _ => $"{QuotaBridgeProtocol.DisplayName(kind)} 同步请求缺少 body 字段。",
    };

    /// <summary>构造只带原因的失败快照。</summary>
    /// <param name="kind">来源。</param>
    /// <param name="displayName">来源展示名，避免胶囊列表出现枚举名。</param>
    /// <param name="fetchedAt">快照时刻。</param>
    /// <param name="message">中文失败原因。</param>
    private static AiQuotaSnapshot CreateFailure(
        AiQuotaProviderKind kind,
        string displayName,
        DateTimeOffset fetchedAt,
        string message) => new()
        {
            Provider = kind,
            DisplayName = displayName,
            FetchedAt = fetchedAt,
            Succeeded = false,
            ErrorMessage = message,
            Windows = [],
        };

    /// <summary>判断状态码是否属于 2xx。</summary>
    private static bool IsSuccess(HttpStatusCode status) => (int)status is >= 200 and < 300;

    /// <summary>正文是否可用：空白串按缺失处理。</summary>
    private static bool HasText(string? value) => !string.IsNullOrWhiteSpace(value);

    /// <summary>截断过长的文本，避免把脚本侧的超长脏值写进响应。</summary>
    private static string Limit(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..maxLength];
}
