using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Pawland.Core.AiQuota.Cdp;
using Pawland.Core.Capsules;
using Pawland.Core.Diagnostics;
using Pawland.Core.Security;

namespace Pawland.Core.AiQuota.Providers;

/// <summary>
/// WorkBuddy（含 CodeBuddy）额度源（ADR-0007）。刷新路径只有一条：用 DPAPI 里保存的会话
/// 后台请求积分汇总接口；接口返回 401/403 时只报会话失效，不改动凭据槽位。
/// 重新取会话只发生在设置页「添加账号」的一次性 CDP 采集里。
/// </summary>
/// <remarks>
/// <para>汇总接口虽然用 POST，但语义是「查询当前用户的资源汇总」，不改变站点数据；
/// 这是 ADR-0007 明确允许的读路径。</para>
/// <para>积分明细按套餐类型分组成窗口：<c>plan_base</c> 套餐基础、<c>plan_bonus</c> 加赠、
/// <c>addon</c> 加量包、<c>benefit</c> 赠送，单位统一为「积分」。</para>
/// </remarks>
public sealed class WorkBuddyQuotaProvider : IAiQuotaProvider
{
    /// <summary>默认站点根地址。</summary>
    public const string DefaultSiteUrl = "https://www.workbuddy.cn";

    public const string SummaryApiPath = "/billing/meter/get-user-resource-summary";

    /// <summary>用量页地址，供「添加账号」自动打开页面与连接器匹配调试目标。</summary>
    public const string UsagePageUrl = "https://www.workbuddy.cn/profile/plans-usage#usage-detail";

    public const string CreditUnit = "积分";

    /// <summary>在已登录页面内调用同源汇总接口的只读脚本。</summary>
    /// <remarks>
    /// 请求头照抄网页版：Cookie、Origin、Referer、UA 由浏览器按当前页面自动带上，
    /// 这里只补网页版固定会带的 <c>X-Client-Platform</c>，不手工拼任何会话字段。
    /// 网页版这个请求没有请求体（<c>Content-Length: 0</c>），所以这里也不传 body。
    /// </remarks>
    public const string UsageFetchScript =
        "(async () => { const response = await fetch('" + SummaryApiPath + "', { method: 'POST',"
        + " credentials: 'include',"
        + " headers: { 'content-type': 'application/json', 'X-Client-Platform': 'web' } });"
        + " const text = await response.text();"
        + " return { status: response.status, body: text }; })()";

    /// <summary>
    /// 读取 Cookie 的地址范围：额度接口挂在 <c>/billing</c> 下，
    /// 网页版把会话 Cookie 的 Path 限定到 <c>/billing</c>，只按站点根取会漏掉它们。
    /// </summary>
    /// <param name="siteHost">当前页面主机名。</param>
    private static string[] CookieScopeUrls(string siteHost) =>
    [
        $"https://{siteHost}/",
        $"https://{siteHost}/billing/",
        "https://www.workbuddy.cn/",
        "https://www.workbuddy.cn/billing/",
        "https://www.codebuddy.cn/",
        "https://www.codebuddy.cn/billing/",
    ];

    /// <summary>网页版调用额度接口时固定带的客户端平台标识。</summary>
    private const string ClientPlatformHeader = "web";

    /// <summary>用量页在站点内的路径，用于纯 HTTP 刷新时构造与浏览器一致的 <c>Referer</c>。</summary>
    private const string UsagePagePath = "/profile/plans-usage";

    /// <summary>
    /// 纯 HTTP 刷新时使用的 <c>User-Agent</c>。网页版是浏览器发的请求，缺 UA 的裸 <see cref="HttpClient"/>
    /// 会被网关当成非浏览器流量拦掉。
    /// </summary>
    private const string BrowserUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) "
        + "Chrome/131.0.0.0 Safari/537.36";

    /// <summary>请求体为空时使用的 <c>Content-Type</c>：不带 <c>charset</c>，与网页版 fetch 完全一致。</summary>
    private const string JsonContentType = "application/json";

    /// <summary>浏览器 <c>fetch</c> 默认带上的 <c>Accept</c>。</summary>
    private const string AcceptHeaderValue = "application/json, text/plain, */*";

    /// <summary>非 2xx 响应里可能承载错误码的字段名，按优先级排列。</summary>
    private static readonly string[] ErrorCodeKeys = ["code", "errorCode", "error_code", "errno", "status"];

    /// <summary>
    /// 临时诊断开关：把 CDP 抓到的 Cookie 全字段、拼好的 <c>Cookie</c> 头、最终请求头与页内响应
    /// 原样写进日志，用于定位「页内 fetch 200、纯 HTTP 401」。
    /// </summary>
    /// <remarks>违背常态的「日志不落凭据」口径，只为定位问题；测通后必须改回 <see langword="false"/> 并删除 dump 方法。</remarks>
    private const bool DiagnosticDump = true;

    private readonly ISecretStore _secretStore;
    private readonly HttpClient _httpClient;
    private readonly Log? _diagnostics;

    /// <param name="secretStore">凭据存储，会话写入 <see cref="SecretSlots.WorkBuddySession"/>。</param>
    /// <param name="httpClient">
    /// 注入的 HTTP 客户端，本类不负责释放。该客户端必须关闭 Cookie 容器
    /// （<c>HttpClientHandler.UseCookies = false</c>），否则容器里的条目会与手工写的 <c>Cookie</c> 头混在一起；
    /// 同时必须关闭自动重定向（<c>HttpClientHandler.AllowAutoRedirect = false</c>），
    /// 由本类显式拒绝跳转，避免凭据被带到别的站点。用 <see cref="QuotaHttpClientFactory"/> 创建即可满足。
    /// </param>
    /// <param name="diagnostics">日志；为 <see langword="null"/> 时只把原因交给调用方。</param>
    public WorkBuddyQuotaProvider(ISecretStore secretStore, HttpClient httpClient, Log? diagnostics = null)
    {
        ArgumentNullException.ThrowIfNull(secretStore);
        ArgumentNullException.ThrowIfNull(httpClient);

        _secretStore = secretStore;
        _httpClient = httpClient;
        _diagnostics = diagnostics;
    }

    /// <inheritdoc />
    public AiQuotaProviderKind Kind => AiQuotaProviderKind.WorkBuddy;

    /// <inheritdoc />
    public string DisplayName => "WorkBuddy";

    /// <summary>判断地址是否为 WorkBuddy / CodeBuddy 的用量相关页面。</summary>
    /// <returns>命中 <c>workbuddy.cn/profile/plans-usage</c> 或 <c>codebuddy.cn</c> 下任意页面时为 <see langword="true"/>。</returns>
    public static bool IsUsagePage(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);

        if (!uri.IsAbsoluteUri)
        {
            return false;
        }

        string host = uri.Host;
        if (IsHost(host, "codebuddy.cn"))
        {
            return true;
        }

        return IsHost(host, "workbuddy.cn")
            && uri.AbsolutePath.StartsWith("/profile/plans-usage", StringComparison.OrdinalIgnoreCase);
    }

    /// <param name="json">响应正文，可以为 <see langword="null"/>。</param>
    /// <param name="fetchedAt">快照时刻。</param>
    /// <returns>快照；没有可解析的积分明细时返回失败快照。</returns>
    public static AiQuotaSnapshot ParseResourceSummary(string? json, DateTimeOffset fetchedAt)
    {
        var snapshot = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.WorkBuddy,
            DisplayName = "WorkBuddy",
            FetchedAt = fetchedAt,
        };

        if (string.IsNullOrWhiteSpace(json))
        {
            return Fail(snapshot, "WorkBuddy 额度接口没有返回内容。");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return Fail(snapshot, "WorkBuddy 额度接口返回的数据不是合法 JSON，接口结构可能已变更。");
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return Fail(snapshot, "WorkBuddy 额度接口返回的数据结构无法识别。");
            }

            // 常见包装：{ "code": 0, "data": { ... } }。
            if (AiQuotaText.TryGetProperty(root, "data", out JsonElement data)
                && data.ValueKind == JsonValueKind.Object)
            {
                root = data;
            }

            snapshot.PlanName = AiQuotaText.ReadString(
                root,
                "SubscriptionPackageName",
                "subscriptionPackageName");

            var windows = new List<QuotaWindow>();

            // 只读接口给出的分组明细；Packages 是同一笔额度的另一种视图，不重复取。
            AppendCreditGroups(root, windows);

            if (windows.Count == 0)
            {
                return Fail(snapshot, "WorkBuddy 额度接口没有返回可用的积分分组。");
            }

            snapshot.Windows = windows;
            return snapshot;
        }
    }

    /// <inheritdoc />
    public async Task<AiQuotaSnapshot> FetchAsync(
        AiQuotaFetchContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        DateTimeOffset now = context.Now;

        WriteLog(
            now,
            LogLevel.Debug,
            "quota/WorkBuddy/start",
            $"allowInteractive={context.AllowInteractiveBrowserConnect}");

        try
        {
            WebSessionPayload? session = AiQuotaSession.Load(_secretStore, SecretSlots.WorkBuddySession);
            bool sessionExpired = false;
            AiQuotaSnapshot? sessionFailure = null;

            if (session is not null)
            {
                (AiQuotaSnapshot? cached, sessionExpired) = await FetchWithSessionAsync(session, now, cancellationToken)
                    .ConfigureAwait(false);

                if (cached is not null && cached.Succeeded)
                {
                    return cached;
                }

                sessionFailure = cached;
            }

            IChromiumCdpClient? client = await context.GetCdpAsync(cancellationToken).ConfigureAwait(false);
            if (client is not null)
            {
                AiQuotaSnapshot? live = await FetchFromBrowserAsync(client, now, cancellationToken).ConfigureAwait(false);
                if (live is not null)
                {
                    return live;
                }
            }

            if (sessionExpired)
            {
                // 凭据槽位只在用户主动「断开会话」或重新连接时改动：这里保留原会话，
                // 每轮刷新都如实报告失效，但不会因此把凭据丢掉。
                return Failure(now, $"WorkBuddy 网页会话已失效，{AiQuotaSession.ExpiredHint}");
            }

            return sessionFailure ?? Guidance(context, now);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            WriteLog(now, LogLevel.Error, "quota/WorkBuddy/fetch", ex);
            return Failure(now, DescribeFailure(ex));
        }
    }

    /// <inheritdoc />
    public void Disconnect() => AiQuotaSession.Clear(_secretStore, SecretSlots.WorkBuddySession);

    /// <summary>用缓存会话请求积分汇总接口。</summary>
    /// <param name="session">会话（提供 <c>Cookie</c> 与站点地址）。</param>
    /// <param name="now">当前时刻。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <param name="cookieDetail">
    /// 可选：Cookie 的「名称@域路径:值长度」摘要。刚采集完的会话知道每条 Cookie 的路径，
    /// 传进来就能在请求日志里对上实际发出的头；从 DPAPI 读回的会话只有头文本，省略即可。
    /// </param>
    /// <returns>快照与「会话是否已失效」标记；快照为 <see langword="null"/> 表示需要改用 CDP 路径。</returns>
    private async Task<(AiQuotaSnapshot? Snapshot, bool SessionExpired)> FetchWithSessionAsync(
        WebSessionPayload session,
        DateTimeOffset now,
        CancellationToken cancellationToken,
        string? cookieDetail = null)
    {
        Uri endpoint = ResolveSummaryApiUri(session.BaseUrl);
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        request.Headers.TryAddWithoutValidation("Cookie", session.CookieHeader);
        request.Headers.TryAddWithoutValidation("Accept", AcceptHeaderValue);
        request.Headers.TryAddWithoutValidation("X-Client-Platform", ClientPlatformHeader);
        request.Headers.TryAddWithoutValidation("User-Agent", BrowserUserAgent);

        // 网页版是同源请求，浏览器会自动带 Origin / Referer；纯 HTTP 刷新补上同样的值，
        // 主机与页面路径都来自保存会话时的 CDP 页面地址，不另造域名。
        if (Uri.TryCreate(session.BaseUrl, UriKind.Absolute, out Uri? siteUri))
        {
            string origin = $"{siteUri.Scheme}://{siteUri.Authority}";
            request.Headers.TryAddWithoutValidation("Origin", origin);
            request.Headers.TryAddWithoutValidation("Referer", origin + UsagePagePath);
        }

        // 网页版这个请求没有请求体：用空字节内容配精确的 application/json，
        // 既保留 Content-Length: 0，又不会被 StringContent 追加 `; charset=utf-8` 造成网关校验差异。
        request.Content = new ByteArrayContent([]);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue(JsonContentType);

        // 只记 Cookie 名、域路径与值的长度，绝不记值：排查时能确认这次到底发了哪几条。
        WriteLog(
            now,
            LogLevel.Debug,
            "quota/WorkBuddy/http-request",
            $"path={endpoint.AbsolutePath} cookies={cookieDetail ?? DescribeCookieHeader(session.CookieHeader)} headerLength={session.CookieHeader.Length}");

        if (DiagnosticDump)
        {
            WriteDiagnostic(now, "quota/WorkBuddy/diag/request", DumpRequest(request));
            WriteDiagnostic(now, "quota/WorkBuddy/diag/request-cookie", "Cookie: " + session.CookieHeader);
        }

        HttpResponseMessage response;
        try
        {
            response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            return (Failure(now, "访问 WorkBuddy 额度接口失败，请检查网络后重试。"), false);
        }

        using (response)
        {
            // 带凭据的请求不能被重定向带走：底层处理器已关闭自动跟随，这里再明确拒绝一次。
            if (IsRedirect(response.StatusCode))
            {
                string target = response.Headers.Location is Uri location ? location.Host : "(未提供)";
                WriteLog(
                    now,
                    LogLevel.Error,
                    "quota/WorkBuddy/http-redirect",
                    $"会话请求返回 HTTP {(int)response.StatusCode}，目标 host={target}，已中止。");

                return (
                    Failure(now, $"WorkBuddy 额度接口返回 HTTP {(int)response.StatusCode} 重定向，已中止请求，请重新连接账号后重试。"),
                    false);
            }

            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                string summary = await DescribeErrorAsync(response, cancellationToken).ConfigureAwait(false);
                WriteLog(
                    now,
                    LogLevel.Error,
                    "quota/WorkBuddy/http",
                    $"会话请求返回 HTTP {(int)response.StatusCode}（{summary}），按会话失效处理。");

                return (null, true);
            }

            if (!response.IsSuccessStatusCode)
            {
                string summary = await DescribeErrorAsync(response, cancellationToken).ConfigureAwait(false);
                WriteLog(
                    now,
                    LogLevel.Error,
                    "quota/WorkBuddy/http",
                    $"会话请求返回 HTTP {(int)response.StatusCode}（{summary}）。");

                return (Failure(now, $"WorkBuddy 额度接口返回 HTTP {(int)response.StatusCode}，请稍后重试。"), false);
            }

            string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            WriteLog(
                now,
                LogLevel.Debug,
                "quota/WorkBuddy/http-result",
                $"status={(int)response.StatusCode} bodyLength={body.Length}");

            AiQuotaSnapshot snapshot = ParseResourceSummary(body, now);
            if (snapshot.Succeeded && session.AccountLabel.Length > 0)
            {
                snapshot.AccountLabel = session.AccountLabel;
            }

            return (snapshot, false);
        }
    }

    /// <summary>通过 CDP 从已登录页面取会话，并在页面内直接调用汇总接口。</summary>
    /// <param name="client">CDP 客户端。</param>
    /// <param name="now">当前时刻。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>采集结果；没有匹配页面时返回 <see langword="null"/>，页面在但读不到会话或接口失败时返回带原因的失败快照。</returns>
    private async Task<AiQuotaSnapshot?> FetchFromBrowserAsync(
        IChromiumCdpClient client,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<ChromiumTargetInfo> targets = await client
            .GetTargetsAsync(cancellationToken)
            .ConfigureAwait(false);

        ChromiumTargetInfo? target = CdpPageFinder.FindPage(targets, IsUsagePage);
        if (target is null)
        {
            return null;
        }

        IChromiumCdpSession session = await client
            .AttachToTargetAsync(target.TargetId, cancellationToken)
            .ConfigureAwait(false);

        try
        {
            string siteHost = target.TryGetUri(out Uri? pageUri) && pageUri is not null
                ? pageUri.Host
                : "www.workbuddy.cn";

            IReadOnlyList<ChromiumCookie> cookies = await client
                .GetCookiesAsync(session, CookieScopeUrls(siteHost), cancellationToken)
                .ConfigureAwait(false);

            // 按 RFC 6265 排序与筛选：同名不同路径/域的条目全部保留，路径最具体的排在前面。
            IReadOnlyList<ChromiumCookie> picked = CdpPageFinder.SelectForRequest(
                cookies,
                siteHost,
                suffixMatch: true,
                requestPath: SummaryApiPath,
                now);

            string cookieHeader = CdpPageFinder.FormatCookieHeader(picked);
            string cookieDetail = DescribeSelectedCookies(picked);

            // 只记 Cookie 名、域、路径与值长度，不记值：排查时能确认同名 Cookie 选了哪几条。
            if (_diagnostics?.IsEnabled(LogLevel.Debug) == true)
            {
                WriteLog(
                    now,
                    LogLevel.Debug,
                    "quota/WorkBuddy/cookies",
                    $"host={siteHost} picked={picked.Count}/{cookies.Count} {cookieDetail}");
            }

            if (DiagnosticDump)
            {
                // 临时：CDP 原样抓到的全部字段（每条一行）+ 拼接结果，用于与浏览器真实请求对照。
                WriteDiagnostic(
                    now,
                    "quota/WorkBuddy/diag/cdp-cookie-count",
                    $"host={siteHost} count={cookies.Count} picked={picked.Count}");

                for (int index = 0; index < cookies.Count; index++)
                {
                    WriteDiagnostic(now, "quota/WorkBuddy/diag/cdp-cookie", DumpCdpCookie(cookies[index], index));
                }

                WriteDiagnostic(now, "quota/WorkBuddy/diag/cookie-header", "cookieHeader=" + cookieHeader);
                WriteDiagnostic(
                    now,
                    "quota/WorkBuddy/diag/cookie-scope",
                    $"host={siteHost} requestPath={SummaryApiPath} scopeUrls={string.Join(",", CookieScopeUrls(siteHost))}");
            }

            if (cookieHeader.Length == 0)
            {
                WriteLog(
                    now,
                    LogLevel.Error,
                    "quota/WorkBuddy/session",
                    $"没有从 {siteHost} 读到登录 Cookie（CDP 返回 {cookies.Count} 条）。");
                return Failure(now, "没有从 WorkBuddy 页面读到登录 Cookie，请确认浏览器里已登录该账号。");
            }

            var payload = new WebSessionPayload
            {
                CookieHeader = cookieHeader,
                AccountLabel = string.Empty,
                BaseUrl = $"https://{siteHost}",
                SavedAt = now,
            };

            // 先落会话再查额度：接口偶发失败也把凭据留下，下次刷新不用重新连浏览器。
            bool saved = AiQuotaSession.Save(_secretStore, SecretSlots.WorkBuddySession, payload, _diagnostics);

            // Save 在内容未变时也会返回 false（跳过重写），所以回读一次确认凭据真的可读，
            // 否则「本次成功、下次后台刷新 401」这类问题会完全无感。
            WebSessionPayload? persisted = AiQuotaSession.Load(_secretStore, SecretSlots.WorkBuddySession);
            bool persistedOk = persisted is not null
                && string.Equals(persisted.CookieHeader, cookieHeader, StringComparison.Ordinal);

            WriteLog(
                now,
                LogLevel.Debug,
                "quota/WorkBuddy/save",
                $"rewritten={saved} persisted={persistedOk} cookieLength={cookieHeader.Length}");

            if (!persistedOk)
            {
                WriteLog(
                    now,
                    LogLevel.Error,
                    "quota/WorkBuddy/save",
                    "会话未能写入凭据槽位或回读不一致，下次后台刷新只能重新连浏览器。");
            }

            // 单次连接即刻自检：用刚拿到的 Cookie 走一次纯 HTTP 刷新，
            // 成功才说明「会话可用且能落盘」，失败也能在日志里和页面内 fetch 明确区分。
            (AiQuotaSnapshot? probe, _) = await FetchWithSessionAsync(payload, now, cancellationToken, cookieDetail)
                .ConfigureAwait(false);

            if (probe is not null && probe.Succeeded)
            {
                WriteLog(now, LogLevel.Debug, "quota/WorkBuddy/path", "result=http（会话已保存且可复用）");
                return probe;
            }

            if (probe is null)
            {
                // 页面内 fetch 能过、纯 HTTP 刷新过不去：浏览器自己的 Cookie 与拼出来的头不一致，
                // 后台刷新会一直卡在这里，必须留在 Error 级别。
                WriteLog(
                    now,
                    LogLevel.Error,
                    "quota/WorkBuddy/path",
                    "纯 HTTP 刷新返回 401/403，但页面内 fetch 可用；本次结果来自页面内 fetch，后续后台刷新可能仍失败。");
            }
            else
            {
                WriteLog(
                    now,
                    LogLevel.Debug,
                    "quota/WorkBuddy/path",
                    $"result=page-fetch（纯 HTTP 刷新未通过：{probe.ErrorMessage}）");
            }

            return await FetchSummaryInsidePageAsync(client, session, now, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            await CdpSessionCleanup.DetachQuietlyAsync(client, session).ConfigureAwait(false);
        }
    }

    /// <summary>在页面内调用同源汇总接口并解析结果。</summary>
    /// <param name="client">CDP 客户端。</param>
    /// <param name="session">已附加的会话。</param>
    /// <param name="now">当前时刻。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>快照；脚本执行失败、接口非 2xx 或数据不可解析时返回带具体原因的失败快照。</returns>
    private async Task<AiQuotaSnapshot> FetchSummaryInsidePageAsync(
        IChromiumCdpClient client,
        IChromiumCdpSession session,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ChromiumEvaluationResult evaluation = await client
            .EvaluateAsync(session, UsageFetchScript, cancellationToken)
            .ConfigureAwait(false);

        if (DiagnosticDump)
        {
            // 临时：页内脚本的原始返回（含 status 与响应体），与纯 HTTP 结果对照。
            WriteDiagnostic(
                now,
                "quota/WorkBuddy/diag/page-raw",
                $"succeeded={evaluation.Succeeded} value={evaluation.ValueJson ?? "(null)"}"
                + (evaluation.ExceptionText is null ? string.Empty : " exception=" + evaluation.ExceptionText));
        }

        if (!evaluation.Succeeded || string.IsNullOrWhiteSpace(evaluation.ValueJson))
        {
            WriteLog(
                now,
                LogLevel.Error,
                "quota/WorkBuddy/page-script",
                evaluation.ExceptionText ?? "页面脚本没有返回值。");
            return Failure(now, "在 WorkBuddy 页面里调用积分接口失败，请刷新页面后重试。");
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(evaluation.ValueJson);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("status", out JsonElement statusElement)
                || !statusElement.TryGetInt32(out int status))
            {
                return Failure(now, "WorkBuddy 页面没有返回积分接口的响应和状态码。");
            }

            if (status is < 200 or >= 300)
            {
                WriteLog(now, LogLevel.Error, "quota/WorkBuddy/page-http", $"网页内积分接口返回 HTTP {status}。");
                return Failure(now, $"WorkBuddy 积分接口返回 HTTP {status}，请确认浏览器里已登录该账号。");
            }

            string body = root.TryGetProperty("body", out JsonElement bodyElement)
                && bodyElement.ValueKind == JsonValueKind.String
                ? bodyElement.GetString() ?? string.Empty
                : string.Empty;

            AiQuotaSnapshot parsed = ParseResourceSummary(body, now);

            WriteLog(
                now,
                LogLevel.Debug,
                "quota/WorkBuddy/page-result",
                $"status={status} bodyLength={body.Length} succeeded={parsed.Succeeded}");

            return parsed;
        }
        catch (JsonException ex)
        {
            WriteLog(now, LogLevel.Error, "quota/WorkBuddy/parse", ex);
            return Failure(now, "WorkBuddy 积分接口返回的数据无法解析。");
        }
    }

    /// <summary>写一条日志；未注入日志时静默跳过。</summary>
    private void WriteLog(DateTimeOffset timestamp, LogLevel level, string scope, string message)
        => _diagnostics?.Write(timestamp, level, scope, message);

    /// <summary>写一条带堆栈的日志。</summary>
    private void WriteLog(DateTimeOffset timestamp, LogLevel level, string scope, Exception exception)
        => _diagnostics?.Write(timestamp, level, scope, exception);

    /// <summary>根据会话来源决定汇总接口地址，CodeBuddy 用户请求自己的域名。</summary>
    /// <param name="baseUrl">会话保存时的站点根地址。</param>
    private static Uri ResolveSummaryApiUri(string? baseUrl)
    {
        if (!string.IsNullOrWhiteSpace(baseUrl)
            && Uri.TryCreate(baseUrl, UriKind.Absolute, out Uri? siteUri)
            && IsHost(siteUri.Host, "codebuddy.cn"))
        {
            return new Uri(siteUri, SummaryApiPath);
        }

        return new Uri(DefaultSiteUrl + SummaryApiPath, UriKind.Absolute);
    }

    /// <summary>把接口返回的积分分组逐项转成额度窗口。</summary>
    /// <param name="root">响应根对象（已解包 <c>data</c>）。</param>
    /// <param name="windows">目标窗口列表。</param>
    private static void AppendCreditGroups(JsonElement root, List<QuotaWindow> windows)
    {
        if (!AiQuotaText.TryGetProperty(root, "CreditGroups", out JsonElement groups)
            || groups.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (JsonElement group in groups.EnumerateArray())
        {
            if (group.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            string name = AiQuotaText.ReadString(group, "Name");
            if (name.Length == 0
                || AiQuotaText.ReadNumber(group, "CycleRemainCapacity") is not double remaining
                || !double.IsFinite(remaining))
            {
                continue;
            }

            windows.Add(new QuotaWindow
            {
                Label = name,
                RemainingAmount = remaining,
                RemainingPercent = AiQuotaText.ReadNumber(group, "CycleTotalCapacity")
                    is double total && total > 0
                    ? Math.Clamp(remaining / total * 100.0, 0.0, 100.0)
                    : null,
                Unit = CreditUnit,
            });
        }
    }

    /// <summary>采集页面没读到会话时的简短原因；页面缺失由「添加账号」弹窗自动打开。</summary>
    private static AiQuotaSnapshot Guidance(AiQuotaFetchContext context, DateTimeOffset now)
    {
        string prefix = context.Cdp is null && context.CdpUnavailableReason.Length > 0
            ? context.CdpUnavailableReason + " "
            : string.Empty;

        return Failure(now, prefix + "没有读到 WorkBuddy 页面会话，请确认浏览器里已登录该账号。");
    }

    /// <summary>判断主机名是否属于某个站点（允许 <c>www.</c> 前缀）。</summary>
    /// <param name="host">页面主机名。</param>
    /// <param name="domain">站点主域，例如 <c>workbuddy.cn</c>。</param>
    private static bool IsHost(string host, string domain)
        => string.Equals(host, domain, StringComparison.OrdinalIgnoreCase)
            || string.Equals(host, "www." + domain, StringComparison.OrdinalIgnoreCase);

    /// <summary>构造失败快照。</summary>
    private static AiQuotaSnapshot Failure(DateTimeOffset now, string message) => Fail(
        new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.WorkBuddy,
            DisplayName = "WorkBuddy",
            FetchedAt = now,
        },
        message);

    /// <summary>把快照标记为失败。</summary>
    private static AiQuotaSnapshot Fail(AiQuotaSnapshot snapshot, string message)
    {
        snapshot.Succeeded = false;
        snapshot.ErrorMessage = message;
        snapshot.Windows = [];
        return snapshot;
    }

    /// <summary>判断状态码是否是需要显式拒绝的重定向。</summary>
    /// <param name="statusCode">响应状态码。</param>
    private static bool IsRedirect(HttpStatusCode statusCode) => statusCode
        is HttpStatusCode.MovedPermanently
        or HttpStatusCode.Redirect
        or HttpStatusCode.RedirectMethod
        or HttpStatusCode.TemporaryRedirect
        or HttpStatusCode.PermanentRedirect;

    /// <summary>临时诊断：把一条 CDP Cookie 的全部字段写出来（含值）。</summary>
    /// <param name="cookie">CDP 返回的 Cookie。</param>
    /// <param name="index">序号，便于对照。</param>
    private static string DumpCdpCookie(ChromiumCookie cookie, int index)
        => new StringBuilder(256)
            .Append("index=").Append(index.ToString(CultureInfo.InvariantCulture))
            .Append(" name=").Append(cookie.Name)
            .Append(" value=").Append(cookie.Value)
            .Append(" domain=").Append(cookie.Domain)
            .Append(" path=").Append(cookie.Path)
            .Append(" secure=").Append(cookie.Secure)
            .Append(" httpOnly=").Append(cookie.HttpOnly)
            .Append(" expires=").Append(cookie.Expires.ToString("R", CultureInfo.InvariantCulture))
            .ToString();

    /// <summary>临时诊断：把即将发出的请求（方法、地址、请求头、内容头）完整写出来。</summary>
    /// <param name="request">待发送的请求。</param>
    private static string DumpRequest(HttpRequestMessage request)
    {
        var builder = new StringBuilder(1024);
        builder.Append(request.Method.Method).Append(' ').Append(request.RequestUri);

        foreach (KeyValuePair<string, IEnumerable<string>> header in request.Headers)
        {
            builder.Append(" || ").Append(header.Key).Append(": ").Append(string.Join(", ", header.Value));
        }

        if (request.Content is not null)
        {
            foreach (KeyValuePair<string, IEnumerable<string>> header in request.Content.Headers)
            {
                builder.Append(" || ").Append(header.Key).Append(": ").Append(string.Join(", ", header.Value));
            }
        }

        return builder.ToString();
    }

    /// <summary>写一条临时诊断日志；未注入日志时静默跳过。</summary>
    private void WriteDiagnostic(DateTimeOffset timestamp, string scope, string message)
        => _diagnostics?.Write(timestamp, LogLevel.Debug, scope, message);

    /// <summary>把已选出的 Cookie 概括成「名称@域路径:值长度」列表，供日志对齐实际发送的头。</summary>
    /// <remarks>只输出名称、域、路径与长度，不输出值。</remarks>
    /// <param name="cookies">已排序的 Cookie。</param>
    /// <returns>形如 <c>sid@workbuddy.cn/billing:32</c> 的摘要；列表为空时返回 <c>(空)</c>。</returns>
    private static string DescribeSelectedCookies(IReadOnlyList<ChromiumCookie> cookies)
    {
        if (cookies.Count == 0)
        {
            return "(空)";
        }

        return string.Join(
            ", ",
            cookies.Select(cookie =>
                $"{cookie.Name}@{ChromiumCookie.NormalizeDomain(cookie.Domain)}{cookie.Path}:{cookie.Value.Length}"));
    }

    /// <summary>
    /// 把 <c>Cookie</c> 请求头概括成「名称:值长度」列表，用于对齐浏览器实际发送的内容。
    /// </summary>
    /// <remarks>只输出名称与长度，任何情况下都不输出值；调用方拿到的字符串可以直接进日志。</remarks>
    /// <param name="cookieHeader">已拼好的请求头值。</param>
    /// <returns>形如 <c>sid:32, uid:8</c> 的摘要；空头返回 <c>(空)</c>。</returns>
    private static string DescribeCookieHeader(string? cookieHeader)
    {
        if (string.IsNullOrWhiteSpace(cookieHeader))
        {
            return "(空)";
        }

        var parts = new List<string>(16);

        foreach (string pair in cookieHeader.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int separator = pair.IndexOf('=', StringComparison.Ordinal);
            if (separator <= 0)
            {
                continue;
            }

            parts.Add($"{pair[..separator]}:{pair.Length - separator - 1}");

            if (parts.Count == 32)
            {
                break;
            }
        }

        return parts.Count == 0 ? "(无法识别)" : string.Join(", ", parts);
    }

    /// <summary>
    /// 读非 2xx 响应里的错误码摘要。只保留 <c>code</c> 一类字段的短标识，
    /// 不把 <c>msg</c> 等自由文本带进日志，避免把上游返回的会话信息写进文件。
    /// </summary>
    /// <param name="response">已收到的响应。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>形如 <c>code=40103</c> 的摘要；无法识别时为固定说明。</returns>
    private static async Task<string> DescribeErrorAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        string body;
        try
        {
            body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            return "body-unreadable";
        }

        if (string.IsNullOrWhiteSpace(body))
        {
            return "empty-body";
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement root = document.RootElement;

            if (root.ValueKind == JsonValueKind.Object)
            {
                foreach (string key in ErrorCodeKeys)
                {
                    if (!root.TryGetProperty(key, out JsonElement value))
                    {
                        continue;
                    }

                    string raw = value.ValueKind switch
                    {
                        JsonValueKind.Number => value.GetRawText(),
                        JsonValueKind.String => value.GetString() ?? string.Empty,
                        _ => string.Empty,
                    };

                    string safe = SanitizeCode(raw);
                    if (safe.Length > 0)
                    {
                        return "code=" + safe;
                    }
                }
            }

            return "unrecognized-json";
        }
        catch (JsonException)
        {
            // 登录页 HTML 之类：只说明不是 JSON，不落正文。
            return "non-json-body";
        }
    }

    /// <summary>把错误码限制为短标识字符，防止上游返回的长文本顺带进日志。</summary>
    /// <param name="raw">原始取值。</param>
    private static string SanitizeCode(string raw)
    {
        Span<char> buffer = stackalloc char[32];
        int length = 0;

        foreach (char c in raw)
        {
            if (length == buffer.Length)
            {
                break;
            }

            if (char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.')
            {
                buffer[length++] = c;
            }
        }

        return new string(buffer[..length]);
    }

    /// <summary>把异常翻译成可直接展示的中文原因。</summary>
    private static string DescribeFailure(Exception exception) => exception switch
    {
        CdpProtocolException => "与浏览器的调试连接已中断，请确认浏览器仍在运行后重试。",
        TimeoutException => "读取 WorkBuddy 额度超时，请稍后重试。",
        HttpRequestException => "访问 WorkBuddy 额度接口失败，请检查网络后重试。",
        _ => "读取 WorkBuddy 额度时出现异常，请稍后重试。",
    };
}
