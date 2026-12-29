using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;

namespace Pawland.Tests;

/// <summary>
/// Antigravity Web 额度源的测试（ADR-0008）：只覆盖额度汇总响应的纯函数解析。
/// 响应样本沿用真实接口返回结构并已脱敏（不含账号信息）。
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
        Assert.Equal(AntigravityWebQuotaProvider.FiveHourLabel, snapshot.Windows[0].Label);
        Assert.Equal(91.961884, snapshot.Windows[0].RemainingPercent!.Value, 6);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1796219292), snapshot.Windows[0].ResetsAt);
        Assert.Equal(ResetTimePrecision.Second, snapshot.Windows[0].ResetPrecision);

        Assert.Equal(AntigravityWebQuotaProvider.WeeklyLabel, snapshot.Windows[1].Label);
        Assert.Equal(91.405976, snapshot.Windows[1].RemainingPercent!.Value, 6);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1796722809), snapshot.Windows[1].ResetsAt);

        // 只有比例、没有重置信息的那一条（5 小时排在同组每周之前）：剩余 100%，重置字段留空。
        Assert.Equal("Claude and GPT models", snapshot.Windows[2].Group);
        Assert.Equal(AntigravityWebQuotaProvider.FiveHourLabel, snapshot.Windows[2].Label);
        Assert.Equal(100.0, snapshot.Windows[2].RemainingPercent!.Value, 6);
        Assert.Null(snapshot.Windows[2].ResetsAt);
        Assert.Null(snapshot.Windows[2].ResetCountdown);
        Assert.Equal(ResetTimePrecision.Unknown, snapshot.Windows[2].ResetPrecision);

        Assert.Equal("Claude and GPT models", snapshot.Windows[3].Group);
        Assert.Equal(AntigravityWebQuotaProvider.WeeklyLabel, snapshot.Windows[3].Label);
        Assert.Equal(34.84154, snapshot.Windows[3].RemainingPercent!.Value, 6);
    }

    [Fact]
    public void ParseQuotaSummary_NormalizesUnknownPeriodAndStripsRemainingSuffix()
    {
        AiQuotaSnapshot snapshot = AntigravityWebQuotaProvider.ParseQuotaSummary(
            """[[[null,[[[["a","Weekly Limit Remaining",null,0.8],["b","Five Hour Limit Remaining","",0.7],["c","Daily Limit Remaining","daily",0.6]],"Gemini Models"]],"note"]]]""",
            Now);

        Assert.True(snapshot.Succeeded, snapshot.ErrorMessage);
        Assert.Equal(3, snapshot.Windows.Count);
        Assert.Equal(AntigravityWebQuotaProvider.FiveHourLabel, snapshot.Windows[0].Label);
        Assert.Equal(AntigravityWebQuotaProvider.WeeklyLabel, snapshot.Windows[1].Label);
        Assert.Equal("Daily Limit", snapshot.Windows[2].Label);
    }

    [Fact]
    public void ParseQuotaSummary_WhenResetAlreadyPassed_LeavesCountdownEmpty()
    {
        // 样本的重置时刻都在将来；此处将重置时刻移至过去，倒计时不应出现负值。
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
