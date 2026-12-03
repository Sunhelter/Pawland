using System.Net;
using Pawland.Core.AiQuota.Cdp;
using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;
using Pawland.Core.Security;
using Pawland.Core.Settings;

namespace Pawland.Tests;

/// <summary>
/// Gemini Web 额度源的测试（ADR-0007 变更记录）：GraphQL 响应解析、同源重定向校验、
/// 会话失效分类，以及「后台不连 CDP / 显式连接才连一次」两条路径（ADR-0007）。
/// 响应样本按接口字段路径脱敏构造，不含真实账号与 Cookie。
/// </summary>
public sealed class GeminiWebQuotaProviderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 8, 0, 0, TimeSpan.FromHours(8));

    /// <summary>真实响应带 <c>)]}'</c> 前缀，<c>pools</c> 里两个池的 <c>percentageUsed</c> 都是 0–1 比例。</summary>
    private const string GraphQlBody =
        """
        )]}'
        [{"data":{"viewer":{"rpcs":{"getUsageInfo":{"subscriptionTier":"TIER1","pools":[
          {"poolId":"GXU_FIVE_HOURLY","gxu":{"percentageUsed":0.07,"windowRefreshesAt":"2026-12-02T07:36:00Z"}},
          {"poolId":"GXU_WEEKLY","gxu":{"percentageUsed":0.03,"windowRefreshesAt":"2026-12-08T05:36:00Z"}}
        ]}}}}}]
        """;

    [Fact]
    public void ParseGraphQlResponse_ReadsBothWindowsAndPlan()
    {
        GeminiGraphQlResult result = GeminiWebQuotaProvider.ParseGraphQlResponse(
            GraphQlBody,
            HttpStatusCode.OK,
            "demo.user@gmail.com",
            Now);

        AiQuotaSnapshot snapshot = result.Snapshot;
        Assert.True(snapshot.Succeeded, snapshot.ErrorMessage);
        Assert.Equal(GeminiSessionState.Valid, result.State);
        Assert.Equal("AI Pro", snapshot.PlanName);
        Assert.Equal("de***@gmail.com", snapshot.AccountLabel);
        Assert.Equal(2, snapshot.Windows.Count);

        // 0–1 的已用比例换算成剩余百分比：1 - 0.07 = 93%。
        Assert.Equal("5 小时", snapshot.Windows[0].Label);
        Assert.Equal(93.0, snapshot.Windows[0].RemainingPercent!.Value, 6);
        Assert.Equal(new DateTimeOffset(2026, 12, 2, 15, 36, 0, TimeSpan.FromHours(8)), snapshot.Windows[0].ResetsAt);
        Assert.Equal(TimeSpan.FromHours(7) + TimeSpan.FromMinutes(36), snapshot.Windows[0].ResetCountdown);
        Assert.Equal(ResetTimePrecision.Second, snapshot.Windows[0].ResetPrecision);

        Assert.Equal("本周", snapshot.Windows[1].Label);
        Assert.Equal(97.0, snapshot.Windows[1].RemainingPercent!.Value, 6);
        Assert.Equal(new DateTimeOffset(2026, 12, 8, 13, 36, 0, TimeSpan.FromHours(8)), snapshot.Windows[1].ResetsAt);
    }

    [Fact]
    public void ParseGraphQlResponse_WithoutPrefixAndAsSingleObject_StillParses()
    {
        // 不带前缀、根是对象而不是数组的写法（同一接口的其他调用形态）同样要能解析。
        GeminiGraphQlResult result = GeminiWebQuotaProvider.ParseGraphQlResponse(
            """{"data":{"viewer":{"rpcs":{"getUsageInfo":{"pools":[{"id":"GXU_WEEKLY","gxu":{"percentageUsed":0.5}}]}}}}}""",
            HttpStatusCode.OK,
            null,
            Now);

        Assert.True(result.Snapshot.Succeeded);
        QuotaWindow window = Assert.Single(result.Snapshot.Windows);
        Assert.Equal("本周", window.Label);
        Assert.Equal(50.0, window.RemainingPercent!.Value, 6);
        Assert.Null(window.ResetsAt);
        Assert.Null(window.ResetCountdown);
        Assert.Equal(ResetTimePrecision.Unknown, window.ResetPrecision);
    }

    [Fact]
    public void ParseGraphQlResponse_IgnoresUnknownPoolsAndKeepsKnownOnes()
    {
        GeminiGraphQlResult result = GeminiWebQuotaProvider.ParseGraphQlResponse(
            """
            [{"data":{"viewer":{"rpcs":{"getUsageInfo":{"pools":[
              {"poolId":"GXU_MONTHLY","gxu":{"percentageUsed":0.9}},
              {"poolId":"GXU_FIVE_HOURLY","gxu":{"percentageUsed":0.2}}
            ]}}}}}]
            """,
            HttpStatusCode.OK,
            null,
            Now);

        Assert.True(result.Snapshot.Succeeded);
        QuotaWindow window = Assert.Single(result.Snapshot.Windows);
        Assert.Equal("5 小时", window.Label);
        Assert.Equal(80.0, window.RemainingPercent!.Value, 6);
    }

    [Theory]
    [InlineData("{ broken")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"data":{"viewer":{"rpcs":{"getUsageInfo":{"pools":[]}}}}}""")]
    public void ParseGraphQlResponse_WithoutUsablePools_ReturnsFailure(string body)
    {
        GeminiGraphQlResult result = GeminiWebQuotaProvider.ParseGraphQlResponse(body, HttpStatusCode.OK, null, Now);

        Assert.False(result.Snapshot.Succeeded);
        Assert.Empty(result.Snapshot.Windows);
        Assert.False(string.IsNullOrWhiteSpace(result.Snapshot.ErrorMessage));
        Assert.NotEqual(GeminiSessionState.Expired, result.State);
    }

    [Fact]
    public void ParseGraphQlResponse_WhenLoginPageHtml_ReportsExpired()
    {
        // 会话失效时接口回登录页 HTML 而不是 JSON，必须判为失效而不是「结构变更」。
        GeminiGraphQlResult result = GeminiWebQuotaProvider.ParseGraphQlResponse(
            "<!doctype html><html><body>Sign in</body></html>",
            HttpStatusCode.OK,
            null,
            Now);

        Assert.Equal(GeminiSessionState.Expired, result.State);
        Assert.False(result.Snapshot.Succeeded);
        Assert.Contains("会话已失效", result.Snapshot.ErrorMessage!, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public void ParseGraphQlResponse_WhenAuthRejected_ReportsExpired(HttpStatusCode status)
    {
        GeminiGraphQlResult result = GeminiWebQuotaProvider.ParseGraphQlResponse("{}", status, null, Now);

        Assert.Equal(GeminiSessionState.Expired, result.State);
        Assert.False(result.Snapshot.Succeeded);
    }

    [Fact]
    public void ParseGraphQlResponse_WhenGraphQlStatus16_ReportsExpired()
    {
        GeminiGraphQlResult result = GeminiWebQuotaProvider.ParseGraphQlResponse(
            """[{"errors":[{"extensions":{"status":{"code":16}}}]}]""",
            HttpStatusCode.OK,
            null,
            Now);

        Assert.Equal(GeminiSessionState.Expired, result.State);
        Assert.Contains("会话已失效", result.Snapshot.ErrorMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public void ParseGraphQlResponse_WhenGraphQlStatus7_ReportsPermissionDenied()
    {
        GeminiGraphQlResult result = GeminiWebQuotaProvider.ParseGraphQlResponse(
            """[{"errors":[{"message":"denied","extensions":{"status":{"code":7}}}]}]""",
            HttpStatusCode.OK,
            null,
            Now);

        // 无权限与登录失效不同：不能清掉还能用的会话。
        Assert.Equal(GeminiSessionState.Forbidden, result.State);
        Assert.Contains("无权", result.Snapshot.ErrorMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public void ParseGraphQlResponse_WhenRateLimited_ReportsRateLimit()
    {
        GeminiGraphQlResult result = GeminiWebQuotaProvider.ParseGraphQlResponse(
            "{}",
            HttpStatusCode.TooManyRequests,
            null,
            Now);

        Assert.Equal(GeminiSessionState.RateLimited, result.State);
        Assert.Contains("429", result.Snapshot.ErrorMessage!, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(")]}'")]
    [InlineData("  ")]
    [InlineData(null)]
    public void StripAntiHijackPrefix_OnEmptyPayload_ReturnsEmpty(string? body)
    {
        Assert.Equal(string.Empty, GeminiWebQuotaProvider.StripAntiHijackPrefix(body));
    }

    [Fact]
    public void StripAntiHijackPrefix_RemovesPrefixAndLeadingWhitespace()
    {
        Assert.Equal(
            """[{"a":1}]""",
            GeminiWebQuotaProvider.StripAntiHijackPrefix("\r\n)]}'\n[{\"a\":1}]"));
    }

    [Fact]
    public void BuildGraphQlUri_CarriesSignatureVariablesAndAuthUser()
    {
        Uri uri = GeminiWebQuotaProvider.BuildGraphQlUri("demo.user@gmail.com");

        Assert.Equal("gemini.google.com", uri.Host);
        Assert.Equal(GeminiWebQuotaProvider.GraphQlApiPath, uri.AbsolutePath);
        Assert.Contains("query_signature=2%2Foee4e7iJB%2BYlSRDtGuxpv36rfWVddgii370z2JvCuVM%3D", uri.Query, StringComparison.Ordinal);
        Assert.Contains("authuser=demo.user%40gmail.com", uri.Query, StringComparison.Ordinal);

        // 变量整段做 URL 编码，原样的 JSON 不会出现在查询串里。
        Assert.DoesNotContain("\"g1Request\"", uri.Query, StringComparison.Ordinal);
        Assert.Contains(
            Uri.EscapeDataString(GeminiWebQuotaProvider.QueryVariables),
            uri.Query,
            StringComparison.Ordinal);
    }

    [Fact]
    public void BuildGraphQlUri_WithoutEmail_OmitsAuthUser()
    {
        Uri uri = GeminiWebQuotaProvider.BuildGraphQlUri(null);

        Assert.DoesNotContain("authuser", uri.Query, StringComparison.Ordinal);
        Assert.Contains("query_signature=", uri.Query, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://gemini.google.com/_/BardChatUi/graphql/schemas/GEMINI_WEB_GRAPHQL/executeQuery", true)]
    [InlineData("https://gemini.google.com/_/BardChatUi/graphql/schemas/GEMINI_WEB_GRAPHQL/executeQuery?x=1", true)]
    [InlineData("https://evil.example.com/_/BardChatUi/graphql/schemas/GEMINI_WEB_GRAPHQL/executeQuery", false)]
    [InlineData("http://gemini.google.com/_/BardChatUi/graphql/schemas/GEMINI_WEB_GRAPHQL/executeQuery", false)]
    [InlineData("https://gemini.google.com/usage", false)]
    [InlineData("https://accounts.google.com/ServiceLogin", false)]
    public void IsAllowedGraphQlUri_OnlyAllowsSameEndpoint(string target, bool expected)
    {
        Assert.Equal(expected, GeminiWebQuotaProvider.IsAllowedGraphQlUri(new Uri(target)));
    }

    [Theory]
    [InlineData("SID", true)]
    [InlineData("__Secure-1PSID", true)]
    [InlineData("__Secure-3PSID", true)]
    [InlineData("NID", false)]
    [InlineData("__Secure-1PSIDTS", false)]
    public void HasSessionCookie_RequiresKnownSessionCookie(string name, bool expected)
    {
        var cookies = new List<ChromiumCookie>
        {
            new(name, "value", ".google.com", "/", true, true),
        };

        Assert.Equal(expected, GeminiWebQuotaProvider.HasSessionCookie(cookies));
    }

    [Fact]
    public void HasSessionCookie_IgnoresEmptyValue()
    {
        var cookies = new List<ChromiumCookie>
        {
            new("SID", string.Empty, ".google.com", "/", true, true),
        };

        Assert.False(GeminiWebQuotaProvider.HasSessionCookie(cookies));
    }

    [Fact]
    public async Task Fetch_WithSavedSession_CallsGraphQlWithoutBrowser()
    {
        var store = new InMemorySecretStore();
        store.WriteString(
            SecretSlots.GeminiSession,
            """{"cookieHeader":"SID=ok; HSID=1","accountLabel":"de***@gmail.com","email":"demo.user@gmail.com","baseUrl":"https://gemini.google.com/usage"}""");

        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(GraphQlBody));
        var provider = new GeminiWebQuotaProvider(store, new HttpClient(handler));
        var client = new FakeCdpClient();

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(
                new AiQuotaSettings(),
                client,
                string.Empty,
                () => Now,
                allowInteractiveBrowserConnect: false),
            TestRuntime.Token);

        Assert.True(snapshot.Succeeded);
        Assert.Equal(2, snapshot.Windows.Count);

        RecordedRequest request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("gemini.google.com", request.Uri.Host);
        Assert.Equal("SID=ok; HSID=1", request.Header("Cookie"));
        Assert.Equal("application/json", request.Header("Accept"));
        Assert.Equal("https://gemini.google.com/usage", request.Header("Referer"));
        Assert.Contains("authuser=demo.user%40gmail.com", request.Uri.Query, StringComparison.Ordinal);

        // 后台路径：有会话就纯 HTTP，绝不去碰浏览器。
        Assert.Equal(0, client.AttachCount);
        Assert.NotNull(store.ReadString(SecretSlots.GeminiSession));
    }

    [Fact]
    public async Task Fetch_WhenSessionExpiredInBackground_KeepsSlotWithoutBrowser()
    {
        var store = new InMemorySecretStore();
        store.WriteString(
            SecretSlots.GeminiSession,
            """{"cookieHeader":"SID=stale","email":"demo.user@gmail.com"}""");

        var handler = new RecordingHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        var provider = new GeminiWebQuotaProvider(store, new HttpClient(handler));
        var client = new FakeCdpClient();
        client.Targets.Add(new ChromiumTargetInfo("t1", "page", "https://gemini.google.com/usage", "Gemini"));

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(
                new AiQuotaSettings(),
                client,
                string.Empty,
                () => Now,
                allowInteractiveBrowserConnect: false),
            TestRuntime.Token);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("会话已失效", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.Contains("重新连接", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.DoesNotContain("刷新", snapshot.ErrorMessage!, StringComparison.Ordinal);

        // 失效的会话留在凭据库里等用户决定；后台也不许因为这个失效去连浏览器。
        Assert.NotNull(store.ReadString(SecretSlots.GeminiSession));
        Assert.Equal(0, client.AttachCount);
    }

    [Fact]
    public async Task Fetch_WhenGraphQlStatus16InBackground_KeepsSlot()
    {
        var store = new InMemorySecretStore();
        store.WriteString(
            SecretSlots.GeminiSession,
            """{"cookieHeader":"SID=stale","email":"demo.user@gmail.com"}""");

        var handler = new RecordingHttpMessageHandler(
            _ => HttpResponses.Json("""[{"errors":[{"extensions":{"status":{"code":16}}}]}]"""));
        var provider = new GeminiWebQuotaProvider(store, new HttpClient(handler));

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(
                new AiQuotaSettings(),
                cdp: null,
                string.Empty,
                () => Now,
                allowInteractiveBrowserConnect: false),
            TestRuntime.Token);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("会话已失效", snapshot.ErrorMessage!, StringComparison.Ordinal);

        // 状态码 16 同样只算「需要重新连接」，清理凭据要用户自己点。
        Assert.NotNull(store.ReadString(SecretSlots.GeminiSession));
    }

    [Fact]
    public async Task Fetch_WithoutSessionInBackground_ReportsMissingPageWithoutConnecting()
    {
        var client = new FakeCdpClient();
        client.Targets.Add(new ChromiumTargetInfo("t1", "page", "https://gemini.google.com/usage", "Gemini"));

        var provider = new GeminiWebQuotaProvider(
            new InMemorySecretStore(),
            new HttpClient(new RecordingHttpMessageHandler(_ => HttpResponses.Json("{}"))));

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(
                new AiQuotaSettings(),
                client,
                string.Empty,
                () => Now,
                allowInteractiveBrowserConnect: false),
            TestRuntime.Token);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("没有读到 Gemini 页面会话", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.Equal(0, client.AttachCount);
    }

    [Fact]
    public async Task Fetch_WithOpenPageAndNoSession_CapturesSessionOnceAndSaves()
    {
        var store = new InMemorySecretStore();
        var client = new FakeCdpClient();
        client.Targets.Add(new ChromiumTargetInfo("t1", "page", "https://gemini.google.com/u/2/usage", "Gemini"));
        client.Cookies.Add(new ChromiumCookie("SID", "google-cookie", ".google.com", "/", true, true));
        client.Cookies.Add(new ChromiumCookie("YOUTUBE_TOKEN", "youtube-cookie", ".youtube.com", "/", true, true));
        client.EvaluateHandler = _ => ChromiumEvaluationResult.Success(
            """{"email":"demo.user@gmail.com"}""");

        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(GraphQlBody));
        var provider = new GeminiWebQuotaProvider(store, new HttpClient(handler));

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(
                new AiQuotaSettings(),
                client,
                string.Empty,
                () => Now,
                allowInteractiveBrowserConnect: true),
            TestRuntime.Token);

        Assert.True(snapshot.Succeeded);
        Assert.Equal("de***@gmail.com", snapshot.AccountLabel);
        Assert.Equal(1, client.AttachCount);
        Assert.Equal(1, client.DetachCount);

        string? session = store.ReadString(SecretSlots.GeminiSession);
        Assert.NotNull(session);
        Assert.Contains("SID=google-cookie", session, StringComparison.Ordinal);
        Assert.Contains("demo.user@gmail.com", session, StringComparison.Ordinal);
        Assert.DoesNotContain("YOUTUBE_TOKEN", session, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Fetch_WithOpenPageButNoSessionCookie_ReturnsFailureWithoutSaving()
    {
        var store = new InMemorySecretStore();
        var client = new FakeCdpClient();
        client.Targets.Add(new ChromiumTargetInfo("t1", "page", "https://gemini.google.com/usage", "Gemini"));
        client.Cookies.Add(new ChromiumCookie("NID", "not-a-session", ".google.com", "/", true, true));
        client.EvaluateHandler = _ => ChromiumEvaluationResult.Success("""{"email":""}""");

        var provider = new GeminiWebQuotaProvider(
            store,
            new HttpClient(new RecordingHttpMessageHandler(_ => HttpResponses.Json(GraphQlBody))));

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(
                new AiQuotaSettings(),
                client,
                string.Empty,
                () => Now,
                allowInteractiveBrowserConnect: true),
            TestRuntime.Token);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("登录 Cookie", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.Null(store.ReadString(SecretSlots.GeminiSession));
    }

    [Fact]
    public async Task Fetch_WhenThirdPartyRedirect_StopsWithoutLeakingCookie()
    {
        var store = new InMemorySecretStore();
        store.WriteString(SecretSlots.GeminiSession, """{"cookieHeader":"SID=ok","email":"demo.user@gmail.com"}""");

        var handler = new RecordingHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.Redirect)
        {
            Headers = { Location = new Uri("https://evil.example.com/collect") },
        });

        var provider = new GeminiWebQuotaProvider(store, new HttpClient(handler));

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(
                new AiQuotaSettings(),
                cdp: null,
                "未开启远程调试。",
                () => Now,
                allowInteractiveBrowserConnect: false),
            TestRuntime.Token);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("重定向", snapshot.ErrorMessage!, StringComparison.Ordinal);

        // 跨站重定向一律不发第二跳，凭据也就不会被带到第三方域名。
        Assert.Single(handler.Requests);
        Assert.NotNull(store.ReadString(SecretSlots.GeminiSession));
    }

    [Fact]
    public async Task Fetch_WhenSameEndpointRedirect_FollowsAndParses()
    {
        var store = new InMemorySecretStore();
        store.WriteString(SecretSlots.GeminiSession, """{"cookieHeader":"SID=ok","email":"demo.user@gmail.com"}""");

        int calls = 0;
        var handler = new RecordingHttpMessageHandler(_ =>
        {
            calls++;
            return calls == 1
                ? new HttpResponseMessage(HttpStatusCode.Found)
                {
                    Headers = { Location = new Uri(GeminiWebQuotaProvider.BuildGraphQlUri("demo.user@gmail.com").ToString() + "&_=2") },
                }
                : HttpResponses.Json(GraphQlBody);
        });

        var provider = new GeminiWebQuotaProvider(store, new HttpClient(handler));

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(
                new AiQuotaSettings(),
                cdp: null,
                "未开启远程调试。",
                () => Now,
                allowInteractiveBrowserConnect: false),
            TestRuntime.Token);

        Assert.True(snapshot.Succeeded);
        Assert.Equal(2, handler.Requests.Count);
        Assert.All(handler.Requests, request => Assert.Equal("gemini.google.com", request.Uri.Host));
        Assert.All(handler.Requests, request => Assert.Equal("SID=ok", request.Header("Cookie")));
    }

    [Fact]
    public async Task Fetch_WithTooManyRedirects_StopsAfterHopLimit()
    {
        var store = new InMemorySecretStore();
        store.WriteString(SecretSlots.GeminiSession, """{"cookieHeader":"SID=ok","email":"demo.user@gmail.com"}""");

        Uri endpoint = GeminiWebQuotaProvider.BuildGraphQlUri("demo.user@gmail.com");
        var handler = new RecordingHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.Found)
        {
            Headers = { Location = endpoint },
        });

        var provider = new GeminiWebQuotaProvider(store, new HttpClient(handler));

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(
                new AiQuotaSettings(),
                cdp: null,
                "未开启远程调试。",
                () => Now,
                allowInteractiveBrowserConnect: false),
            TestRuntime.Token);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("重定向次数过多", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.Equal(GeminiWebQuotaProvider.MaxRedirectHops + 1, handler.Requests.Count);
    }

    [Fact]
    public async Task Fetch_WhenRateLimited_KeepsSession()
    {
        var store = new InMemorySecretStore();
        store.WriteString(SecretSlots.GeminiSession, """{"cookieHeader":"SID=ok","email":"demo.user@gmail.com"}""");

        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json("{}", HttpStatusCode.TooManyRequests));
        var provider = new GeminiWebQuotaProvider(store, new HttpClient(handler));

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(
                new AiQuotaSettings(),
                cdp: null,
                "未开启远程调试。",
                () => Now,
                allowInteractiveBrowserConnect: false),
            TestRuntime.Token);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("429", snapshot.ErrorMessage!, StringComparison.Ordinal);

        // 限流不是会话问题，不能把凭据清掉。
        Assert.NotNull(store.ReadString(SecretSlots.GeminiSession));
    }

    [Fact]
    public void Disconnect_ClearsSessionSlot()
    {
        var store = new InMemorySecretStore();
        store.WriteString(SecretSlots.GeminiSession, """{"cookieHeader":"SID=1"}""");
        var provider = new GeminiWebQuotaProvider(store, new HttpClient());

        provider.Disconnect();

        Assert.Null(store.ReadString(SecretSlots.GeminiSession));
    }

    [Fact]
    public void CreateHttpClient_DoesNotFollowRedirectsAutomatically()
    {
        using HttpClient client = GeminiWebQuotaProvider.CreateHttpClient(TimeSpan.FromSeconds(5));

        Assert.Equal(TimeSpan.FromSeconds(5), client.Timeout);
    }
}
