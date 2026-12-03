using System.Net;
using System.Text.Json;
using Pawland.Core.AiQuota.Cdp;
using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;
using Pawland.Core.Diagnostics;
using Pawland.Core.Security;
using Pawland.Core.Settings;

namespace Pawland.Tests;

/// <summary>
/// WorkBuddy 额度源的测试：积分分组解析、缓存会话后台调用、401 后走 CDP 重新取会话（ADR-0007）。
/// 响应样本的字段名与层级取自 2026-12-02 的真实接口返回，数值与积分包编码已替换为占位值。
/// Cookie 一律使用虚构值，断言只涉及名称、路径与长度。
/// </summary>
public sealed class WorkBuddyQuotaProviderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 8, 0, 0, TimeSpan.FromHours(8));

    /// <summary>只含一个积分分组的最小成功响应。</summary>
    private const string MinimalSummaryJson =
        """
        {"data":{"SubscriptionPackageName":"体验版","CreditGroups":[
          {"Kind":"plan_base","Name":"套餐基础积分","CycleTotalCapacity":"1000","CycleRemainCapacity":"900"}]}}
        """;

    private const string PageFetchResultJson =
        """
        {"status":200,"body":"{\"data\":{\"SubscriptionPackageName\":\"体验版\",\"CreditGroups\":[{\"Kind\":\"plan_base\",\"Name\":\"套餐基础积分\",\"CycleTotalCapacity\":\"1000\",\"CycleRemainCapacity\":\"900\"}]}}"}
        """;

    /// <summary>测试用的虚构 Cookie 值，用于确认日志里绝不出现它。</summary>
    private const string FakeCookieValue = "FAKE-COOKIE-VALUE-9f3a";

    private const string SummaryJson =
        """
        {
          "code": 0,
          "msg": "OK",
          "data": {
            "Packages": [
              { "PackageCode": "pkg_a", "CycleTotalCapacity": "4500", "CycleRemainCapacity": "689.19",
                "CycleUsedCapacity": "3810.81", "CapacityUnit": "credits", "TotalCount": 64 }
            ],
            "TotalCredits": "1239.19",
            "SubscriptionPackageCode": "",
            "SubscriptionPackageName": "体验版",
            "IsPaidUser": false,
            "CreditGroups": [
              { "Kind": "plan_base", "Name": "套餐基础积分", "CycleTotalCapacity": "500", "CycleRemainCapacity": "500",
                "CycleUsedCapacity": "0", "CapacityUnit": "credits", "TotalCount": 1 },
              { "Kind": "plan_bonus", "Name": "套餐赠送积分", "CycleTotalCapacity": "0", "CycleRemainCapacity": "0",
                "CycleUsedCapacity": "0", "CapacityUnit": "credits", "TotalCount": 0 },
              { "Kind": "addon", "Name": "购买积分", "CycleTotalCapacity": "0", "CycleRemainCapacity": "0",
                "CycleUsedCapacity": "0", "CapacityUnit": "credits", "TotalCount": 0 },
              { "Kind": "benefit", "Name": "平台奖励积分", "CycleTotalCapacity": "6150", "CycleRemainCapacity": "739.19",
                "CycleUsedCapacity": "5410.81", "CapacityUnit": "credits", "TotalCount": 67 }
            ]
          }
        }
        """;

    [Fact]
    public void ParseResourceSummary_ReadsCreditGroupsAsWindows()
    {
        AiQuotaSnapshot snapshot = WorkBuddyQuotaProvider.ParseResourceSummary(SummaryJson, Now);

        Assert.True(snapshot.Succeeded);
        Assert.Null(snapshot.ErrorMessage);
        Assert.Equal(AiQuotaProviderKind.WorkBuddy, snapshot.Provider);
        Assert.Equal("体验版", snapshot.PlanName);

        // 接口给几个分组就展示几个，包括当前为 0 的两类，不做取舍。
        Assert.Equal(4, snapshot.Windows.Count);

        Assert.Equal("套餐基础积分", snapshot.Windows[0].Label);
        Assert.Equal(500.0, snapshot.Windows[0].RemainingAmount!.Value, 6);
        Assert.Equal(100.0, snapshot.Windows[0].RemainingPercent!.Value, 6);
        Assert.Equal("积分", snapshot.Windows[0].Unit);

        Assert.Equal("套餐赠送积分", snapshot.Windows[1].Label);
        Assert.Equal(0.0, snapshot.Windows[1].RemainingAmount!.Value, 6);
        Assert.Null(snapshot.Windows[1].RemainingPercent);

        Assert.Equal("购买积分", snapshot.Windows[2].Label);
        Assert.Equal(0.0, snapshot.Windows[2].RemainingAmount!.Value, 6);
        Assert.Null(snapshot.Windows[2].RemainingPercent);

        Assert.Equal("平台奖励积分", snapshot.Windows[3].Label);
        Assert.Equal(739.19, snapshot.Windows[3].RemainingAmount!.Value, 6);
        Assert.Equal(12.0194, snapshot.Windows[3].RemainingPercent!.Value, 3);
    }

    [Fact]
    public void ParseResourceSummary_ReadsThousandSeparatedStrings()
    {
        AiQuotaSnapshot snapshot = WorkBuddyQuotaProvider.ParseResourceSummary(
            """
            { "CreditGroups": [
                { "Name": "套餐基础积分", "CycleTotalCapacity": "2,000", "CycleRemainCapacity": "1,500.50" } ] }
            """,
            Now);

        Assert.True(snapshot.Succeeded);
        QuotaWindow window = Assert.Single(snapshot.Windows);
        Assert.Equal(1500.50, window.RemainingAmount!.Value, 6);
        Assert.Equal(75.025, window.RemainingPercent!.Value, 3);
    }

    [Fact]
    public void ParseResourceSummary_DoesNotDoubleCountPackagesAndCreditGroups()
    {
        AiQuotaSnapshot snapshot = WorkBuddyQuotaProvider.ParseResourceSummary(SummaryJson, Now);

        // Packages 里还有一个 4500/689.19 的同源积分包，取两处会把同一笔额度算两遍。
        Assert.DoesNotContain(snapshot.Windows, window => window.RemainingAmount is double amount && amount > 1000 && amount < 5000);
        Assert.Equal(4, snapshot.Windows.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ broken")]
    [InlineData("[]")]
    [InlineData("{}")]
    public void ParseResourceSummary_InvalidPayload_ReturnsFailure(string json)
    {
        AiQuotaSnapshot snapshot = WorkBuddyQuotaProvider.ParseResourceSummary(json, Now);

        Assert.False(snapshot.Succeeded);
        Assert.Empty(snapshot.Windows);
        Assert.False(string.IsNullOrWhiteSpace(snapshot.ErrorMessage));
    }

    [Fact]
    public async Task Fetch_WithCachedSession_CallsSummaryApi()
    {
        var store = new InMemorySecretStore();
        store.WriteString(
            SecretSlots.WorkBuddySession,
            """{"cookieHeader":"sid=ok","accountLabel":"us***@example.com","baseUrl":"https://www.workbuddy.cn"}""");

        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(SummaryJson));
        var provider = new WorkBuddyQuotaProvider(store, new HttpClient(handler));
        var client = new FakeCdpClient();

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(new AiQuotaSettings(), client, string.Empty, () => Now),
            TestRuntime.Token);

        Assert.True(snapshot.Succeeded);
        Assert.Equal("us***@example.com", snapshot.AccountLabel);
        Assert.Equal(4, snapshot.Windows.Count);

        RecordedRequest request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(
            "https://www.workbuddy.cn/billing/meter/get-user-resource-summary",
            request.Uri.ToString());
        Assert.Equal("sid=ok", request.Header("Cookie"));

        // 会话可用时不必再碰浏览器。
        Assert.Equal(0, client.AttachCount);
    }

    [Fact]
    public async Task Fetch_WhenCachedSessionExpired_ReextractsAndVerifiesWithHttp()
    {
        var store = new InMemorySecretStore();
        store.WriteString(
            SecretSlots.WorkBuddySession,
            """{"cookieHeader":"sid=stale","accountLabel":"","baseUrl":"https://www.workbuddy.cn"}""");

        // 第一次是缓存会话（过期）→ 401；采集到新会话后的纯 HTTP 自检 → 200。
        int calls = 0;
        var handler = new RecordingHttpMessageHandler(_ => calls++ == 0
            ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
            : HttpResponses.Json(MinimalSummaryJson));
        var provider = new WorkBuddyQuotaProvider(store, new HttpClient(handler));

        var client = new FakeCdpClient();
        client.Targets.Add(new ChromiumTargetInfo("t1", "page", "https://www.workbuddy.cn/profile/plans-usage", "用量"));
        client.Cookies.Add(new ChromiumCookie("sid", "fresh", ".workbuddy.cn", "/", true, true));
        client.EvaluateHandler = _ => ChromiumEvaluationResult.Success("\"UnitTestAgent/1.0\"");
        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(new AiQuotaSettings(), client, string.Empty, () => Now),
            TestRuntime.Token);

        Assert.True(snapshot.Succeeded);
        Assert.Equal(900.0, Assert.Single(snapshot.Windows).RemainingAmount!.Value, 6);
        Assert.Equal(1, client.AttachCount);

        string? session = store.ReadString(SecretSlots.WorkBuddySession);
        Assert.NotNull(session);
        Assert.Contains("sid=fresh", session, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Fetch_WhenCapturedSessionStillRejected_DoesNotSaveIt()
    {
        var store = new InMemorySecretStore();
        store.WriteString(
            SecretSlots.WorkBuddySession,
            """{"cookieHeader":"sid=stale","accountLabel":"","baseUrl":"https://www.workbuddy.cn"}""");

        var handler = new RecordingHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        var provider = new WorkBuddyQuotaProvider(store, new HttpClient(handler));

        var client = new FakeCdpClient();
        client.Targets.Add(new ChromiumTargetInfo("t1", "page", "https://www.workbuddy.cn/profile/plans-usage", "用量"));
        client.Cookies.Add(new ChromiumCookie("sid", "fresh", ".workbuddy.cn", "/", true, true));

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(new AiQuotaSettings(), client, string.Empty, () => Now),
            TestRuntime.Token);

        // 新会话过不了纯 HTTP 自检就不许落盘，否则「添加成功、之后每轮 401」是假成功。
        Assert.False(snapshot.Succeeded);
        Assert.Contains("401", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.Contains("sid=stale", store.ReadString(SecretSlots.WorkBuddySession)!, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task Fetch_WhenSessionRejected_KeepsSessionAndReportsReconnect(HttpStatusCode status)
    {
        var store = new InMemorySecretStore();
        store.WriteString(
            SecretSlots.WorkBuddySession,
            """{"cookieHeader":"sid=stale","baseUrl":"https://www.workbuddy.cn"}""");

        var handler = new RecordingHttpMessageHandler(_ => new HttpResponseMessage(status));
        var provider = new WorkBuddyQuotaProvider(store, new HttpClient(handler));

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(
                new AiQuotaSettings(),
                cdp: null,
                "未开启远程调试。",
                () => Now,
                allowInteractiveBrowserConnect: false),
            TestRuntime.Token);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("会话已失效", snapshot.ErrorMessage!, StringComparison.Ordinal);

        // 重新连接只在设置页的「添加账号」里发生，不能再引导用户点「刷新」。
        Assert.Contains("重新连接", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.DoesNotContain("刷新", snapshot.ErrorMessage!, StringComparison.Ordinal);

        // 凭据只在用户主动「断开会话」或重新连接时清理，刷新不能悄悄删掉。
        Assert.NotNull(store.ReadString(SecretSlots.WorkBuddySession));
    }

    [Fact]
    public void Disconnect_ClearsSessionSlot()
    {
        var store = new InMemorySecretStore();
        store.WriteString(SecretSlots.WorkBuddySession, """{"cookieHeader":"sid=1"}""");
        var provider = new WorkBuddyQuotaProvider(store, new HttpClient());

        provider.Disconnect();

        Assert.Null(store.ReadString(SecretSlots.WorkBuddySession));
    }

    [Fact]
    public async Task Fetch_WithoutSessionOrBrowser_ReportsDebugPortAndMissingPage()
    {
        var provider = new WorkBuddyQuotaProvider(
            new InMemorySecretStore(),
            new HttpClient(new RecordingHttpMessageHandler(_ => HttpResponses.Json("{}"))));

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(new AiQuotaSettings(), cdp: null, "未开启远程调试。", () => Now),
            TestRuntime.Token);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("未开启远程调试", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.Contains("没有读到 WorkBuddy 页面会话", snapshot.ErrorMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Fetch_WhenBrowserHasNoMatchingPage_ReturnsFailure()
    {
        var provider = new WorkBuddyQuotaProvider(
            new InMemorySecretStore(),
            new HttpClient(new RecordingHttpMessageHandler(_ => HttpResponses.Json("{}"))));
        var client = new FakeCdpClient();
        client.Targets.Add(new ChromiumTargetInfo("t1", "page", "https://example.com/", "example"));

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(new AiQuotaSettings(), client, string.Empty, () => Now),
            TestRuntime.Token);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("没有读到 WorkBuddy 页面会话", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.Equal(0, client.AttachCount);
    }

    [Fact]
    public async Task Fetch_WithCachedSession_SendsBrowserLikeHeadersWithoutCharset()
    {
        var store = new InMemorySecretStore();
        store.WriteString(
            SecretSlots.WorkBuddySession,
            """{"cookieHeader":"sid=ok","baseUrl":"https://www.workbuddy.cn"}""");

        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(SummaryJson));
        var provider = new WorkBuddyQuotaProvider(store, new HttpClient(handler));

        await provider.FetchAsync(
            new AiQuotaFetchContext(new AiQuotaSettings(), cdp: null, string.Empty, () => Now),
            TestRuntime.Token);

        RecordedRequest request = Assert.Single(handler.Requests);

        // 与浏览器一致：请求体是空 JSON 对象，Content-Type 不带 charset。
        Assert.Equal("{}", request.Body);
        Assert.Equal(2, request.ContentLength);
        Assert.Equal("application/json", request.ContentType);

        // 只发最少的一组头：不发 Accept，也不发 Sec-Fetch / client hints 这类脚本特征。
        Assert.Null(request.Header("Accept"));
        Assert.Null(request.Header("Sec-Fetch-Site"));

        Assert.Equal("web", request.Header("X-Client-Platform"));
        Assert.False(string.IsNullOrWhiteSpace(request.Header("User-Agent")));
        Assert.Equal("https://www.workbuddy.cn", request.Header("Origin"));
        Assert.Equal("https://www.workbuddy.cn/profile/plans-usage", request.Header("Referer"));
    }

    [Fact]
    public async Task Fetch_WithCachedSession_UsesUserAgentSavedByCapture()
    {
        const string SavedUserAgent =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) "
            + "Chrome/158.0.0.0 Safari/537.36 Edg/158.0.0.0";

        var store = new InMemorySecretStore();
        store.WriteString(
            SecretSlots.WorkBuddySession,
            $$"""{"cookieHeader":"sid=ok","baseUrl":"https://www.workbuddy.cn","userAgent":"{{SavedUserAgent}}"}""");

        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(SummaryJson));
        var provider = new WorkBuddyQuotaProvider(store, new HttpClient(handler));

        await provider.FetchAsync(
            new AiQuotaFetchContext(new AiQuotaSettings(), cdp: null, string.Empty, () => Now),
            TestRuntime.Token);

        // UA 必须用采集页面的真实值：服务端会按登录时的客户端特征校验，写死版本号容易 401。
        Assert.Equal(SavedUserAgent, Assert.Single(handler.Requests).Header("User-Agent"));
    }

    [Fact]
    public async Task Fetch_WithCachedSession_WhenRedirected_AbortsWithoutFollowing()
    {
        var store = new InMemorySecretStore();
        store.WriteString(
            SecretSlots.WorkBuddySession,
            """{"cookieHeader":"sid=ok","baseUrl":"https://www.workbuddy.cn"}""");

        var handler = new RecordingHttpMessageHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Found);
            response.Headers.Location = new Uri("https://elsewhere.example.com/landing");
            return response;
        });
        var provider = new WorkBuddyQuotaProvider(store, new HttpClient(handler));

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(new AiQuotaSettings(), cdp: null, string.Empty, () => Now),
            TestRuntime.Token);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("重定向", snapshot.ErrorMessage!, StringComparison.Ordinal);

        // 不跟随、不重试：带凭据的请求只能打一次。
        Assert.Equal(1, handler.CallCount);

        // 重定向不算会话失效，不能把凭据清掉。
        Assert.NotNull(store.ReadString(SecretSlots.WorkBuddySession));
    }

    [Fact]
    public async Task Fetch_FromBrowser_KeepsSameNameCookiesAcrossPathsInRfcOrder()
    {
        var store = new InMemorySecretStore();
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(MinimalSummaryJson));
        var provider = new WorkBuddyQuotaProvider(store, new HttpClient(handler));

        FakeCdpClient client = CreateUsagePageClient(
            new ChromiumCookie("theme", "light", ".workbuddy.cn", "/", true, true),
            new ChromiumCookie("sid", "v-root", ".workbuddy.cn", "/", true, true),
            new ChromiumCookie("sid", "v-billing", "www.workbuddy.cn", "/billing", true, true));

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(new AiQuotaSettings(), client, string.Empty, () => Now),
            TestRuntime.Token);

        Assert.True(snapshot.Succeeded);

        // 同名 Cookie 分属不同 Path 时都要保留：更具体的 /billing 排在 / 前面，
        // 而不是把短路径那条直接丢掉（丢掉会让服务端读到旧值）。
        AssertCookieHeader(
            StoredCookieHeader(store),
            ("sid", "v-billing"),
            ("sid", "v-root"),
            ("theme", "light"));

        AssertCookieHeader(
            Assert.Single(handler.Requests).Header("Cookie")!,
            ("sid", "v-billing"),
            ("sid", "v-root"),
            ("theme", "light"));
    }

    [Fact]
    public async Task Fetch_FromBrowser_PrefersExactHostOverParentDomainRegardlessOfOrder()
    {
        var store = new InMemorySecretStore();
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(MinimalSummaryJson));
        var provider = new WorkBuddyQuotaProvider(store, new HttpClient(handler));

        // 故意把通配父域放在前面：结果不能取决于 CDP 返回顺序。
        FakeCdpClient client = CreateUsagePageClient(
            new ChromiumCookie("sid", "v-parent", ".workbuddy.cn", "/", true, true),
            new ChromiumCookie("sid", "v-exact", "www.workbuddy.cn", "/", true, true));

        await provider.FetchAsync(
            new AiQuotaFetchContext(new AiQuotaSettings(), client, string.Empty, () => Now),
            TestRuntime.Token);

        AssertCookieHeader(StoredCookieHeader(store), ("sid", "v-exact"), ("sid", "v-parent"));
    }

    [Fact]
    public async Task Fetch_FromBrowser_DropsExpiredCookies()
    {
        var store = new InMemorySecretStore();
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(MinimalSummaryJson));
        var provider = new WorkBuddyQuotaProvider(store, new HttpClient(handler));

        double past = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        double future = new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();

        FakeCdpClient client = CreateUsagePageClient(
            new ChromiumCookie("sid", "v-stale", ".workbuddy.cn", "/", true, true, past),
            new ChromiumCookie("sid", "v-live", ".workbuddy.cn", "/", true, true, future),
            new ChromiumCookie("theme", "light", ".workbuddy.cn", "/", true, true, ChromiumCookie.SessionCookieExpires));

        await provider.FetchAsync(
            new AiQuotaFetchContext(new AiQuotaSettings(), client, string.Empty, () => Now),
            TestRuntime.Token);

        AssertCookieHeader(StoredCookieHeader(store), ("sid", "v-live"), ("theme", "light"));
    }

    [Fact]
    public async Task Fetch_FromBrowser_DebugLog_ListsCookieEntriesButNeverValues()
    {
        string directory = Path.Combine(Path.GetTempPath(), "PawlandTests", Guid.NewGuid().ToString("N"));
        var log = new Log(directory, LogLevel.Debug);

        try
        {
            var store = new InMemorySecretStore();
            var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(MinimalSummaryJson));
            var provider = new WorkBuddyQuotaProvider(store, new HttpClient(handler), log);

            FakeCdpClient client = CreateUsagePageClient(
                new ChromiumCookie("sid", FakeCookieValue, ".workbuddy.cn", "/billing", true, true));

            await provider.FetchAsync(
                new AiQuotaFetchContext(new AiQuotaSettings(), client, string.Empty, () => Now),
                TestRuntime.Token);

            string text = string.Join(
                "\n",
                Directory.GetFiles(directory).Select(File.ReadAllText));

            // 名称、路径、值长度要能定位问题。
            Assert.Contains("sid@workbuddy.cn/billing", text, StringComparison.Ordinal);
            Assert.Contains($":{FakeCookieValue.Length}", text, StringComparison.Ordinal);

            // 值一律不落盘。
            Assert.DoesNotContain(FakeCookieValue, text, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Fetch_FromBrowser_WhenCredentialCannotBePersisted_LogsError()
    {
        string directory = Path.Combine(Path.GetTempPath(), "PawlandTests", Guid.NewGuid().ToString("N"));
        var log = new Log(directory, LogLevel.Error);
        var store = new WriteFailingSecretStore();

        try
        {
            var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(MinimalSummaryJson));
            var provider = new WorkBuddyQuotaProvider(store, new HttpClient(handler), log);

            FakeCdpClient client = CreateUsagePageClient(
                new ChromiumCookie("sid", "v-live", ".workbuddy.cn", "/", true, true));

            AiQuotaSnapshot snapshot = await provider.FetchAsync(
                new AiQuotaFetchContext(new AiQuotaSettings(), client, string.Empty, () => Now),
                TestRuntime.Token);

            // 本次仍能用纯 HTTP 刷新拿到数据，但落盘失败必须留痕，否则下次后台刷新 401 会完全无感。
            Assert.True(snapshot.Succeeded);
            Assert.True(store.WriteAttempted);

            string text = string.Join("\n", Directory.GetFiles(directory).Select(File.ReadAllText));
            Assert.Contains("未能写入凭据槽位", text, StringComparison.Ordinal);
            Assert.DoesNotContain("v-live", text, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    /// <summary>构造一个已经打开 WorkBuddy 用量页的 CDP 桩，脚本结果固定为成功返回。</summary>
    /// <param name="cookies">浏览器返回的 Cookie。</param>
    private static FakeCdpClient CreateUsagePageClient(params ChromiumCookie[] cookies)
    {
        var client = new FakeCdpClient();
        client.Targets.Add(new ChromiumTargetInfo("t1", "page", WorkBuddyQuotaProvider.UsagePageUrl, "用量"));
        client.Cookies.AddRange(cookies);
        client.EvaluateHandler = expression => expression.Contains("fetch(", StringComparison.Ordinal)
            ? ChromiumEvaluationResult.Success(PageFetchResultJson)
            : ChromiumEvaluationResult.Success("""{"text":""}""");

        return client;
    }

    /// <summary>读出已保存会话里的 <c>Cookie</c> 头值。</summary>
    /// <param name="store">凭据存储。</param>
    private static string StoredCookieHeader(InMemorySecretStore store)
    {
        string? session = store.ReadString(SecretSlots.WorkBuddySession);
        Assert.NotNull(session);

        using JsonDocument document = JsonDocument.Parse(session);
        return document.RootElement.GetProperty("cookieHeader").GetString() ?? string.Empty;
    }

    /// <summary>逐条比较 <c>Cookie</c> 头的名称与顺序。</summary>
    /// <remarks>
    /// 刻意用布尔断言而不是字符串相等：相等断言失败时会把两侧的 Cookie 值打进测试输出，
    /// 而项目红线要求任何日志与测试输出里都不出现 Cookie 值（哪怕是虚构值）。
    /// </remarks>
    /// <param name="header">实际拼接出的请求头值。</param>
    /// <param name="expected">期望的名称与取值，按应发送的顺序排列。</param>
    private static void AssertCookieHeader(string header, params (string Name, string Value)[] expected)
    {
        string[] pairs = header.Split("; ", StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(expected.Length, pairs.Length);

        for (int index = 0; index < expected.Length; index++)
        {
            bool matched = string.Equals(
                pairs[index],
                $"{expected[index].Name}={expected[index].Value}",
                StringComparison.Ordinal);

            Assert.True(matched, $"第 {index + 1} 条 Cookie 的名称或顺序与预期不符。");
        }
    }
}
