using System.Net;
using System.Text;
using System.Text.Json;
using Pawland.Core.AiQuota.Cdp;
using Pawland.Core.Capsules;
using Pawland.Core.Security;

namespace Pawland.Core.AiQuota.Providers;

/// <summary>Gemini 会话在本次解析后的处置结论（ADR-0007 变更记录）。</summary>
public enum GeminiSessionState
{
    /// <summary>会话可用，额度已解析或只是本次数据为空。</summary>
    Valid = 0,

    /// <summary>会话已失效（401/403、登录页 HTML 或 GraphQL 状态码 16），需要在设置页重新连接；凭据槽位不动。</summary>
    Expired = 1,

    /// <summary>账号没有访问用量接口的权限（GraphQL 状态码 7），会话本身不删。</summary>
    Forbidden = 2,

    /// <summary>被限流（HTTP 429），稍后重试即可。</summary>
    RateLimited = 3,

    /// <summary>其他无法归类的失败（网络、结构变更等）。</summary>
    Unknown = 4,
}

/// <summary>Gemini GraphQL 响应的一次解析结果：快照与需要上游处理的会话状态。</summary>
/// <param name="Snapshot">本次解析出的快照。</param>
/// <param name="State">会话状态，<see cref="GeminiSessionState.Expired"/> 表示需要在设置页重新连接，凭据槽位不动。</param>
public readonly record struct GeminiGraphQlResult(AiQuotaSnapshot Snapshot, GeminiSessionState State);

/// <summary>
/// Gemini Web 额度源（ADR-0007 变更记录）。改为「一次 CDP 取会话 + 后续纯 HTTP GraphQL 静默刷新」：
/// 用户显式连接时从已打开的 <c>gemini.google.com/usage</c> 读取邮箱与限定域 Cookie 存进 DPAPI，
/// 之后定时刷新只用这份会话请求 <c>GEMINI_WEB_GRAPHQL</c> 的 <c>executeQuery</c>，不再需要浏览器常开。
/// </summary>
/// <remarks>
/// <para>接口方案参考 <c>xiaotang-daozai</c>（MIT）的 Gemini Web GraphQL 用法，出处见
/// <c>THIRD_PARTY_NOTICES.md</c>；本仓库只复用「接口地址 + 查询签名 + 字段路径」这类协议事实，
/// 不含对方的源码。</para>
/// <para>解析全部是静态纯函数：前缀剥离、双窗口换算、错误码分类都能用脱敏样本离线单测。</para>
/// <para>Cookie 只随同源请求发送：请求地址固定为 <c>gemini.google.com</c> 上的 executeQuery，
/// 重定向只允许落到同一个地址（最多 3 跳），其他任何目标一律中止，避免凭据被带到第三方域名。</para>
/// </remarks>
public sealed class GeminiWebQuotaProvider : IAiQuotaProvider
{
    /// <summary>用量页地址，也是取会话时的页面匹配依据与 <c>Referer</c>。</summary>
    public const string UsagePageUrl = "https://gemini.google.com/usage";

    /// <summary>GraphQL 接口的固定路径。</summary>
    public const string GraphQlApiPath = "/_/BardChatUi/graphql/schemas/GEMINI_WEB_GRAPHQL/executeQuery";

    /// <summary>GraphQL 查询签名，取自 <c>xiaotang-daozai</c> 记录的公开查询串。</summary>
    public const string QuerySignature = "2/oee4e7iJB+YlSRDtGuxpv36rfWVddgii370z2JvCuVM=";

    /// <summary>GraphQL 查询变量，只要用量横幅这一个入口。</summary>
    public const string QueryVariables =
        """{"g1Request":{"entrypoints":["GEMINI_USAGE_SETTINGS_UPGRADE_BANNER"]},"workspaceRequest":{"recommendationsForSurfaceRequests":[]}}""";

    /// <summary>5 小时窗口的额度池标识。</summary>
    public const string FiveHourPool = "GXU_FIVE_HOURLY";

    public const string WeeklyPool = "GXU_WEEKLY";

    /// <summary>5 小时窗口的展示标签。</summary>
    public const string FiveHourLabel = "5 小时";

    public const string WeeklyLabel = "本周";

    /// <summary>允许同源重定向的最大跳数。</summary>
    public const int MaxRedirectHops = 3;

    /// <summary>Google 在 JSON 响应前加的防劫持前缀。</summary>
    private const string AntiHijackPrefix = ")]}'";

    /// <summary>GraphQL 状态码：需要重新登录。</summary>
    private const int StatusCodeUnauthenticated = 16;

    /// <summary>GraphQL 状态码：没有权限。</summary>
    private const int StatusCodePermissionDenied = 7;

    /// <summary>订阅档位 <c>TIER1</c> 对应的套餐名。</summary>
    private const string TierOnePlanName = "AI Pro";

    /// <summary>
    /// 只读读取账号邮箱的脚本：优先取页面上的 <c>mailto:</c> 链接，取不到再在可见文本里找邮箱。
    /// 只读 DOM，不写页面、不导航。
    /// </summary>
    public const string AccountScript =
        """
        (() => {
          const mail = document.querySelector('a[href^="mailto:"]');
          let email = mail ? (mail.getAttribute('href') || '') : '';
          if (email.toLowerCase().indexOf('mailto:') === 0) { email = email.substring(7); }
          if (!email) {
            const match = (document.body ? document.body.innerText : '')
              .match(/[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}/);
            if (match) { email = match[0]; }
          }
          return { email: email };
        })()
        """;

    /// <summary>允许保存 Cookie 的域名（去掉前导点后比较）。</summary>
    private static readonly string[] AllowedCookieDomains = ["google.com", "gemini.google.com"];

    /// <summary>读取 Cookie 时限定的地址范围。</summary>
    private static readonly string[] CookieScopeUrls = ["https://gemini.google.com/"];

    /// <summary>能证明会话已登录的 Cookie 名，命中任意一个即可。</summary>
    private static readonly string[] SessionCookieNames = ["SID", "__Secure-1PSID", "__Secure-3PSID"];

    /// <summary>读取页面 <c>navigator.userAgent</c> 的只读脚本。</summary>
    public const string UserAgentScript = "navigator.userAgent";

    private readonly ISecretStore _secretStore;
    private readonly HttpClient _httpClient;

    /// <param name="secretStore">凭据存储，会话写入 <see cref="SecretSlots.GeminiSession"/>。</param>
    /// <param name="httpClient">
    /// 注入的 HTTP 客户端，本类不负责释放。该客户端必须关闭自动重定向
    /// （<c>HttpClientHandler.AllowAutoRedirect = false</c>），否则携带 Cookie 的请求可能被自动带去其他站点。
    /// </param>
    public GeminiWebQuotaProvider(ISecretStore secretStore, HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(secretStore);
        ArgumentNullException.ThrowIfNull(httpClient);

        _secretStore = secretStore;
        _httpClient = httpClient;
    }

    /// <inheritdoc />
    public AiQuotaProviderKind Kind => AiQuotaProviderKind.GeminiWeb;

    /// <inheritdoc />
    public string DisplayName => "Gemini";

    /// <summary>
    /// 创建不跟随重定向、也不经 <see cref="System.Net.CookieContainer"/> 处理 Cookie 的 HTTP 客户端，
    /// 供所有手工写 <c>Cookie</c> 头的额度来源共用（Gemini、Antigravity、WorkBuddy）。
    /// </summary>
    /// <param name="timeout">出站超时，传 <see langword="null"/> 时用默认 30 秒。</param>
    /// <param name="decorate">可选：在原生处理器外再套一层（例如调试日志），传 <see langword="null"/> 时不套。</param>
    /// <returns>调用方负责释放的客户端。</returns>
    /// <remarks>重定向由 <see cref="IsAllowedGraphQlUri"/> 逐跳校验，不能让底层处理器自动跟随。</remarks>
    public static HttpClient CreateHttpClient(
        TimeSpan? timeout = null,
        Func<HttpMessageHandler, HttpMessageHandler>? decorate = null)
        => QuotaHttpClientFactory.CreateCookieClient(timeout, decorate);

    /// <summary>判断地址是否为 Gemini 用量页（含 <c>/u/&lt;数字&gt;/usage</c> 多账号形态）。</summary>
    /// <returns>命中时为 <see langword="true"/>。</returns>
    public static bool IsUsagePage(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);

        if (!uri.IsAbsoluteUri
            || !string.Equals(uri.Host, "gemini.google.com", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string[] segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);

        return segments.Length switch
        {
            1 => string.Equals(segments[0], "usage", StringComparison.OrdinalIgnoreCase),
            3 => string.Equals(segments[0], "u", StringComparison.OrdinalIgnoreCase)
                && segments[1].Length > 0
                && segments[1].All(char.IsAsciiDigit)
                && string.Equals(segments[2], "usage", StringComparison.OrdinalIgnoreCase),
            _ => false,
        };
    }

    /// <summary>判断 Cookie 域是否属于允许保存的范围。</summary>
    /// <param name="domain">Cookie 域，可带前导点。</param>
    /// <returns>属于 <c>google.com</c> 或 <c>gemini.google.com</c> 时为 <see langword="true"/>。</returns>
    public static bool IsAllowedCookieDomain(string? domain)
    {
        if (string.IsNullOrWhiteSpace(domain))
        {
            return false;
        }

        string normalized = domain.Trim().TrimStart('.');

        foreach (string allowed in AllowedCookieDomains)
        {
            if (string.Equals(normalized, allowed, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>判断 Cookie 集合里是否含登录态 Cookie。</summary>
    /// <param name="cookies">浏览器返回的 Cookie。</param>
    /// <returns>含 <c>SID</c> / <c>__Secure-1PSID</c> / <c>__Secure-3PSID</c> 之一时为 <see langword="true"/>。</returns>
    public static bool HasSessionCookie(IReadOnlyList<ChromiumCookie> cookies)
    {
        ArgumentNullException.ThrowIfNull(cookies);

        foreach (ChromiumCookie cookie in cookies)
        {
            if (cookie is null || string.IsNullOrWhiteSpace(cookie.Name))
            {
                continue;
            }

            foreach (string name in SessionCookieNames)
            {
                if (string.Equals(cookie.Name, name, StringComparison.Ordinal)
                    && !string.IsNullOrEmpty(cookie.Value))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>拼 <c>Cookie</c> 请求头，只保留 Google 域下的条目。</summary>
    /// <param name="cookies">浏览器返回的 Cookie。</param>
    internal static string BuildCookieHeader(IReadOnlyList<ChromiumCookie> cookies)
    {
        ArgumentNullException.ThrowIfNull(cookies);

        var builder = new StringBuilder(256);

        foreach (ChromiumCookie cookie in cookies)
        {
            if (cookie is null
                || string.IsNullOrWhiteSpace(cookie.Name)
                || !IsAllowedCookieDomain(cookie.Domain))
            {
                continue;
            }

            if (builder.Length > 0)
            {
                builder.Append("; ");
            }

            builder.Append(cookie.Name).Append('=').Append(cookie.Value);
        }

        return builder.ToString();
    }

    /// <param name="email">登录邮箱，作为 <c>authuser</c>；为空时不带该参数。</param>
    /// <returns>完整查询地址。</returns>
    public static Uri BuildGraphQlUri(string? email)
    {
        var builder = new StringBuilder(512);
        builder.Append("https://gemini.google.com")
            .Append(GraphQlApiPath)
            .Append("?query_signature=")
            .Append(Uri.EscapeDataString(QuerySignature))
            .Append("&variables=")
            .Append(Uri.EscapeDataString(QueryVariables));

        if (!string.IsNullOrWhiteSpace(email))
        {
            builder.Append("&authuser=").Append(Uri.EscapeDataString(email.Trim()));
        }

        return new Uri(builder.ToString(), UriKind.Absolute);
    }

    /// <summary>判断重定向目标是否仍是同一个额度接口。</summary>
    /// <param name="uri">重定向后的地址。</param>
    /// <returns>同源、https 且路径就是 executeQuery 时为 <see langword="true"/>。</returns>
    public static bool IsAllowedGraphQlUri(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);

        return uri.IsAbsoluteUri
            && string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            && string.Equals(uri.Host, "gemini.google.com", StringComparison.OrdinalIgnoreCase)
            && string.Equals(uri.AbsolutePath.TrimEnd('/'), GraphQlApiPath, StringComparison.Ordinal);
    }

    /// <summary>剥离响应前缀 <c>)]}'</c> 并去掉首尾空白。</summary>
    /// <param name="body">接口响应正文，可以为 <see langword="null"/>。</param>
    /// <returns>可直接交给 JSON 解析器的文本。</returns>
    public static string StripAntiHijackPrefix(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return string.Empty;
        }

        string text = body.TrimStart();

        return text.StartsWith(AntiHijackPrefix, StringComparison.Ordinal)
            ? text[AntiHijackPrefix.Length..].TrimStart()
            : text;
    }

    /// <param name="body">响应正文（可带 <c>)]}'</c> 前缀）。</param>
    /// <param name="statusCode">HTTP 状态码。</param>
    /// <param name="email">会话里保存的登录邮箱，用于生成脱敏账号标识。</param>
    /// <param name="fetchedAt">快照时刻。</param>
    /// <returns>快照与会话状态；状态为 <see cref="GeminiSessionState.Expired"/> 表示需要在设置页重新连接，凭据槽位不动。</returns>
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
                Fail(snapshot, $"Gemini 网页会话已失效，{AiQuotaSession.ExpiredHint}"),
                GeminiSessionState.Expired);
        }

        if (statusCode == HttpStatusCode.TooManyRequests)
        {
            return new(
                Fail(snapshot, "Gemini 额度接口返回 HTTP 429，请求过于频繁，请稍后重试。"),
                GeminiSessionState.RateLimited);
        }

        if (!IsSuccess(statusCode))
        {
            return new(
                Fail(snapshot, $"Gemini 额度接口返回 HTTP {(int)statusCode}，请稍后重试。"),
                GeminiSessionState.Unknown);
        }

        string payload = StripAntiHijackPrefix(body);
        if (payload.Length == 0)
        {
            return new(Fail(snapshot, "Gemini 额度接口没有返回内容，请稍后重试。"), GeminiSessionState.Unknown);
        }

        // 会话失效时 Google 会回登录页 HTML，而不是 JSON。
        if (payload[0] == '<')
        {
            return new(
                Fail(snapshot, $"Gemini 网页会话已失效，{AiQuotaSession.ExpiredHint}"),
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
                Fail(snapshot, "Gemini 额度接口返回的内容无法解析，接口结构可能已变更。"),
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
                            Fail(snapshot, $"Gemini 网页会话已失效，{AiQuotaSession.ExpiredHint}"),
                            GeminiSessionState.Expired);
                    }

                    if (code == StatusCodePermissionDenied)
                    {
                        // 无权限与登录失效不同：会话可以继续用，只是这个账号没有用量接口权限。
                        return new(
                            Fail(snapshot, "当前 Google 账号无权访问 Gemini 用量接口，请确认账号已开通相应套餐。"),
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
                    ? $"（GraphQL 状态码 {failedCode}）"
                    : string.Empty;

                return new(
                    Fail(snapshot, $"Gemini 额度接口没有返回 5 小时或本周额度{hint}，接口结构可能已变更。"),
                    GeminiSessionState.Unknown);
            }

            snapshot.Windows = windows;
            snapshot.PlanName = planName;
            return new(snapshot, GeminiSessionState.Valid);
        }
    }

    /// <inheritdoc />
    public async Task<AiQuotaSnapshot> FetchAsync(
        AiQuotaFetchContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        DateTimeOffset now = context.Now;

        try
        {
            WebSessionPayload? session = AiQuotaSession.Load(_secretStore, SecretSlots.GeminiSession);
            if (session is not null)
            {
                (AiQuotaSnapshot snapshot, bool expired) = await FetchWithSessionAsync(session, now, cancellationToken)
                    .ConfigureAwait(false);

                // 会话失效且此刻是「添加账号」的一次性采集时才再连浏览器；普通刷新直接返回失败。
                if (!expired || !context.AllowInteractiveBrowserConnect)
                {
                    return snapshot;
                }
            }

            if (context.AllowInteractiveBrowserConnect)
            {
                AiQuotaSnapshot? captured = await CaptureSessionAsync(context, now, cancellationToken)
                    .ConfigureAwait(false);

                if (captured is not null)
                {
                    return captured;
                }
            }

            return Guidance(context, now);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Failure(now, DescribeFailure(ex));
        }
    }

    /// <inheritdoc />
    public void Disconnect() => AiQuotaSession.Clear(_secretStore, SecretSlots.GeminiSession);

    /// <summary>用 DPAPI 会话请求 GraphQL 接口。</summary>
    /// <returns>
    /// 快照与「会话是否已失效」标记。失效时只上报状态，不删除凭据槽位：
    /// 会话只由用户主动「断开会话」或重新连接时改动。
    /// </returns>
    private async Task<(AiQuotaSnapshot Snapshot, bool Expired)> FetchWithSessionAsync(
        WebSessionPayload session,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        (string? body, HttpStatusCode status, string? redirectError) = await SendGraphQlAsync(
                session,
                cancellationToken)
            .ConfigureAwait(false);

        if (redirectError is not null)
        {
            return (Failure(now, redirectError), false);
        }

        GeminiGraphQlResult result = ParseGraphQlResponse(body, status, session.Email, now);
        return (result.Snapshot, result.State == GeminiSessionState.Expired);
    }

    /// <summary>发送 GraphQL 请求，逐跳校验重定向目标。</summary>
    /// <param name="session">会话（提供 <c>Cookie</c>、<c>authuser</c> 与 UA）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>响应正文、HTTP 状态码，以及「重定向被拒绝」时的中文原因。</returns>
    private async Task<(string? Body, HttpStatusCode Status, string? RedirectError)> SendGraphQlAsync(
        WebSessionPayload session,
        CancellationToken cancellationToken)
    {
        Uri uri = BuildGraphQlUri(session.Email);

        // 最多 3 跳：循环允许 1 次初始请求 + MaxRedirectHops 次跟随。
        for (int hop = 0; hop <= MaxRedirectHops; hop++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.TryAddWithoutValidation("Cookie", session.CookieHeader);
            request.Headers.TryAddWithoutValidation("Accept", "application/json");
            request.Headers.TryAddWithoutValidation("Referer", UsagePageUrl);

            // 与 WorkBuddy 同口径：服务端按登录时的客户端特征校验，缺 UA 的裸请求容易被判成非浏览器流量。
            if (!string.IsNullOrWhiteSpace(session.UserAgent))
            {
                request.Headers.TryAddWithoutValidation("User-Agent", session.UserAgent);
            }

            using HttpResponseMessage response = await _httpClient
                .SendAsync(request, cancellationToken)
                .ConfigureAwait(false);

            if (!IsRedirect(response.StatusCode))
            {
                string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                return (body, response.StatusCode, null);
            }

            if (response.Headers.Location is not Uri location)
            {
                return (null, response.StatusCode, "Gemini 额度接口返回了无法识别的重定向，已中止请求。");
            }

            Uri next = location.IsAbsoluteUri ? location : new Uri(uri, location);
            if (!IsAllowedGraphQlUri(next))
            {
                return (
                    null,
                    response.StatusCode,
                    "Gemini 额度接口被重定向到其他地址，已中止请求以免凭据被带到别处。");
            }

            uri = next;
        }

        return (null, HttpStatusCode.Redirect, "Gemini 额度接口重定向次数过多，已中止请求。");
    }

    /// <summary>
    /// 显式连接路径：连一次浏览器，从已打开的用量页读取邮箱与限定域 Cookie，写入 DPAPI 后立刻拉一次额度。
    /// </summary>
    /// <returns>采集结果；没有可用页面或读不到登录 Cookie 时为 <see langword="null"/>，交给引导文案。</returns>
    private async Task<AiQuotaSnapshot?> CaptureSessionAsync(
        AiQuotaFetchContext context,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        IChromiumCdpClient? client = await context.GetCdpAsync(cancellationToken).ConfigureAwait(false);
        if (client is null)
        {
            return null;
        }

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
            string email = await ReadEmailAsync(client, session, cancellationToken).ConfigureAwait(false);
            string userAgent = await ReadUserAgentAsync(client, session, cancellationToken).ConfigureAwait(false);

            IReadOnlyList<ChromiumCookie> cookies = await client
                .GetCookiesAsync(session, CookieScopeUrls, cancellationToken)
                .ConfigureAwait(false);

            string cookieHeader = BuildCookieHeader(cookies);
            if (cookieHeader.Length == 0 || !HasSessionCookie(cookies))
            {
                return Failure(
                    now,
                    $"没有从 Gemini 页面读到登录 Cookie。请确认浏览器中已登录 {UsagePageUrl} 后重试。");
            }

            var payload = new WebSessionPayload
            {
                CookieHeader = cookieHeader,
                AccountLabel = AiQuotaText.MaskEmail(email),
                Email = email,
                BaseUrl = UsagePageUrl,
                UserAgent = userAgent,
                SavedAt = now,
            };

            AiQuotaSession.Save(_secretStore, SecretSlots.GeminiSession, payload);

            (AiQuotaSnapshot snapshot, bool expired) = await FetchWithSessionAsync(payload, now, cancellationToken)
                .ConfigureAwait(false);

            if (expired)
            {
                return Failure(
                    now,
                    "刚读取的 Gemini 会话无法访问额度接口，请确认该账号在用量页上能看到额度后重试。");
            }

            return snapshot;
        }
        finally
        {
            await CdpSessionCleanup.DetachQuietlyAsync(client, session).ConfigureAwait(false);
        }
    }

    /// <param name="client">CDP 客户端。</param>
    /// <param name="session">已附加的页面会话。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>邮箱；页面没有可见邮箱时为空串。</returns>
    private static async Task<string> ReadEmailAsync(
        IChromiumCdpClient client,
        IChromiumCdpSession session,
        CancellationToken cancellationToken)
    {
        ChromiumEvaluationResult evaluation = await client
            .EvaluateAsync(session, AccountScript, cancellationToken)
            .ConfigureAwait(false);

        if (!evaluation.Succeeded || string.IsNullOrWhiteSpace(evaluation.ValueJson))
        {
            return string.Empty;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(evaluation.ValueJson);
            return document.RootElement.ValueKind == JsonValueKind.Object
                ? AiQuotaText.ReadString(document.RootElement, "email").Trim()
                : string.Empty;
        }
        catch (JsonException)
        {
            return string.Empty;
        }
    }

    /// <param name="client">CDP 客户端。</param>
    /// <param name="session">已附加的页面会话。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>页面的 <c>navigator.userAgent</c>；读不到时为空串。</returns>
    private static async Task<string> ReadUserAgentAsync(
        IChromiumCdpClient client,
        IChromiumCdpSession session,
        CancellationToken cancellationToken)
    {
        ChromiumEvaluationResult evaluation = await client
            .EvaluateAsync(session, UserAgentScript, cancellationToken)
            .ConfigureAwait(false);

        if (!evaluation.Succeeded || string.IsNullOrWhiteSpace(evaluation.ValueJson))
        {
            return string.Empty;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(evaluation.ValueJson);
            return document.RootElement.ValueKind == JsonValueKind.String
                ? (document.RootElement.GetString() ?? string.Empty).Trim()
                : string.Empty;
        }
        catch (JsonException)
        {
            return string.Empty;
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

    /// <summary>在额度池对象里找它的池标识。</summary>
    /// <returns><see cref="FiveHourPool"/> / <see cref="WeeklyPool"/>；识别不到时为空串。</returns>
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

    /// <summary>判断状态码是否是需要手动跟随的重定向。</summary>
    /// <param name="statusCode">HTTP 状态码。</param>
    private static bool IsRedirect(HttpStatusCode statusCode) => statusCode
        is HttpStatusCode.MovedPermanently
        or HttpStatusCode.Redirect
        or HttpStatusCode.RedirectMethod
        or HttpStatusCode.TemporaryRedirect
        or HttpStatusCode.PermanentRedirect;

    /// <summary>采集页面没读到会话时的简短原因；页面缺失由「添加账号」弹窗自动打开。</summary>
    private static AiQuotaSnapshot Guidance(AiQuotaFetchContext context, DateTimeOffset now)
    {
        string prefix = context.Cdp is null && context.CdpUnavailableReason.Length > 0
            ? context.CdpUnavailableReason + " "
            : string.Empty;

        return Failure(now, prefix + "没有读到 Gemini 页面会话，请确认浏览器里已登录该账号。");
    }

    /// <param name="fetchedAt">快照时刻。</param>
    /// <param name="email">登录邮箱，用于脱敏账号标识。</param>
    private static AiQuotaSnapshot NewSnapshot(DateTimeOffset fetchedAt, string? email) => new()
    {
        Provider = AiQuotaProviderKind.GeminiWeb,
        DisplayName = "Gemini",
        FetchedAt = fetchedAt,
        AccountLabel = AiQuotaText.MaskEmail(email),
    };

    /// <summary>构造失败快照。</summary>
    private static AiQuotaSnapshot Failure(DateTimeOffset now, string message)
        => Fail(NewSnapshot(now, null), message);

    /// <summary>把快照标记为失败。</summary>
    private static AiQuotaSnapshot Fail(AiQuotaSnapshot snapshot, string message)
    {
        snapshot.Succeeded = false;
        snapshot.ErrorMessage = message;
        snapshot.Windows = [];
        return snapshot;
    }

    /// <summary>把异常翻译成可直接展示的中文原因。</summary>
    private static string DescribeFailure(Exception exception) => exception switch
    {
        CdpProtocolException => "与浏览器的调试连接已中断，请确认浏览器仍在运行后重试。",
        TimeoutException => "读取 Gemini 额度超时，请稍后重试。",
        HttpRequestException => "访问 Gemini 额度接口失败，请检查网络后重试。",
        _ => "读取 Gemini 额度时出现异常，请稍后重试。",
    };
}
