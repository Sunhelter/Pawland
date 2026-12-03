using System.Net;
using Pawland.Core.AiQuota.Cdp;
using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;
using Pawland.Core.Security;
using Pawland.Core.Settings;

namespace Pawland.Tests;

/// <summary>
/// WorkBuddy 额度源的测试：积分分组解析、缓存会话后台调用、401 后走 CDP 重新取会话（ADR-0007）。
/// 响应样本的字段名与层级取自 2026-12-02 的真实接口返回，数值与积分包编码已替换为占位值。
/// </summary>
public sealed class WorkBuddyQuotaProviderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 8, 0, 0, TimeSpan.FromHours(8));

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
                {"status":200,"body":"{\"data\":{\"SubscriptionPackageName\":\"体验版\",\"CreditGroups\":[{\"Kind\":\"plan_base\",\"Name\":\"套餐基础积分\",\"CycleTotalCapacity\":\"1000\",\"CycleRemainCapacity\":\"900\"}]}}"}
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
}
