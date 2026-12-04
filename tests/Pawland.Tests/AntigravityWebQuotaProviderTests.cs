using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;

namespace Pawland.Tests;

/// <summary>
/// Antigravity Web 额度源的测试（ADR-0008）：只覆盖额度汇总响应的纯函数解析。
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
}
