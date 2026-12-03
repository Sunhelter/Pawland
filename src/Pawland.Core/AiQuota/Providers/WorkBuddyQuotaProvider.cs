using System.Text;
using System.Text.Json;
using Pawland.Core.AiQuota.Cdp;
using Pawland.Core.Capsules;
using Pawland.Core.Diagnostics;
using Pawland.Core.Security;

namespace Pawland.Core.AiQuota.Providers;

/// <summary>
/// WorkBuddy（含 CodeBuddy）额度源（ADR-0007）。两条路径并存：
/// 有缓存会话时直接后台请求积分汇总接口；没有会话或接口返回 401 时，通过 CDP
/// 从已登录页面取会话并重试，仍失败才提示用户重新连接。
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

    private readonly ISecretStore _secretStore;
    private readonly HttpClient _httpClient;
    private readonly Log? _diagnostics;

    /// <param name="secretStore">凭据存储，会话写入 <see cref="SecretSlots.WorkBuddySession"/>。</param>
    /// <param name="httpClient">注入的 HTTP 客户端，本类不负责释放。</param>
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
                // 续期失败时清掉失效 Cookie，避免每轮都拿着旧会话打无效请求。
                AiQuotaSession.Clear(_secretStore, SecretSlots.WorkBuddySession);
                return Failure(now, "WorkBuddy 网页会话已失效，请点「刷新」重新连接。");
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
    /// <returns>快照与「会话是否已失效」标记；快照为 <see langword="null"/> 表示需要改用 CDP 路径。</returns>
    private async Task<(AiQuotaSnapshot? Snapshot, bool SessionExpired)> FetchWithSessionAsync(
        WebSessionPayload session,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, ResolveSummaryApiUri(session.BaseUrl));
        request.Headers.TryAddWithoutValidation("Cookie", session.CookieHeader);
        request.Headers.TryAddWithoutValidation("Accept", "application/json");
        request.Headers.TryAddWithoutValidation("X-Client-Platform", ClientPlatformHeader);

        // 网页版是同源请求，浏览器会自动带 Origin / Referer；纯 HTTP 刷新补上同样的值，
        // 主机与页面路径都来自保存会话时的 CDP 页面地址，不另造域名。
        if (Uri.TryCreate(session.BaseUrl, UriKind.Absolute, out Uri? siteUri))
        {
            string origin = $"{siteUri.Scheme}://{siteUri.Authority}";
            request.Headers.TryAddWithoutValidation("Origin", origin);
            request.Headers.TryAddWithoutValidation("Referer", origin + UsagePagePath);
        }

        // 网页版这个请求没有请求体，照抄空 body，避免网关按 Content-Length 判定请求形态。
        request.Content = new StringContent(string.Empty, Encoding.UTF8, "application/json");

        WriteLog(
            now,
            LogLevel.Debug,
            "quota/WorkBuddy/http-request",
            $"cookieLength={session.CookieHeader.Length}");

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
            if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
            {
                WriteLog(now, LogLevel.Error, "quota/WorkBuddy/http", $"会话请求返回 HTTP {(int)response.StatusCode}。");
                return (null, true);
            }

            if (!response.IsSuccessStatusCode)
            {
                WriteLog(now, LogLevel.Error, "quota/WorkBuddy/http", $"会话请求返回 HTTP {(int)response.StatusCode}。");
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

            string cookieHeader = CdpPageFinder.BuildCookieHeader(
                cookies,
                siteHost,
                suffixMatch: true,
                requestPath: SummaryApiPath);

            // 只记 Cookie 名、路径与值长度，不记值：排查时能确认同名 Cookie 选了哪一条。
            if (_diagnostics?.IsEnabled(LogLevel.Debug) == true)
            {
                string detail = string.Join(
                    "; ",
                    cookies.Select(cookie => $"{cookie.Name}@{cookie.Path}:{cookie.Value.Length}"));

                WriteLog(now, LogLevel.Debug, "quota/WorkBuddy/cookies", $"host={siteHost} {detail}");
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

            // 先落会话再查额度：接口偶发失败也把凭据留下，下次刷新不用重新连浏览器。
            bool saved = AiQuotaSession.Save(
                _secretStore,
                SecretSlots.WorkBuddySession,
                new WebSessionPayload
                {
                    CookieHeader = cookieHeader,
                    AccountLabel = string.Empty,
                    BaseUrl = $"https://{siteHost}",
                    SavedAt = now,
                },
                _diagnostics);

            WriteLog(
                now,
                LogLevel.Debug,
                "quota/WorkBuddy/save",
                $"saved={saved} cookieLength={cookieHeader.Length}");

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

    /// <summary>把异常翻译成可直接展示的中文原因。</summary>
    private static string DescribeFailure(Exception exception) => exception switch
    {
        CdpProtocolException => "与浏览器的调试连接已中断，请确认浏览器仍在运行后重试。",
        TimeoutException => "读取 WorkBuddy 额度超时，请稍后重试。",
        HttpRequestException => "访问 WorkBuddy 额度接口失败，请检查网络后重试。",
        _ => "读取 WorkBuddy 额度时出现异常，请稍后重试。",
    };
}
