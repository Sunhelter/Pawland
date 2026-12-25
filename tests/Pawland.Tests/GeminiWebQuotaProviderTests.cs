using System.Net;
using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;

namespace Pawland.Tests;

/// <summary>
/// Gemini Web 额度源的测试（ADR-0008）：只覆盖 GraphQL 响应的纯函数解析与会话失效分类。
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
        Assert.Equal("demo.user@gmail.com", snapshot.AccountLabel);
        Assert.Equal(2, snapshot.Windows.Count);

        // 0–1 的已用比例换算成剩余百分比：1 - 0.07 = 93%。
        Assert.Equal("5 小时", snapshot.Windows[0].Label);
        Assert.Equal(93.0, snapshot.Windows[0].RemainingPercent!.Value, 6);
        Assert.Equal(new DateTimeOffset(2026, 12, 2, 15, 36, 0, TimeSpan.FromHours(8)), snapshot.Windows[0].ResetsAt);
        Assert.Equal(TimeSpan.FromHours(7) + TimeSpan.FromMinutes(36), snapshot.Windows[0].ResetCountdown);
        Assert.Equal(ResetTimePrecision.Second, snapshot.Windows[0].ResetPrecision);

        Assert.Equal("每周", snapshot.Windows[1].Label);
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
        Assert.Equal("每周", window.Label);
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
    [InlineData("TIER2", "AI Ultra")]
    [InlineData("TIER_2", "AI Ultra")]
    [InlineData("GOOGLE_ONE_AI_ULTRA", "AI Ultra")]
    [InlineData("TIER1", "AI Pro")]
    [InlineData("TIER_1", "AI Pro")]
    [InlineData("google_ai_pro", "AI Pro")]
    [InlineData("AI_PLUS", "AI Plus")]
    [InlineData("FREE", "")]
    [InlineData("", "")]
    public void ParseGraphQlResponse_MapsSubscriptionTierToPlanName(string tier, string expected)
    {
        string body = """
            [{"data":{"viewer":{"rpcs":{"getUsageInfo":{"subscriptionTier":"__TIER__","pools":[
              {"poolId":"GXU_FIVE_HOURLY","gxu":{"percentageUsed":0.1}}
            ]}}}}}]
            """.Replace("__TIER__", tier, StringComparison.Ordinal);

        GeminiGraphQlResult result = GeminiWebQuotaProvider.ParseGraphQlResponse(body, HttpStatusCode.OK, null, Now);

        Assert.True(result.Snapshot.Succeeded);
        Assert.Equal(expected, result.Snapshot.PlanName);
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
        // 登录失效时接口返回登录页 HTML 而非 JSON，必须判定为登录失效而非接口结构变更。
        GeminiGraphQlResult result = GeminiWebQuotaProvider.ParseGraphQlResponse(
            "<!doctype html><html><body>Sign in</body></html>",
            HttpStatusCode.OK,
            null,
            Now);

        Assert.Equal(GeminiSessionState.Expired, result.State);
        Assert.False(result.Snapshot.Succeeded);
        Assert.Contains("网页登录已失效", result.Snapshot.ErrorMessage!, StringComparison.Ordinal);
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
        Assert.Contains("网页登录已失效", result.Snapshot.ErrorMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public void ParseGraphQlResponse_WhenGraphQlStatus7_ReportsPermissionDenied()
    {
        GeminiGraphQlResult result = GeminiWebQuotaProvider.ParseGraphQlResponse(
            """[{"errors":[{"message":"denied","extensions":{"status":{"code":7}}}]}]""",
            HttpStatusCode.OK,
            null,
            Now);

        // 无权限与登录失效不同，不能清除仍有效的会话。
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
}
