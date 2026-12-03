using System.Net;
using Pawland.Core.AiQuota.Cdp;
using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;
using Pawland.Core.Security;
using Pawland.Core.Settings;

namespace Pawland.Tests;

/// <summary>
/// Antigravity Web 额度源的测试（ADR-0007 变更记录）：纯 HTTP 复放的认证头、响应解析、
/// 会话失效清槽，以及「后台不连 CDP / 显式连接才连一次」两条路径。
/// 响应样本取自 2026-12-02 与真实接口联调得到的脱敏数据（不含账号信息）。
/// </summary>
public sealed class AntigravityWebQuotaProviderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 8, 0, 0, TimeSpan.FromHours(8));

    /// <summary>真实响应的核心结构：两组、每周 + 5 小时、剩余比例 0–1、重置时刻是 Unix 秒。</summary>
    private const string QuotaBody =
        """[[[null,[[[["gemini-weekly","Weekly Limit Remaining","weekly",0.91405976,null,["1796722809"],"You have used some of your weekly limit, it will fully refresh in 5 days, 20 hours."],["gemini-5h","Five Hour Limit Remaining","5h",0.91961884,null,["1796219292"],"You have used some of your 5-hour limit, it will fully refresh in 50 minutes."]],"Gemini Models","Models within this group: Gemini 4 Neon, Gemini 4 Carbon, Gemini 4 Hydrogen, Orchestrator (Neon), Orchestrator (Carbon), Orchestrator (Argon)"],[[["3p-weekly","Weekly Limit Remaining","weekly",0.3484154,null,["1796315006"],"You have used some of your weekly limit, it will fully refresh in 1 day, 3 hours."],["3p-5h","Five Hour Limit Remaining","5h",1]],"Claude and GPT models","Models within this group: Claude Opus 5.5, Claude Sonnet 5.5"]],"Within each group, models share a weekly limit and a 5-hour limit."]]]""";

    [Fact]
    public void ParseQuotaSummary_ReadsGroupedWindowsAndResets()
    {
        AiQuotaSnapshot snapshot = AntigravityWebQuotaProvider.ParseQuotaSummary(QuotaBody, Now);

        Assert.True(snapshot.Succeeded, snapshot.ErrorMessage);
        Assert.Equal(AiQuotaProviderKind.AntigravityWeb, snapshot.Provider);
        Assert.Equal(4, snapshot.Windows.Count);

        Assert.Equal("Gemini Models", snapshot.Windows[0].Group);
        Assert.Equal("Weekly Limit Remaining", snapshot.Windows[0].Label);
        Assert.Equal(91.405976, snapshot.Windows[0].RemainingPercent!.Value, 6);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1796722809), snapshot.Windows[0].ResetsAt);
        Assert.Equal(ResetTimePrecision.Second, snapshot.Windows[0].ResetPrecision);

        Assert.Equal("Five Hour Limit Remaining", snapshot.Windows[1].Label);
        Assert.Equal(91.961884, snapshot.Windows[1].RemainingPercent!.Value, 6);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1796219292), snapshot.Windows[1].ResetsAt);

        Assert.Equal("Claude and GPT models", snapshot.Windows[2].Group);
        Assert.Equal(34.84154, snapshot.Windows[2].RemainingPercent!.Value, 6);

        // 只有比例、没有重置信息的那一条：剩余 100%，重置字段留空。
        Assert.Equal("Five Hour Limit Remaining", snapshot.Windows[3].Label);
        Assert.Equal(100.0, snapshot.Windows[3].RemainingPercent!.Value, 6);
        Assert.Null(snapshot.Windows[3].ResetsAt);
        Assert.Null(snapshot.Windows[3].ResetCountdown);
        Assert.Equal(ResetTimePrecision.Unknown, snapshot.Windows[3].ResetPrecision);
    }

    [Fact]
    public void ParseQuotaSummary_WhenResetAlreadyPassed_LeavesCountdownEmpty()
    {
        // 联调样本的重置时刻都在将来；这里把重置时刻挪到过去，倒计时不能出现负值。
        AiQuotaSnapshot snapshot = AntigravityWebQuotaProvider.ParseQuotaSummary(
            """[[[null,[[[["gemini-5h","Five Hour Limit Remaining","5h",0.5,null,["1000000000"]]],"Gemini Models"]],"note"]]]""",
            Now);

        Assert.True(snapshot.Succeeded, snapshot.ErrorMessage);
        QuotaWindow window = Assert.Single(snapshot.Windows);
        Assert.Null(window.ResetCountdown);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1000000000), window.ResetsAt);
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{ broken")]
    [InlineData("[[[null,[]]]]")]
    [InlineData("[[[null,[[[\"x\",\"Weekly Limit Remaining\",\"weekly\"]]]]]]")]
    public void ParseQuotaSummary_WithoutUsableRows_ReturnsFailure(string json)
    {
        AiQuotaSnapshot snapshot = AntigravityWebQuotaProvider.ParseQuotaSummary(json, Now);

        Assert.False(snapshot.Succeeded);
        Assert.Empty(snapshot.Windows);
        Assert.False(string.IsNullOrWhiteSpace(snapshot.ErrorMessage));
    }

    [Fact]
    public void BuildAuthorizationHeader_UsesTimestampAndSapisid()
    {
        // SHA1("1796215924 SAPISID-VALUE https://antigravity.google.com")，三个前缀同值。
        const string digest = "1e35b01eb83f4222bd5c89eef4596821c0de7080";

        string header = AntigravityWebQuotaProvider.BuildAuthorizationHeader("SAPISID-VALUE", 1796215924);

        Assert.Equal(
            $"SAPISIDHASH 1796215924_{digest} "
            + $"SAPISID1PHASH 1796215924_{digest} "
            + $"SAPISID3PHASH 1796215924_{digest}",
            header,
            StringComparer.Ordinal);
    }

    [Fact]
    public void BuildAuthorizationHeader_WithoutSapisid_ReturnsEmpty()
    {
        Assert.Equal(string.Empty, AntigravityWebQuotaProvider.BuildAuthorizationHeader(null, 1));
        Assert.Equal(string.Empty, AntigravityWebQuotaProvider.BuildAuthorizationHeader("  ", 1));
    }

    [Fact]
    public void ExtractSapisid_ReadsFirstAvailableCookie()
    {
        Assert.Equal("abc", AntigravityWebQuotaProvider.ExtractSapisid("SID=1; SAPISID=abc; HSID=2"));
        Assert.Equal("v2", AntigravityWebQuotaProvider.ExtractSapisid("__Secure-3PAPISID=v2; SID=1"));
        Assert.Equal(string.Empty, AntigravityWebQuotaProvider.ExtractSapisid("SID=1; HSID=2"));
        Assert.Equal(string.Empty, AntigravityWebQuotaProvider.ExtractSapisid(null));
    }

    [Theory]
    [InlineData(".google.com", true)]
    [InlineData("google.com", true)]
    [InlineData(".antigravity.google.com", false)]
    [InlineData(".evil.com", false)]
    [InlineData("", false)]
    public void IsAllowedCookieDomain_OnlyGoogleMainDomain(string domain, bool expected)
    {
        Assert.Equal(expected, AntigravityWebQuotaProvider.IsAllowedCookieDomain(domain));
    }

    [Fact]
    public void BuildCookieHeader_DropsForeignDomains()
    {
        var cookies = new List<ChromiumCookie>
        {
            new("SID", "google-cookie", ".google.com", "/", true, true),
            new("SAPISID", "sapisid", ".google.com", "/", true, true),
            new("OTHER", "x", ".youtube.com", "/", true, true),
        };

        string header = AntigravityWebQuotaProvider.BuildCookieHeader(cookies);

        Assert.Contains("SID=google-cookie", header, StringComparison.Ordinal);
        Assert.Contains("SAPISID=sapisid", header, StringComparison.Ordinal);
        Assert.DoesNotContain("OTHER", header, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Fetch_WithSavedSession_CallsQuotaApiWithoutBrowser()
    {
        var store = new InMemorySecretStore();
        store.WriteString(
            SecretSlots.AntigravityWebSession,
            """{"cookieHeader":"SID=ok; SAPISID=sapisid; HSID=1","baseUrl":"https://antigravity.google.com/remote"}""");

        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(QuotaBody));
        var provider = new AntigravityWebQuotaProvider(store, new HttpClient(handler));
        var client = new FakeCdpClient();

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(
                new AiQuotaSettings { AntigravityWebEnabled = true },
                client,
                string.Empty,
                () => Now,
                allowInteractiveBrowserConnect: false),
            TestRuntime.Token);

        Assert.True(snapshot.Succeeded, snapshot.ErrorMessage);

        RecordedRequest request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("aicode.clients6.google.com", request.Uri.Host);
        Assert.Equal(AntigravityWebQuotaProvider.QuotaApiUrl, request.Uri.ToString());
        Assert.Equal("SID=ok; SAPISID=sapisid; HSID=1", request.Header("Cookie"));
        Assert.Equal("https://antigravity.google.com", request.Header("Origin"));
        Assert.Equal(AntigravityWebQuotaProvider.ApiKey, request.Header("X-Goog-Api-Key"));
        Assert.Equal("0", request.Header("X-Goog-AuthUser"));
        Assert.Equal("grpc-web-javascript/0.1", request.Header("X-User-Agent"));
        Assert.StartsWith("SAPISIDHASH ", request.Header("Authorization")!, StringComparison.Ordinal);

        // 后台路径：有会话就是纯 HTTP，不碰浏览器。
        Assert.Equal(0, client.AttachCount);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task Fetch_WhenSessionRejected_KeepsSlotWithoutBrowser(HttpStatusCode status)
    {
        var store = new InMemorySecretStore();
        store.WriteString(
            SecretSlots.AntigravityWebSession,
            """{"cookieHeader":"SID=stale; SAPISID=stale"}""");

        var handler = new RecordingHttpMessageHandler(_ => new HttpResponseMessage(status));
        var provider = new AntigravityWebQuotaProvider(store, new HttpClient(handler));
        var client = new FakeCdpClient();
        client.Targets.Add(new ChromiumTargetInfo("t1", "page", "https://antigravity.google.com/remote", "Antigravity"));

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

        // 后台不许因为这个失效去连浏览器，也不许悄悄删凭据。
        Assert.Contains("重新连接", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.DoesNotContain("刷新", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.NotNull(store.ReadString(SecretSlots.AntigravityWebSession));
        Assert.Equal(0, client.AttachCount);
    }

    [Fact]
    public async Task Fetch_WhenSessionLacksSapisid_KeepsSlotAndReportsReconnect()
    {
        var store = new InMemorySecretStore();
        store.WriteString(SecretSlots.AntigravityWebSession, """{"cookieHeader":"SID=only"}""");

        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(QuotaBody));
        var provider = new AntigravityWebQuotaProvider(store, new HttpClient(handler));

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(
                new AiQuotaSettings(),
                cdp: null,
                string.Empty,
                () => Now,
                allowInteractiveBrowserConnect: false),
            TestRuntime.Token);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("SAPISID", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.Contains("重新连接", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.DoesNotContain("刷新", snapshot.ErrorMessage!, StringComparison.Ordinal);

        // 缺字段也只是「这次用不了」，凭据等用户自己决定是否断开。
        Assert.NotNull(store.ReadString(SecretSlots.AntigravityWebSession));
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task Fetch_WhenRedirected_StopsWithoutLeakingCookie()
    {
        var store = new InMemorySecretStore();
        store.WriteString(
            SecretSlots.AntigravityWebSession,
            """{"cookieHeader":"SID=ok; SAPISID=sapisid"}""");

        var handler = new RecordingHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.Found)
        {
            Headers = { Location = new Uri("https://accounts.google.com/ServiceLogin") },
        });

        var provider = new AntigravityWebQuotaProvider(store, new HttpClient(handler));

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
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Fetch_WithoutSessionInBackground_ReportsMissingPageWithoutConnecting()
    {
        var client = new FakeCdpClient();
        client.Targets.Add(new ChromiumTargetInfo("t1", "page", "https://antigravity.google.com/remote", "Antigravity"));

        var provider = new AntigravityWebQuotaProvider(
            new InMemorySecretStore(),
            new HttpClient(new RecordingHttpMessageHandler(_ => HttpResponses.Json(QuotaBody))));

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(
                new AiQuotaSettings(),
                client,
                string.Empty,
                () => Now,
                allowInteractiveBrowserConnect: false),
            TestRuntime.Token);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("没有读到 Antigravity 页面会话", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.Equal(0, client.AttachCount);
    }

    [Fact]
    public async Task Fetch_WithOpenPageAndNoSession_CapturesCookiesOnceAndSaves()
    {
        var store = new InMemorySecretStore();
        var client = new FakeCdpClient();
        client.Targets.Add(new ChromiumTargetInfo(
            "t1",
            "page",
            "https://antigravity.google.com/remote/8ca601ac?project=a37bf733",
            "Antigravity"));
        client.Cookies.Add(new ChromiumCookie("SID", "google-cookie", ".google.com", "/", true, true));
        client.Cookies.Add(new ChromiumCookie("SAPISID", "sapisid", ".google.com", "/", true, true));
        client.Cookies.Add(new ChromiumCookie("YOUTUBE_TOKEN", "youtube-cookie", ".youtube.com", "/", true, true));

        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(QuotaBody));
        var provider = new AntigravityWebQuotaProvider(store, new HttpClient(handler));

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(
                new AiQuotaSettings { AntigravityWebEnabled = true },
                client,
                string.Empty,
                () => Now,
                allowInteractiveBrowserConnect: true),
            TestRuntime.Token);

        Assert.True(snapshot.Succeeded, snapshot.ErrorMessage);
        Assert.Equal(1, client.AttachCount);
        Assert.Equal(1, client.DetachCount);

        string? session = store.ReadString(SecretSlots.AntigravityWebSession);
        Assert.NotNull(session);
        Assert.Contains("SAPISID=sapisid", session, StringComparison.Ordinal);
        Assert.DoesNotContain("YOUTUBE_TOKEN", session, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Fetch_WithOpenPageButNoSapisid_ReturnsFailureWithoutSaving()
    {
        var store = new InMemorySecretStore();
        var client = new FakeCdpClient();
        client.Targets.Add(new ChromiumTargetInfo("t1", "page", "https://antigravity.google.com/remote", "Antigravity"));
        client.Cookies.Add(new ChromiumCookie("SID", "google-cookie", ".google.com", "/", true, true));

        var provider = new AntigravityWebQuotaProvider(
            store,
            new HttpClient(new RecordingHttpMessageHandler(_ => HttpResponses.Json(QuotaBody))));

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
        Assert.Null(store.ReadString(SecretSlots.AntigravityWebSession));
    }

    [Fact]
    public async Task Fetch_WhenRemotePageNotOpen_ReportsMissingPage()
    {
        var client = new FakeCdpClient();
        client.Targets.Add(new ChromiumTargetInfo("t1", "page", "https://antigravity.google.com/settings", "Settings"));

        var provider = new AntigravityWebQuotaProvider(
            new InMemorySecretStore(),
            new HttpClient(new RecordingHttpMessageHandler(_ => HttpResponses.Json(QuotaBody))));

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(
                new AiQuotaSettings(),
                client,
                string.Empty,
                () => Now,
                allowInteractiveBrowserConnect: true),
            TestRuntime.Token);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("没有读到 Antigravity 页面会话", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.Equal(0, client.AttachCount);
    }

    [Fact]
    public async Task Fetch_WithoutBrowser_ReportsDebugPortAndMissingPage()
    {
        var provider = new AntigravityWebQuotaProvider(
            new InMemorySecretStore(),
            new HttpClient(new RecordingHttpMessageHandler(_ => HttpResponses.Json(QuotaBody))));

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(new AiQuotaSettings(), cdp: null, "未找到远程调试端口。", () => Now),
            TestRuntime.Token);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("未找到远程调试端口", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.Contains("没有读到 Antigravity 页面会话", snapshot.ErrorMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public void Disconnect_ClearsSessionSlot()
    {
        var store = new InMemorySecretStore();
        store.WriteString(SecretSlots.AntigravityWebSession, """{"cookieHeader":"SID=1; SAPISID=2"}""");
        var provider = new AntigravityWebQuotaProvider(store, new HttpClient());

        provider.Disconnect();

        Assert.Null(store.ReadString(SecretSlots.AntigravityWebSession));
    }
}
