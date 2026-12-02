using Pawland.Core.AiQuota.Cdp;
using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;
using Pawland.Core.Security;
using Pawland.Core.Settings;

namespace Pawland.Tests;

/// <summary>
/// OpenCode Go 额度源的测试：结构化状态解析、页面文案兜底、动态组织匹配（ADR-0007）。
/// </summary>
public sealed class OpenCodeGoQuotaProviderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 8, 0, 0, TimeSpan.FromHours(8));

    [Fact]
    public void ParseStateJson_ReadsRollingWeeklyMonthly()
    {
        const string Json =
            """
            {
              "plan": "Go",
              "usage": {
                "rolling": { "remainingPercent": 0.82, "resetsAt": "2026-12-02T15:00:00Z" },
                "weekly": { "remaining_percent": 64, "resetsIn": "2 days" },
                "monthly": { "usedPercent": 59 }
              }
            }
            """;

        AiQuotaSnapshot snapshot = OpenCodeGoQuotaProvider.ParseStateJson(Json, Now);

        Assert.True(snapshot.Succeeded);
        Assert.Equal(AiQuotaProviderKind.OpenCodeGo, snapshot.Provider);
        Assert.Equal("Go", snapshot.PlanName);
        Assert.Equal(3, snapshot.Windows.Count);

        Assert.Equal("滚动额度", snapshot.Windows[0].Label);
        Assert.Equal(82.0, snapshot.Windows[0].RemainingPercent!.Value, 6);
        Assert.Equal(new DateTimeOffset(2026, 12, 2, 15, 0, 0, TimeSpan.Zero), snapshot.Windows[0].ResetsAt);

        Assert.Equal("每周", snapshot.Windows[1].Label);
        Assert.Equal(64.0, snapshot.Windows[1].RemainingPercent!.Value, 6);
        Assert.Equal("2 days", snapshot.Windows[1].ResetInText);
        Assert.Equal(Now.AddDays(2), snapshot.Windows[1].ResetsAt);

        Assert.Equal("每月", snapshot.Windows[2].Label);
        Assert.Equal(41.0, snapshot.Windows[2].RemainingPercent!.Value, 6);
    }

    [Fact]
    public void ParseStateJson_FindsNestedCycleObjects()
    {
        const string Json =
            """
            { "data": { "limits": [ { "weekly": { "remaining": 0.5 } }, { "monthly": { "remaining": 30 } } ] } }
            """;

        AiQuotaSnapshot snapshot = OpenCodeGoQuotaProvider.ParseStateJson(Json, Now);

        Assert.True(snapshot.Succeeded);
        Assert.Equal(2, snapshot.Windows.Count);
        Assert.Equal(50.0, snapshot.Windows[0].RemainingPercent!.Value, 6);
        Assert.Equal(30.0, snapshot.Windows[1].RemainingPercent!.Value, 6);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ broken")]
    [InlineData("{}")]
    [InlineData("{\"usage\":{}}")]
    public void ParseStateJson_WithoutCycleData_ReturnsFailure(string json)
    {
        AiQuotaSnapshot snapshot = OpenCodeGoQuotaProvider.ParseStateJson(json, Now);

        Assert.False(snapshot.Succeeded);
        Assert.Empty(snapshot.Windows);
        Assert.False(string.IsNullOrWhiteSpace(snapshot.ErrorMessage));
    }

    [Fact]
    public void ParsePageText_ReadsCyclesFromDomText()
    {
        AiQuotaSnapshot snapshot = OpenCodeGoQuotaProvider.ParsePageText(
            """
            Go usage
            Rolling
            82%
            Resets in 3 hours
            Weekly
            64%
            Resets in 2 days
            Monthly
            41%
            """,
            Now);

        Assert.True(snapshot.Succeeded);
        Assert.Equal(3, snapshot.Windows.Count);
        Assert.Equal("滚动额度", snapshot.Windows[0].Label);
        Assert.Equal(82.0, snapshot.Windows[0].RemainingPercent!.Value, 6);
        Assert.Equal(Now.AddHours(3), snapshot.Windows[0].ResetsAt);
        Assert.Equal("每周", snapshot.Windows[1].Label);
        Assert.Equal("每月", snapshot.Windows[2].Label);
    }

    [Fact]
    public async Task Fetch_WithOpenConsolePage_ParsesPageText()
    {
        var client = new FakeCdpClient();
        client.Targets.Add(new ChromiumTargetInfo("t1", "page", "https://opencode.ai/console/org_abc/go", "Go"));
        client.EvaluationResult = ChromiumEvaluationResult.Success(
            """{"state":"","text":"Rolling\n82%\nResets in 3 hours\nWeekly\n64%\n"}""");

        var provider = new OpenCodeGoQuotaProvider();

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(new AiQuotaSettings { OpenCodeGoEnabled = true }, client, string.Empty, () => Now),
            TestRuntime.Token);

        Assert.True(snapshot.Succeeded);
        Assert.Equal(2, snapshot.Windows.Count);
        Assert.Equal(1, client.AttachCount);
        Assert.Equal(1, client.DetachCount);
    }

    [Fact]
    public async Task Fetch_PrefersStructuredStateOverPageText()
    {
        var client = new FakeCdpClient();
        client.Targets.Add(new ChromiumTargetInfo("t1", "page", "https://opencode.ai/console/org_abc/go", "Go"));
        client.EvaluationResult = ChromiumEvaluationResult.Success(
            """{"state":"{\"weekly\":{\"remainingPercent\":12}}","text":"Weekly\n90%\n"}""");

        var provider = new OpenCodeGoQuotaProvider();

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(new AiQuotaSettings(), client, string.Empty, () => Now),
            TestRuntime.Token);

        Assert.True(snapshot.Succeeded);
        Assert.Equal(12.0, Assert.Single(snapshot.Windows).RemainingPercent!.Value, 6);
    }

    [Fact]
    public async Task Fetch_WithoutBrowser_ReturnsGuidance()
    {
        var provider = new OpenCodeGoQuotaProvider();

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(new AiQuotaSettings(), cdp: null, "未找到远程调试端口。", () => Now),
            TestRuntime.Token);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("未找到远程调试端口", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.Contains("edge://inspect", snapshot.ErrorMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Fetch_WithConfiguredUrlButOtherPageOpen_ReportsConfiguredUrl()
    {
        var settings = new AiQuotaSettings { OpenCodeConsoleUrl = "https://opencode.ai/console/my-team/go" };
        var client = new FakeCdpClient();
        client.Targets.Add(new ChromiumTargetInfo("t1", "page", "https://opencode.ai/console/other-team/go", "Go"));

        var provider = new OpenCodeGoQuotaProvider();

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(settings, client, string.Empty, () => Now),
            TestRuntime.Token);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("my-team", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.Equal(0, client.AttachCount);
    }

    [Fact]
    public async Task Fetch_WhenScriptFails_ReturnsFailure()
    {
        var client = new FakeCdpClient();
        client.Targets.Add(new ChromiumTargetInfo("t1", "page", "https://opencode.ai/console/org_abc/go", "Go"));
        client.EvaluationResult = ChromiumEvaluationResult.Failure("SyntaxError");

        var provider = new OpenCodeGoQuotaProvider();

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(new AiQuotaSettings(), client, string.Empty, () => Now),
            TestRuntime.Token);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("脚本执行失败", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.Equal(1, client.DetachCount);
    }
}
