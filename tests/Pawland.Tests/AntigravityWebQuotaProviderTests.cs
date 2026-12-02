using Pawland.Core.AiQuota.Cdp;
using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;
using Pawland.Core.Security;
using Pawland.Core.Settings;

namespace Pawland.Tests;

/// <summary>
/// Antigravity Web 额度源的测试：分组额度窗口、周 / 5 小时百分比与倒计时解析（ADR-0007）。
/// </summary>
public sealed class AntigravityWebQuotaProviderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 8, 0, 0, TimeSpan.FromHours(8));

    private const string PanelText =
        """
        Settings
        Models & Usage
        Google AI Pro
        Gemini Models
        Weekly Limit Remaining
        74%
        Resets in 2 days
        Five Hour Limit Remaining
        12%
        Resets in 3 hours
        Claude and GPT models
        Weekly Limit Remaining
        45%
        Resets in 1 day
        Five Hour Limit Remaining
        8%
        Resets in 5 hours
        """;

    [Fact]
    public void ParseUsagePanelText_ReadsGroupedWindows()
    {
        AiQuotaSnapshot snapshot = AntigravityWebQuotaProvider.ParseUsagePanelText(PanelText, Now);

        Assert.True(snapshot.Succeeded);
        Assert.Equal(AiQuotaProviderKind.AntigravityWeb, snapshot.Provider);
        Assert.Equal("Google AI Pro", snapshot.PlanName);
        Assert.Equal(4, snapshot.Windows.Count);

        Assert.Equal("Gemini Models", snapshot.Windows[0].Group);
        Assert.Equal("每周", snapshot.Windows[0].Label);
        Assert.Equal(74.0, snapshot.Windows[0].RemainingPercent!.Value, 6);
        Assert.Equal(Now.AddDays(2), snapshot.Windows[0].ResetsAt);

        Assert.Equal("Gemini Models", snapshot.Windows[1].Group);
        Assert.Equal("5 小时", snapshot.Windows[1].Label);
        Assert.Equal(12.0, snapshot.Windows[1].RemainingPercent!.Value, 6);
        Assert.Equal(Now.AddHours(3), snapshot.Windows[1].ResetsAt);

        Assert.Equal("Claude and GPT models", snapshot.Windows[2].Group);
        Assert.Equal(45.0, snapshot.Windows[2].RemainingPercent!.Value, 6);

        Assert.Equal("Claude and GPT models", snapshot.Windows[3].Group);
        Assert.Equal("5 小时", snapshot.Windows[3].Label);
        Assert.Equal(8.0, snapshot.Windows[3].RemainingPercent!.Value, 6);
        Assert.Equal(Now.AddHours(5), snapshot.Windows[3].ResetsAt);
    }

    [Fact]
    public void ParseUsagePanelText_SingleLineLayout_CarriesGroupAndCountdown()
    {
        AiQuotaSnapshot snapshot = AntigravityWebQuotaProvider.ParseUsagePanelText(
            """
            Gemini Models
            Weekly Limit Remaining 74% (Resets in 2 days)
            Five Hour Limit Remaining 12% (Resets in 3 hours)
            """,
            Now);

        Assert.True(snapshot.Succeeded);
        Assert.Equal(2, snapshot.Windows.Count);
        Assert.Equal(74.0, snapshot.Windows[0].RemainingPercent!.Value, 6);
        Assert.Equal(Now.AddDays(2), snapshot.Windows[0].ResetsAt);
        Assert.Equal("5 小时", snapshot.Windows[1].Label);
    }

    [Fact]
    public void ParseUsagePanelText_ConvertsUsedPercentToRemaining()
    {
        AiQuotaSnapshot snapshot = AntigravityWebQuotaProvider.ParseUsagePanelText(
            """
            Gemini Models
            Weekly Limit
            Used 30%
            """,
            Now);

        Assert.True(snapshot.Succeeded);
        Assert.Equal(70.0, Assert.Single(snapshot.Windows).RemainingPercent!.Value, 6);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Antigravity\nSettings\nAbout")]
    public void ParseUsagePanelText_WithoutQuota_ReturnsFailure(string text)
    {
        AiQuotaSnapshot snapshot = AntigravityWebQuotaProvider.ParseUsagePanelText(text, Now);

        Assert.False(snapshot.Succeeded);
        Assert.Empty(snapshot.Windows);
        Assert.Contains("Models & Usage", snapshot.ErrorMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Fetch_WithOpenRemotePage_ReadsPanel()
    {
        var client = new FakeCdpClient();
        client.Targets.Add(new ChromiumTargetInfo("t1", "page", "https://antigravity.google.com/remote", "Antigravity"));
        client.EvaluationResult = ChromiumEvaluationResult.Success(
            """{"text":"Gemini Models\nWeekly Limit Remaining\n74%\n"}""");

        var provider = new AntigravityWebQuotaProvider();

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(new AiQuotaSettings { AntigravityWebEnabled = true }, client, string.Empty, () => Now),
            TestRuntime.Token);

        Assert.True(snapshot.Succeeded);
        QuotaWindow window = Assert.Single(snapshot.Windows);
        Assert.Equal("Gemini Models", window.Group);
        Assert.Equal(74.0, window.RemainingPercent!.Value, 6);
        Assert.Equal(1, client.AttachCount);
        Assert.Equal(1, client.DetachCount);
    }

    [Fact]
    public async Task Fetch_WhenRemotePageNotOpen_ReturnsPanelGuidance()
    {
        var client = new FakeCdpClient();
        client.Targets.Add(new ChromiumTargetInfo("t1", "page", "https://antigravity.google.com/settings", "Settings"));

        var provider = new AntigravityWebQuotaProvider();

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(new AiQuotaSettings(), client, string.Empty, () => Now),
            TestRuntime.Token);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("antigravity.google.com/remote", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.Equal(0, client.AttachCount);
    }

    [Fact]
    public async Task Fetch_WithoutBrowser_ReturnsRemoteDebuggingGuidance()
    {
        var provider = new AntigravityWebQuotaProvider();

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(new AiQuotaSettings(), cdp: null, "未找到远程调试端口。", () => Now),
            TestRuntime.Token);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("Models & Usage", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.Contains("edge://inspect", snapshot.ErrorMessage!, StringComparison.Ordinal);
    }
}
