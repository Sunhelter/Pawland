using System.Globalization;
using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;

namespace Pawland.Tests;

/// <summary>
/// 双环时间刻度的周期进度推算：按标签识别周期，结合重置时刻或倒计时折算已流逝比例。
/// 周期未知、缺重置时刻、已过期或剩余时间超出周期时不给刻度。
/// </summary>
public sealed class QuotaCyclePaceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 10, 0, 0, TimeSpan.FromHours(8));

    [Fact]
    public void ElapsedPercent_RollingWindowUsesFiveHourCycle()
    {
        var window = new QuotaWindow
        {
            Label = "滚动 5 小时",
            RemainingPercent = 20.0,
            ResetsAt = Now.AddHours(1),
        };

        Assert.Equal(80.0, QuotaCyclePace.ElapsedPercent(window, Now)!.Value, 6);
    }

    [Fact]
    public void ElapsedPercent_RollingWindowWithoutHoursInLabel_DefaultsToFiveHours()
    {
        var window = new QuotaWindow
        {
            Label = "Five Hour Limit Remaining",
            RemainingPercent = 20.0,
            ResetsAt = Now.AddHours(1),
        };

        Assert.Equal(80.0, QuotaCyclePace.ElapsedPercent(window, Now)!.Value, 6);
    }

    [Fact]
    public void ElapsedPercent_RollingWindowReadsHoursFromLabel()
    {
        var window = new QuotaWindow
        {
            Label = "滚动 24 小时",
            RemainingPercent = 25.0,
            ResetsAt = Now.AddHours(6),
        };

        Assert.Equal(75.0, QuotaCyclePace.ElapsedPercent(window, Now)!.Value, 6);
    }

    [Fact]
    public void ElapsedPercent_WeeklyWindowUsesSevenDays()
    {
        var window = new QuotaWindow
        {
            Label = "每周",
            RemainingPercent = 50.0,
            ResetsAt = Now.AddDays(3.5),
        };

        Assert.Equal(50.0, QuotaCyclePace.ElapsedPercent(window, Now)!.Value, 6);
    }

    [Fact]
    public void ElapsedPercent_MonthlyWindowUsesThirtyDays()
    {
        var window = new QuotaWindow
        {
            Label = "每月",
            RemainingPercent = 50.0,
            ResetsAt = Now.AddDays(15),
        };

        Assert.Equal(50.0, QuotaCyclePace.ElapsedPercent(window, Now)!.Value, 6);
    }

    [Fact]
    public void ElapsedPercent_FallsBackToResetCountdown()
    {
        var window = new QuotaWindow
        {
            Label = "滚动 5 小时",
            RemainingPercent = 20.0,
            ResetCountdown = TimeSpan.FromHours(1),
        };

        Assert.Equal(80.0, QuotaCyclePace.ElapsedPercent(window, Now)!.Value, 6);
    }

    [Fact]
    public void ElapsedPercent_AtCycleStart_ReturnsZero()
    {
        var window = new QuotaWindow
        {
            Label = "每周",
            RemainingPercent = 100.0,
            ResetsAt = Now.AddDays(7),
        };

        Assert.Equal(0.0, QuotaCyclePace.ElapsedPercent(window, Now)!.Value, 6);
    }

    [Fact]
    public void ElapsedPercent_UnknownCycle_ReturnsNull()
    {
        var window = new QuotaWindow
        {
            Label = "账户余额",
            RemainingAmount = 24.5,
            Unit = "CNY",
            ResetsAt = Now.AddDays(1),
        };

        Assert.Null(QuotaCyclePace.ElapsedPercent(window, Now));
    }

    [Fact]
    public void ElapsedPercent_WithoutResetTime_ReturnsNull()
    {
        var window = new QuotaWindow { Label = "滚动 5 小时", RemainingPercent = 40.0 };

        Assert.Null(QuotaCyclePace.ElapsedPercent(window, Now));
    }

    [Fact]
    public void ElapsedPercent_ExpiredWindow_ReturnsNull()
    {
        var window = new QuotaWindow
        {
            Label = "滚动 5 小时",
            RemainingPercent = 0.0,
            ResetsAt = Now.AddMinutes(-1),
        };

        Assert.Null(QuotaCyclePace.ElapsedPercent(window, Now));
    }

    [Fact]
    public void ElapsedPercent_RemainingBeyondCycle_ReturnsNull()
    {
        // 剩余 6 小时超出 5 小时周期，说明周期或重置时刻不可信，不绘制假刻度。
        var window = new QuotaWindow
        {
            Label = "滚动 5 小时",
            RemainingPercent = 90.0,
            ResetsAt = Now.AddHours(6),
        };

        Assert.Null(QuotaCyclePace.ElapsedPercent(window, Now));
    }

    [Fact]
    public void ElapsedPercent_DailyWindowUsesTwentyFourHours()
    {
        var stitchDaily = new QuotaWindow
        {
            Label = StitchWebQuotaProvider.DailyCreditsLabel,
            RemainingPercent = 60.0,
            ResetsAt = Now.AddHours(6),
        };

        Assert.Equal(75.0, QuotaCyclePace.ElapsedPercent(stitchDaily, Now)!.Value, 6);
    }

    [Fact]
    public void Evaluate_CoversAllPaceLevelsAndBoundaryConditions()
    {
        // Exhausted：剩余 <= 0.5%（已用 >= 99.5%），即使缺重置时刻也返回 Exhausted。
        var exhaustedWithoutReset = new QuotaWindow
        {
            Label = StitchWebQuotaProvider.DailyCreditsLabel,
            RemainingPercent = 0.4,
        };
        QuotaCyclePaceInfo? exhaustedResult = QuotaCyclePace.Evaluate(exhaustedWithoutReset, Now);
        Assert.NotNull(exhaustedResult);
        Assert.Equal(QuotaPaceLevel.Exhausted, exhaustedResult.Value.Level);
        Assert.Null(exhaustedResult.Value.ElapsedPercent);
        Assert.Equal(99.6, exhaustedResult.Value.UsedPercent, 4);

        // Fast 规则一：delta >= 15（已用 75%，时间已过 50%，delta = +25）。
        var fastByDelta = new QuotaWindow
        {
            Label = "每周",
            RemainingPercent = 25.0,
            ResetsAt = Now.AddDays(3.5),
        };
        QuotaCyclePaceInfo? fastResult = QuotaCyclePace.Evaluate(fastByDelta, Now);
        Assert.NotNull(fastResult);
        Assert.Equal(QuotaPaceLevel.Fast, fastResult.Value.Level);
        Assert.Equal(TimeSpan.FromDays(7), fastResult.Value.PeriodDuration);
        Assert.Equal(TimeSpan.FromDays(3.5), fastResult.Value.ElapsedDuration);
        Assert.Equal(50.0, fastResult.Value.ElapsedPercent!.Value, 6);
        Assert.Equal(75.0, fastResult.Value.UsedPercent, 6);
        Assert.Equal(25.0, fastResult.Value.DeltaPercent!.Value, 6);

        // Fast 规则二：usedPercent >= 85 && delta >= 8（已用 88%，时间已过 78%，delta = +10）。
        var fastByHighUsage = new QuotaWindow
        {
            Label = "滚动 5 小时",
            RemainingPercent = 12.0,
            ResetsAt = Now.AddHours(1.1),
        };
        QuotaCyclePaceInfo? highUsageFast = QuotaCyclePace.Evaluate(fastByHighUsage, Now);
        Assert.NotNull(highUsageFast);
        Assert.Equal(QuotaPaceLevel.Fast, highUsageFast.Value.Level);

        // Relaxed：delta <= -20 && elapsedPercent >= 25（已用 20%，时间已过 50%，delta = -30）。
        var relaxed = new QuotaWindow
        {
            Label = "每月",
            RemainingPercent = 80.0,
            ResetsAt = Now.AddDays(15),
        };
        QuotaCyclePaceInfo? relaxedResult = QuotaCyclePace.Evaluate(relaxed, Now);
        Assert.NotNull(relaxedResult);
        Assert.Equal(QuotaPaceLevel.Relaxed, relaxedResult.Value.Level);

        // 周期刚起步（elapsed = 20% < 25%）即使 delta = -20 也判为 Balanced，不误报充裕。
        var earlyCycle = new QuotaWindow
        {
            Label = "滚动 5 小时",
            RemainingPercent = 100.0,
            ResetsAt = Now.AddHours(4),
        };
        QuotaCyclePaceInfo? earlyResult = QuotaCyclePace.Evaluate(earlyCycle, Now);
        Assert.NotNull(earlyResult);
        Assert.Equal(QuotaPaceLevel.Balanced, earlyResult.Value.Level);

        // Balanced：已用 65%，时间已过 60%，delta = +5。
        var balanced = new QuotaWindow
        {
            Label = "滚动 5 小时",
            RemainingPercent = 35.0,
            ResetsAt = Now.AddHours(2),
        };
        QuotaCyclePaceInfo? balancedResult = QuotaCyclePace.Evaluate(balanced, Now);
        Assert.NotNull(balancedResult);
        Assert.Equal(QuotaPaceLevel.Balanced, balancedResult.Value.Level);

        // 无周期时间进度且未用尽返回 null。
        Assert.Null(QuotaCyclePace.Evaluate(null, Now));
        Assert.Null(QuotaCyclePace.Evaluate(new QuotaWindow { Label = "今日积分", RemainingPercent = 80.0 }, Now));
        Assert.Null(QuotaCyclePace.Evaluate(new QuotaWindow { Label = "账户余额", RemainingAmount = 20.0 }, Now));
    }

    [Fact]
    public void FormatWindowElapsedDetail_FormatsHoursDaysAndFallbackResetText()
    {
        DateTimeOffset localBase = new(
            2026,
            12,
            11,
            10,
            0,
            0,
            TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 11, 10, 0, 0, DateTimeKind.Unspecified)));

        // 5 小时窗口：已过 3.5 / 5h (70%)，当日重置。
        DateTimeOffset fiveHourReset = localBase.AddHours(1.5);
        var fiveHour = new QuotaWindow
        {
            Label = "滚动 5 小时",
            RemainingPercent = 40.0,
            ResetsAt = fiveHourReset,
        };
        string expectedFiveHourClock = fiveHourReset.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
        Assert.Equal(
            $"已过 3.5 / 5h (70%) · {expectedFiveHourClock} 重置",
            AiQuotaSettingsText.FormatWindowElapsedDetail(fiveHour, localBase));

        // 7 天窗口：已过 3 / 7 天 (43%)，跨日重置。
        DateTimeOffset weeklyReset = localBase.AddDays(4);
        var weekly = new QuotaWindow
        {
            Label = "每周",
            RemainingPercent = 50.0,
            ResetsAt = weeklyReset,
        };
        string weeklyDetail = AiQuotaSettingsText.FormatWindowElapsedDetail(weekly, localBase);
        Assert.StartsWith("已过 3 / 7 天 (43%) · ", weeklyDetail, StringComparison.Ordinal);
        Assert.EndsWith(" 重置", weeklyDetail, StringComparison.Ordinal);

        // 无周期时长但有重置时刻：退回重置时间文案。
        var unknownWithReset = new QuotaWindow
        {
            Label = "自定义窗口",
            RemainingPercent = 50.0,
            ResetsAt = localBase.AddHours(2),
        };
        string expectedClock = localBase.AddHours(2).ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
        Assert.Equal($"{expectedClock} 重置", AiQuotaSettingsText.FormatWindowElapsedDetail(unknownWithReset, localBase));

        // 无周期时长也无重置时刻：返回空字符串。
        Assert.Equal(string.Empty, AiQuotaSettingsText.FormatWindowElapsedDetail(new QuotaWindow { Label = "今日积分", RemainingPercent = 80.0 }, localBase));
    }

    [Fact]
    public void FormatWindowAndCardPaceBadge_ProducesExpectedLabels()
    {
        var fastWeekly = new QuotaWindow
        {
            Label = "每周",
            RemainingPercent = 20.0,
            ResetsAt = Now.AddDays(3.5),
        };
        var balancedFiveHour = new QuotaWindow
        {
            Label = "滚动 5 小时",
            RemainingPercent = 55.0,
            ResetsAt = Now.AddHours(2.5),
        };
        var relaxedMonthly = new QuotaWindow
        {
            Label = "每月",
            RemainingPercent = 90.0,
            ResetsAt = Now.AddDays(15),
        };
        var fastFiveHour = new QuotaWindow
        {
            Label = "滚动 5 小时",
            RemainingPercent = 20.0,
            ResetsAt = Now.AddHours(3),
        };
        var exhaustedFiveHour = new QuotaWindow
        {
            Label = "滚动 5 小时",
            RemainingPercent = 0.0,
            ResetsAt = Now.AddHours(2),
        };

        // 单条明细徽章
        QuotaPaceBadge? fastBadge = AiQuotaSettingsText.FormatWindowPaceBadge(fastWeekly, Now);
        Assert.Equal(new QuotaPaceBadge("用量高于时间进度 · 建议省着用", QuotaPaceLevel.Fast), fastBadge);

        QuotaPaceBadge? relaxedBadge = AiQuotaSettingsText.FormatWindowPaceBadge(relaxedMonthly, Now);
        Assert.Equal(new QuotaPaceBadge("用量远低于时间 · 可放心多用", QuotaPaceLevel.Relaxed), relaxedBadge);

        QuotaPaceBadge? balancedBadge = AiQuotaSettingsText.FormatWindowPaceBadge(balancedFiveHour, Now);
        Assert.Equal(new QuotaPaceBadge("节奏均衡", QuotaPaceLevel.Balanced), balancedBadge);

        QuotaPaceBadge? exhaustedBadge = AiQuotaSettingsText.FormatWindowPaceBadge(exhaustedFiveHour, Now);
        Assert.Equal(new QuotaPaceBadge("已用尽 · 等待刷新", QuotaPaceLevel.Exhausted), exhaustedBadge);

        // 卡片总节奏徽章：周额度偏快
        var weeklyFastCard = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.GeminiWeb,
            Succeeded = true,
            Windows = [balancedFiveHour, fastWeekly],
        };
        Assert.Equal(
            new QuotaPaceBadge("周额度偏快", QuotaPaceLevel.Fast),
            AiQuotaSettingsText.FormatCardPaceBadge(weeklyFastCard, Now));

        // 卡片总节奏徽章：5 小时额度偏快
        var fiveHourFastCard = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.OpenCodeGo,
            Succeeded = true,
            Windows = [fastFiveHour, relaxedMonthly],
        };
        Assert.Equal(
            new QuotaPaceBadge("5 小时额度偏快", QuotaPaceLevel.Fast),
            AiQuotaSettingsText.FormatCardPaceBadge(fiveHourFastCard, Now));

        // 卡片总节奏徽章：月额度充裕 · 可多用
        var monthlyRelaxedCard = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.OpenCodeGo,
            Succeeded = true,
            Windows = [balancedFiveHour, relaxedMonthly],
        };
        Assert.Equal(
            new QuotaPaceBadge("月额度充裕 · 可多用", QuotaPaceLevel.Relaxed),
            AiQuotaSettingsText.FormatCardPaceBadge(monthlyRelaxedCard, Now));

        // 卡片总节奏徽章：Stitch 每日积分无重置时刻
        var stitchCard = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.StitchWeb,
            Succeeded = true,
            Windows =
            [
                new QuotaWindow
                {
                    Label = StitchWebQuotaProvider.DailyCreditsLabel,
                    RemainingPercent = 83.75,
                    UsedAmount = 65.0,
                    TotalAmount = 400.0,
                    Unit = StitchWebQuotaProvider.CreditsUnit,
                },
            ],
        };
        Assert.Equal(
            new QuotaPaceBadge("积分制 · 每日重置", QuotaPaceLevel.Unknown),
            AiQuotaSettingsText.FormatCardPaceBadge(stitchCard, Now));

        // 卡片总节奏徽章：已用尽优先级高于偏快
        var exhaustedCard = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.GeminiWeb,
            Succeeded = true,
            Windows = [exhaustedFiveHour, fastWeekly],
        };
        Assert.Equal(
            new QuotaPaceBadge("5 小时额度已用尽", QuotaPaceLevel.Exhausted),
            AiQuotaSettingsText.FormatCardPaceBadge(exhaustedCard, Now));

        // 失败快照不输出节奏徽章
        Assert.Null(AiQuotaSettingsText.FormatCardPaceBadge(new AiQuotaSnapshot { Succeeded = false }, Now));
    }

    [Fact]
    public void FormatCardPaceBadge_EnforcesStrictPeriodPriorityAndOmitsBalanced()
    {
        // Weekly fast (delta +25) vs 5h fast (delta +50) -> Weekly 优先级高于 5h
        var weeklyFast = new QuotaWindow
        {
            Label = "每周",
            RemainingPercent = 25.0,
            ResetsAt = Now.AddDays(3.5),
        };
        var strongerFiveHourFast = new QuotaWindow
        {
            Label = "滚动 5 小时",
            RemainingPercent = 10.0,
            ResetsAt = Now.AddHours(3),
        };
        var balancedWeekly = new QuotaWindow
        {
            Label = "每周",
            RemainingPercent = 50.0,
            ResetsAt = Now.AddDays(3.5),
        };
        var balancedFiveHour = new QuotaWindow
        {
            Label = "滚动 5 小时",
            RemainingPercent = 50.0,
            ResetsAt = Now.AddHours(2.5),
        };
        var relaxedWeekly = new QuotaWindow
        {
            Label = "每周",
            RemainingPercent = 85.0,
            ResetsAt = Now.AddDays(3.5),
        };
        var relaxedFiveHour = new QuotaWindow
        {
            Label = "滚动 5 小时",
            RemainingPercent = 90.0,
            ResetsAt = Now.AddHours(2),
        };
        var exhaustedWeekly = new QuotaWindow
        {
            Label = "每周",
            RemainingPercent = 0.0,
            ResetsAt = Now.AddDays(2),
        };
        var exhaustedFiveHour = new QuotaWindow
        {
            Label = "滚动 5 小时",
            RemainingPercent = 0.0,
            ResetsAt = Now.AddHours(1),
        };

        Assert.Equal(
            new QuotaPaceBadge("周额度偏快", QuotaPaceLevel.Fast),
            AiQuotaSettingsText.FormatCardPaceBadge(
                new AiQuotaSnapshot { Provider = AiQuotaProviderKind.GeminiWeb, Succeeded = true, Windows = [strongerFiveHourFast, weeklyFast] },
                Now));

        Assert.Equal(
            new QuotaPaceBadge("5 小时额度偏快", QuotaPaceLevel.Fast),
            AiQuotaSettingsText.FormatCardPaceBadge(
                new AiQuotaSnapshot { Provider = AiQuotaProviderKind.GeminiWeb, Succeeded = true, Windows = [balancedWeekly, strongerFiveHourFast] },
                Now));

        Assert.Equal(
            new QuotaPaceBadge("周额度充裕 · 可多用", QuotaPaceLevel.Relaxed),
            AiQuotaSettingsText.FormatCardPaceBadge(
                new AiQuotaSnapshot { Provider = AiQuotaProviderKind.GeminiWeb, Succeeded = true, Windows = [relaxedFiveHour, relaxedWeekly] },
                Now));

        Assert.Equal(
            new QuotaPaceBadge("5 小时额度充裕 · 可多用", QuotaPaceLevel.Relaxed),
            AiQuotaSettingsText.FormatCardPaceBadge(
                new AiQuotaSnapshot { Provider = AiQuotaProviderKind.GeminiWeb, Succeeded = true, Windows = [balancedWeekly, relaxedFiveHour] },
                Now));

        Assert.Null(
            AiQuotaSettingsText.FormatCardPaceBadge(
                new AiQuotaSnapshot { Provider = AiQuotaProviderKind.GeminiWeb, Succeeded = true, Windows = [balancedWeekly, balancedFiveHour] },
                Now));

        Assert.Equal(
            new QuotaPaceBadge("周额度已用尽", QuotaPaceLevel.Exhausted),
            AiQuotaSettingsText.FormatCardPaceBadge(
                new AiQuotaSnapshot { Provider = AiQuotaProviderKind.GeminiWeb, Succeeded = true, Windows = [exhaustedFiveHour, exhaustedWeekly] },
                Now));

        // Stitch 每日窗口有周期进度且均衡时，不回退到「积分制 · 每日重置」
        var stitchBalanced = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.StitchWeb,
            Succeeded = true,
            Windows =
            [
                new QuotaWindow
                {
                    Label = StitchWebQuotaProvider.DailyCreditsLabel,
                    RemainingPercent = 50.0,
                    ResetsAt = Now.AddHours(12),
                },
            ],
        };
        Assert.Null(AiQuotaSettingsText.FormatCardPaceBadge(stitchBalanced, Now));
    }

    [Fact]
    public void FormatCardPaceBadge_BalanceProviders_HighlightsExpiringSoonOnlyWhenPositive()
    {
        var workBuddyExpiring = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.WorkBuddy,
            Succeeded = true,
            Windows =
            [
                new QuotaWindow
                {
                    Label = WorkBuddyQuotaProvider.ExpiringSoonLabel,
                    RemainingAmount = 75.5,
                    Unit = WorkBuddyQuotaProvider.CreditUnit,
                    ResetsAt = Now.AddDays(3),
                },
                new QuotaWindow
                {
                    Label = WorkBuddyQuotaProvider.RemainingCreditsLabel,
                    RemainingAmount = 500.0,
                    Unit = WorkBuddyQuotaProvider.CreditUnit,
                },
            ],
        };
        Assert.Equal(
            new QuotaPaceBadge("7 天内过期 75.5分", QuotaPaceLevel.Fast),
            AiQuotaSettingsText.FormatCardPaceBadge(workBuddyExpiring, Now));

        var workBuddyZero = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.WorkBuddy,
            Succeeded = true,
            Windows =
            [
                new QuotaWindow
                {
                    Label = WorkBuddyQuotaProvider.ExpiringSoonLabel,
                    RemainingAmount = 0.0,
                    Unit = WorkBuddyQuotaProvider.CreditUnit,
                },
                new QuotaWindow
                {
                    Label = WorkBuddyQuotaProvider.RemainingCreditsLabel,
                    RemainingAmount = 500.0,
                    Unit = WorkBuddyQuotaProvider.CreditUnit,
                },
            ],
        };
        Assert.Null(AiQuotaSettingsText.FormatCardPaceBadge(workBuddyZero, Now));

        var billingExpiringWindow = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.AiStudioBillingWeb,
            Succeeded = true,
            Windows =
            [
                new QuotaWindow
                {
                    Label = AiStudioBillingWebQuotaProvider.AvailableBalanceLabel,
                    RemainingAmount = 40.0,
                    Unit = "$",
                    ResetsAt = Now.AddDays(3),
                },
                new QuotaWindow
                {
                    Label = AiStudioBillingWebQuotaProvider.ExpiringSoonLabel,
                    RemainingAmount = 8.0,
                    Unit = "$",
                    ResetsAt = Now.AddDays(3),
                },
            ],
        };
        Assert.Equal(
            new QuotaPaceBadge("7 天内过期 $8.00", QuotaPaceLevel.Fast),
            AiQuotaSettingsText.FormatCardPaceBadge(billingExpiringWindow, Now));

        var billingLater = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.AiStudioBillingWeb,
            Succeeded = true,
            Windows =
            [
                new QuotaWindow
                {
                    Label = AiStudioBillingWebQuotaProvider.AvailableBalanceLabel,
                    RemainingAmount = 40.0,
                    Unit = "$",
                    ResetsAt = Now.AddDays(15),
                },
            ],
        };
        Assert.Null(AiQuotaSettingsText.FormatCardPaceBadge(billingLater, Now));

        var deepSeek = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.DeepSeekWeb,
            Succeeded = true,
            Windows = [new QuotaWindow { Label = "充值余额", RemainingAmount = 50.0, Unit = "CNY" }],
        };
        Assert.Null(AiQuotaSettingsText.FormatCardPaceBadge(deepSeek, Now));
    }
}
