using System.Net;
using Pawland.Core.AiQuota.Cdp;
using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;
using Pawland.Core.Security;
using Pawland.Core.Settings;

namespace Pawland.Tests;

/// <summary>
/// WorkBuddy 额度源的测试：积分分组解析、缓存会话后台调用、401 后走 CDP 重新取会话（ADR-0007）。
/// </summary>
public sealed class WorkBuddyQuotaProviderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 8, 0, 0, TimeSpan.FromHours(8));

    private const string SummaryJson =
        """
        {
          "SubscriptionPackageName": "Pro 会员",
          "Packages": [
            { "PackageType": "plan_base", "Remaining": 1200, "Total": 2000, "ExpireAt": "2026-12-31T00:00:00+08:00" },
            { "PackageType": "addon", "Name": "加量包 A", "Remaining": 300, "Total": 500 }
          ],
          "CreditGroups": [
            { "GroupType": "plan_bonus", "RemainingCredit": 200, "TotalCredit": 400 },
            { "GroupType": "benefit", "RemainingCredit": 50 }
          ]
        }
        """;

    [Fact]
    public void ParseResourceSummary_GroupsPackagesAsCreditWindows()
    {
        AiQuotaSnapshot snapshot = WorkBuddyQuotaProvider.ParseResourceSummary(SummaryJson, Now);

        Assert.True(snapshot.Succeeded);
        Assert.Equal(AiQuotaProviderKind.WorkBuddy, snapshot.Provider);
        Assert.Equal("Pro 会员", snapshot.PlanName);
        Assert.Equal(4, snapshot.Windows.Count);

        Assert.Equal("套餐基础额度", snapshot.Windows[0].Label);
        Assert.Equal(1200.0, snapshot.Windows[0].RemainingAmount!.Value, 6);
        Assert.Equal(60.0, snapshot.Windows[0].RemainingPercent!.Value, 6);
        Assert.Equal("积分", snapshot.Windows[0].Unit);
        Assert.Equal(new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.FromHours(8)), snapshot.Windows[0].ResetsAt);

        Assert.Equal("加量包", snapshot.Windows[1].Label);
        Assert.Equal(60.0, snapshot.Windows[1].RemainingPercent!.Value, 6);

        Assert.Equal("加赠额度", snapshot.Windows[2].Label);
        Assert.Equal(50.0, snapshot.Windows[2].RemainingPercent!.Value, 6);

        Assert.Equal("赠送额度", snapshot.Windows[3].Label);
        Assert.Equal(50.0, snapshot.Windows[3].RemainingAmount!.Value, 6);
        Assert.Null(snapshot.Windows[3].RemainingPercent);
    }

    [Fact]
    public void ParseResourceSummary_UnwrapsDataEnvelopeAndUsedFields()
    {
        const string Json =
            """
            { "code": 0, "data": { "data": {}, "subscriptionPackageName": "Free",
              "packages": [ { "type": "plan_base", "used": 250, "total": 1000 } ] } }
            """;

        AiQuotaSnapshot snapshot = WorkBuddyQuotaProvider.ParseResourceSummary(Json, Now);

        Assert.True(snapshot.Succeeded);
        Assert.Equal("Free", snapshot.PlanName);
        Assert.Equal(750.0, Assert.Single(snapshot.Windows).RemainingAmount!.Value, 6);
        Assert.Equal(75.0, snapshot.Windows[0].RemainingPercent!.Value, 6);
    }

    [Fact]
    public void ParseResourceSummary_DeduplicatesRepeatedLabels()
    {
        const string Json =
            """
            { "Packages": [
                { "PackageType": "addon", "Remaining": 10 },
                { "PackageType": "addon", "Remaining": 5 } ] }
            """;

        AiQuotaSnapshot snapshot = WorkBuddyQuotaProvider.ParseResourceSummary(Json, Now);

        Assert.Equal("加量包", snapshot.Windows[0].Label);
        Assert.Equal("加量包 2", snapshot.Windows[1].Label);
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
    public void ParseUsagePageText_ReadsCreditAmounts()
    {
        AiQuotaSnapshot snapshot = WorkBuddyQuotaProvider.ParseUsagePageText(
            """
            当前套餐
            剩余积分 1,250
            加赠积分 300
            """,
            Now);

        Assert.True(snapshot.Succeeded);
        Assert.Equal(2, snapshot.Windows.Count);
        Assert.Equal("积分余额", snapshot.Windows[0].Label);
        Assert.Equal(1250.0, snapshot.Windows[0].RemainingAmount!.Value, 6);
        Assert.Equal("加赠额度", snapshot.Windows[1].Label);
        Assert.Equal(300.0, snapshot.Windows[1].RemainingAmount!.Value, 6);
    }

    [Fact]
    public void ParseUsagePageText_WithoutCreditInfo_ReturnsFailure()
    {
        AiQuotaSnapshot snapshot = WorkBuddyQuotaProvider.ParseUsagePageText("工作台\n最近任务", Now);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("plans-usage", snapshot.ErrorMessage!, StringComparison.Ordinal);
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
    public async Task Fetch_WhenCachedSessionExpired_ReextractsFromBrowser()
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
        client.EvaluateHandler = expression => expression.Contains("fetch(", StringComparison.Ordinal)
            ? ChromiumEvaluationResult.Success(
                """
                {"status":200,"body":"{\"SubscriptionPackageName\":\"Pro\",\"Packages\":[{\"PackageType\":\"plan_base\",\"Remaining\":900,\"Total\":1000}]}"}
                """)
            : ChromiumEvaluationResult.Success("""{"text":"剩余积分 900"}""");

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
    public async Task Fetch_WhenSessionExpiredAndNoBrowser_ReportsRelogin()
    {
        var store = new InMemorySecretStore();
        store.WriteString(
            SecretSlots.WorkBuddySession,
            """{"cookieHeader":"sid=stale","baseUrl":"https://www.workbuddy.cn"}""");

        var handler = new RecordingHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        var provider = new WorkBuddyQuotaProvider(store, new HttpClient(handler));

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(new AiQuotaSettings(), cdp: null, "未开启远程调试。", () => Now),
            TestRuntime.Token);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("会话已失效", snapshot.ErrorMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Fetch_WithoutSessionOrBrowser_ReturnsPageGuidance()
    {
        var provider = new WorkBuddyQuotaProvider(
            new InMemorySecretStore(),
            new HttpClient(new RecordingHttpMessageHandler(_ => HttpResponses.Json("{}"))));

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(new AiQuotaSettings(), cdp: null, "未开启远程调试。", () => Now),
            TestRuntime.Token);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("plans-usage", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.Contains("edge://inspect", snapshot.ErrorMessage!, StringComparison.Ordinal);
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
        Assert.Contains("plans-usage", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.Equal(0, client.AttachCount);
    }
}
