using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;

namespace Pawland.Tests;

/// <summary>
/// 收起态槽位与摘要的格式化（ADR-0007）：温度、百分比与 AI 单源轮播文本。
/// 未知与失败必须展示占位符或「未连接」，不能被写成 0%。
/// </summary>
public sealed class CapsuleSummaryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 14, 5, 0, TimeSpan.FromHours(8));

    [Theory]
    [InlineData(24.4, "24°")]
    [InlineData(24.5, "25°")]
    [InlineData(-0.5, "-1°")]
    public void FormatTemperature_RoundsAwayFromZero(double value, string expected)
        => Assert.Equal(expected, CapsuleSummary.FormatTemperature(value));

    [Fact]
    public void FormatTemperature_WithoutValue_UsesPlaceholder()
    {
        Assert.Equal(CapsuleSummary.TemperaturePlaceholder, CapsuleSummary.FormatTemperature(null));
        Assert.Equal(CapsuleSummary.TemperaturePlaceholder, CapsuleSummary.FormatTemperature(double.NaN));
    }

    [Theory]
    [InlineData(23.0, "23°C")]
    [InlineData(-0.5, "-1°C")]
    public void FormatCapsuleTemperature_AppendsCelsiusUnit(double value, string expected)
        => Assert.Equal(
            expected,
            CapsuleSummary.FormatCapsuleTemperature(new WeatherSnapshot { TemperatureCelsius = value }));

    [Fact]
    public void FormatCapsuleTemperature_WithoutValue_KeepsPlaceholder()
        => Assert.Equal("--°C", CapsuleSummary.FormatCapsuleTemperature(null));

    [Theory]
    [InlineData(83.6, "84%")]
    [InlineData(120.0, "100%")]
    [InlineData(-4.0, "0%")]
    public void FormatPercent_ClampsAndRounds(double value, string expected)
    {
        Assert.Equal(expected, CapsuleSummary.FormatPercent(value));
    }

    [Fact]
    public void FormatPercent_WithoutValue_UsesPlaceholder()
        => Assert.Equal(CapsuleSummary.PercentPlaceholder, CapsuleSummary.FormatPercent(null));

    [Fact]
    public void FormatAiSlot_WithoutSnapshot_UsesPlaceholder()
        => Assert.Equal(CapsuleSummary.AiPlaceholder, CapsuleSummary.FormatAiSlot(null));

    [Fact]
    public void FormatAiSlot_FailedWithoutData_ShowsNotConnected()
    {
        var snapshot = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.GeminiWeb,
            Succeeded = false,
            ErrorMessage = "未找到已登录的 Gemini 页面。",
        };

        Assert.Equal(CapsuleSummary.AiUnavailable, CapsuleSummary.FormatAiSlot(snapshot));
    }

    [Fact]
    public void FormatAiSlot_PercentageProvider_ShowsTightestUsedPercent()
    {
        var snapshot = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.GeminiWeb,
            Succeeded = true,
            FetchedAt = Now,
            Windows =
            [
                new QuotaWindow { Label = "当前用量", RemainingPercent = 63.0 },
                new QuotaWindow { Label = "每周限额", RemainingPercent = 28.4 },
            ],
        };

        // 最紧的窗口剩余 28.4%，即已用 71.6%，四舍五入为 72%。
        Assert.Equal("72%", CapsuleSummary.FormatAiSlot(snapshot));
    }

    [Fact]
    public void FormatAiSlot_WorkBuddyCredits_UsesAmountAndCreditUnit()
    {
        var snapshot = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.WorkBuddy,
            Succeeded = true,
            FetchedAt = Now,
            Windows =
            [
                new QuotaWindow { Label = "套餐基础积分", RemainingAmount = 0.0, Unit = "积分" },
                new QuotaWindow { Label = "平台奖励积分", RemainingAmount = 1280.0, Unit = "积分" },
            ],
        };

        Assert.Equal("1,280分", CapsuleSummary.FormatAiSlot(snapshot));

        BalanceSummary? summary = CapsuleSummary.ResolveBalanceSummary(snapshot);
        Assert.NotNull(summary);
        Assert.Equal(1280.0, summary.Value.Amount, 6);
        Assert.Equal("可用总积分", summary.Value.Label);
    }

    [Fact]
    public void ResolveBalanceSummary_WorkBuddy_ExcludesExpiringWindowFromTotalAndFormatsTooltip()
    {
        var snapshot = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.WorkBuddy,
            DisplayName = "WorkBuddy",
            Succeeded = true,
            FetchedAt = Now,
            Windows =
            [
                new QuotaWindow
                {
                    Label = WorkBuddyQuotaProvider.ExpiringSoonLabel,
                    RemainingAmount = 75.5,
                    TotalAmount = 200.0,
                    RemainingPercent = 37.75,
                    Unit = "积分",
                    ResetsAt = Now.AddDays(2),
                    ResetPrecision = ResetTimePrecision.Second,
                },
                new QuotaWindow
                {
                    Label = WorkBuddyQuotaProvider.RemainingCreditsLabel,
                    RemainingAmount = 1010.33,
                    TotalAmount = 2000.0,
                    RemainingPercent = 50.5165,
                    Unit = "积分",
                },
            ],
        };

        BalanceSummary? summary = CapsuleSummary.ResolveBalanceSummary(snapshot);
        Assert.NotNull(summary);
        Assert.Equal(1010.33, summary.Value.Amount, 6);
        Assert.Equal(75.5, summary.Value.ExpiringSoonAmount!.Value, 6);
        Assert.Equal("1010.33分", CapsuleSummary.FormatAiSlot(snapshot));

        string tooltip = CapsuleSummary.FormatAiTooltip(snapshot, Now);
        Assert.Contains("1010.33分", tooltip, StringComparison.Ordinal);
        Assert.Contains("7 天内过期 75.5分", tooltip, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatAiSlot_DeepSeekBalance_UsesCurrencySymbol()
    {
        var snapshot = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.DeepSeekWeb,
            Succeeded = true,
            FetchedAt = Now,
            Windows =
            [
                new QuotaWindow { Label = "充值余额", RemainingAmount = 24.5, Unit = "CNY" },
                new QuotaWindow { Label = "累计消费金额", RemainingAmount = 77.2, Unit = "CNY" },
            ],
        };

        Assert.Equal("¥24.5", CapsuleSummary.FormatAiSlot(snapshot));
    }

    [Fact]
    public void FormatAiSlot_FlowAndAiStudioBilling_UsesAmountNotPercentage()
    {
        var flow = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.GoogleFlowWeb,
            DisplayName = "Google Flow",
            Succeeded = true,
            FetchedAt = Now,
            Windows =
            [
                new QuotaWindow
                {
                    Label = GoogleFlowWebQuotaProvider.RemainingCreditsLabel,
                    RemainingAmount = 10050.0,
                    Unit = GoogleFlowWebQuotaProvider.CreditsUnit,
                },
            ],
        };
        Assert.Equal("10,050 点", CapsuleSummary.FormatAiSlot(flow));

        var billingWithCredit = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.AiStudioBillingWeb,
            DisplayName = "Gemini API",
            Succeeded = true,
            FetchedAt = Now,
            Windows =
            [
                new QuotaWindow
                {
                    Label = AiStudioBillingWebQuotaProvider.AvailableBalanceLabel,
                    RemainingAmount = 4.70,
                    UsedAmount = 5.30,
                    TotalAmount = 10.00,
                    RemainingPercent = 47.0,
                    Unit = "$",
                },
                new QuotaWindow
                {
                    Label = AiStudioBillingWebQuotaProvider.MonthlySpendLabel,
                    UsedAmount = 0.0,
                    Unit = "$",
                },
            ],
        };
        Assert.Equal("$4.70", CapsuleSummary.FormatAiSlot(billingWithCredit));

        var billingSpendOnly = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.AiStudioBillingWeb,
            DisplayName = "Gemini API",
            Succeeded = true,
            FetchedAt = Now,
            Windows =
            [
                new QuotaWindow
                {
                    Label = AiStudioBillingWebQuotaProvider.MonthlySpendLabel,
                    UsedAmount = 0.0,
                    Unit = "$",
                },
            ],
        };
        Assert.Equal("$0.00", CapsuleSummary.FormatAiSlot(billingSpendOnly));
    }

    [Fact]
    public void ResolveBalanceSummary_AiStudioBillingWeb_ResolvesAvailableBalanceAndCarriesExpiring()
    {
        var unified = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.AiStudioBillingWeb,
            DisplayName = "Gemini API",
            Succeeded = true,
            FetchedAt = Now,
            Windows =
            [
                new QuotaWindow
                {
                    Label = AiStudioBillingWebQuotaProvider.ExpiringSoonLabel,
                    RemainingAmount = 8.0,
                    TotalAmount = 10.0,
                    Unit = "$",
                    ResetsAt = Now.AddDays(3),
                },
                new QuotaWindow
                {
                    Label = AiStudioBillingWebQuotaProvider.AvailableBalanceLabel,
                    RemainingAmount = 45.0,
                    TotalAmount = 55.0,
                    RemainingPercent = 81.8182,
                    Unit = "$",
                },
                new QuotaWindow
                {
                    Label = AiStudioBillingWebQuotaProvider.OtherCreditsLabel,
                    RemainingAmount = 300.0,
                    Unit = "$",
                },
            ],
        };

        BalanceSummary? summary = CapsuleSummary.ResolveBalanceSummary(unified);
        Assert.NotNull(summary);
        Assert.Equal(45.0, summary.Value.Amount, 6);
        Assert.Equal("$", summary.Value.Unit);
        Assert.Equal(AiStudioBillingWebQuotaProvider.AvailableBalanceLabel, summary.Value.Label);
        Assert.Equal(8.0, summary.Value.ExpiringSoonAmount!.Value, 6);
        Assert.Equal("$45.00", CapsuleSummary.FormatAiSlot(unified));
        Assert.Contains("7 天内过期 $8.00", CapsuleSummary.FormatAiTooltip(unified, Now), StringComparison.Ordinal);

        // 兼容旧缓存快照中仍带「可用赠金」标签的窗口，并跳过「其他赠金」与「7 天内过期余额」。
        var legacyCached = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.AiStudioBillingWeb,
            Succeeded = true,
            FetchedAt = Now,
            Windows =
            [
                new QuotaWindow
                {
                    Label = AiStudioBillingWebQuotaProvider.ExpiringSoonLabel,
                    RemainingAmount = 4.0,
                    Unit = "$",
                },
                new QuotaWindow
                {
                    Label = "可用赠金",
                    RemainingAmount = 25.0,
                    Unit = "$",
                },
                new QuotaWindow
                {
                    Label = AiStudioBillingWebQuotaProvider.OtherCreditsLabel,
                    RemainingAmount = 300.0,
                    Unit = "$",
                },
            ],
        };
        BalanceSummary? legacySummary = CapsuleSummary.ResolveBalanceSummary(legacyCached);
        Assert.NotNull(legacySummary);
        Assert.Equal(25.0, legacySummary.Value.Amount, 6);
        Assert.Equal(AiStudioBillingWebQuotaProvider.AvailableBalanceLabel, legacySummary.Value.Label);
        Assert.Equal(4.0, legacySummary.Value.ExpiringSoonAmount!.Value, 6);

        var otherOnly = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.AiStudioBillingWeb,
            Succeeded = true,
            FetchedAt = Now,
            Windows =
            [
                new QuotaWindow
                {
                    Label = AiStudioBillingWebQuotaProvider.OtherCreditsLabel,
                    RemainingAmount = 300.0,
                    Unit = "$",
                },
            ],
        };
        BalanceSummary? otherSummary = CapsuleSummary.ResolveBalanceSummary(otherOnly);
        Assert.NotNull(otherSummary);
        Assert.Equal(300.0, otherSummary.Value.Amount, 6);
        Assert.Equal(AiStudioBillingWebQuotaProvider.OtherCreditsLabel, otherSummary.Value.Label);
    }

    [Fact]
    public void FormatAiSlot_StaleSnapshot_StillShowsLastKnownValue()
    {
        var snapshot = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.OpenCodeGo,
            Succeeded = true,
            IsStale = true,
            FetchedAt = Now,
            Windows = [new QuotaWindow { Label = "滚动 5 小时", RemainingPercent = 76.0 }],
        };

        Assert.Equal("24%", CapsuleSummary.FormatAiSlot(snapshot));
    }

    [Fact]
    public void FormatQuotaTiers_SplitsRollingAndWeeklyWindows()
    {
        var snapshot = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.GeminiWeb,
            Succeeded = true,
            Windows =
            [
                new QuotaWindow { Label = "当前用量", RemainingPercent = 36.0 },
                new QuotaWindow { Label = "每周限额", RemainingPercent = 8.0 },
            ],
        };

        IReadOnlyList<CapsuleQuotaTier> tiers = CapsuleSummary.FormatQuotaTiers(snapshot);

        Assert.Equal(2, tiers.Count);
        Assert.Equal("5h", tiers[0].Label);
        Assert.Equal("64%", tiers[0].Value);
        Assert.Equal(QuotaUsageTone.Success, tiers[0].Tone);
        Assert.Equal("周", tiers[1].Label);
        Assert.Equal("92%", tiers[1].Value);
        Assert.Equal(QuotaUsageTone.Caution, tiers[1].Tone);
    }

    [Fact]
    public void FormatQuotaTiers_OnlyOneWindow_ShowsThatWindow()
    {
        var snapshot = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.OpenCodeGo,
            Succeeded = true,
            Windows = [new QuotaWindow { Label = "滚动 5 小时", RemainingPercent = 0.0 }],
        };

        IReadOnlyList<CapsuleQuotaTier> tiers = CapsuleSummary.FormatQuotaTiers(snapshot);

        CapsuleQuotaTier single = Assert.Single(tiers);
        Assert.Equal("5h", single.Label);
        Assert.Equal("100%", single.Value);
        Assert.Equal(QuotaUsageTone.Critical, single.Tone);
    }

    [Fact]
    public void FormatQuotaTiers_AndRingUsedPercents_SingleDailyWindow_UsesOuterRingWithDailyLabel()
    {
        var snapshot = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.StitchWeb,
            DisplayName = "Stitch",
            Succeeded = true,
            Windows =
            [
                new QuotaWindow
                {
                    Label = StitchWebQuotaProvider.DailyCreditsLabel,
                    RemainingPercent = 75.0,
                    UsedAmount = 100.0,
                    TotalAmount = 400.0,
                    Unit = StitchWebQuotaProvider.CreditsUnit,
                },
            ],
        };

        IReadOnlyList<CapsuleQuotaTier> tiers = CapsuleSummary.FormatQuotaTiers(snapshot);
        (double? outer, double? inner) = CapsuleSummary.RingUsedPercents(snapshot);

        CapsuleQuotaTier single = Assert.Single(tiers);
        Assert.Equal("日", single.Label);
        Assert.Equal("25%", single.Value);
        Assert.Equal(25.0, outer!.Value, 6);
        Assert.Null(inner);
    }

    [Fact]
    public void FormatQuotaTiers_WithoutWindows_IsEmpty()
    {
        Assert.Empty(CapsuleSummary.FormatQuotaTiers(null));
        Assert.Empty(CapsuleSummary.FormatQuotaTiers(new AiQuotaSnapshot { Succeeded = true }));
    }

    [Theory]
    [InlineData(36.0, 8.0, 64.0, 92.0)]
    [InlineData(100.0, 100.0, 0.0, 0.0)]
    [InlineData(-30.0, 250.0, 100.0, 0.0)]
    public void RingUsedPercents_ClampsBothRings(double shortRemaining, double weeklyRemaining, double expectedOuter, double expectedInner)
    {
        var snapshot = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.AntigravityWeb,
            Succeeded = true,
            Windows =
            [
                new QuotaWindow { Label = "5h", RemainingPercent = shortRemaining },
                new QuotaWindow { Label = "Weekly", RemainingPercent = weeklyRemaining },
            ],
        };

        (double? outer, double? inner) = CapsuleSummary.RingUsedPercents(snapshot);

        Assert.Equal(expectedOuter, outer!.Value, 6);
        Assert.Equal(expectedInner, inner!.Value, 6);
    }

    [Fact]
    public void RingUsedPercents_WithoutWindows_ReturnsNulls()
    {
        (double? outer, double? inner) = CapsuleSummary.RingUsedPercents(null);

        Assert.Null(outer);
        Assert.Null(inner);
    }

    [Fact]
    public void FormatQuotaTiers_AndRingUsedPercents_SelectTightestGroup()
    {
        var snapshot = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.GeminiWeb,
            Succeeded = true,
            Windows =
            [
                new QuotaWindow { Group = "Gemini Pro", Label = "5h", RemainingPercent = 100.0 },
                new QuotaWindow { Group = "Gemini Pro", Label = "Weekly", RemainingPercent = 95.0 },
                new QuotaWindow { Group = "Gemini Ultra", Label = "5h", RemainingPercent = 10.0 },
                new QuotaWindow { Group = "Gemini Ultra", Label = "Weekly", RemainingPercent = 40.0 },
            ],
        };

        IReadOnlyList<CapsuleQuotaTier> tiers = CapsuleSummary.FormatQuotaTiers(snapshot);
        (double? outer, double? inner) = CapsuleSummary.RingUsedPercents(snapshot);

        Assert.Equal(2, tiers.Count);
        Assert.Equal("90%", tiers[0].Value);
        Assert.Equal("60%", tiers[1].Value);
        Assert.Equal(90.0, outer!.Value, 6);
        Assert.Equal(60.0, inner!.Value, 6);
    }

    [Fact]
    public void Antigravity_HidesClaudeWindowsFromDisplayAndSummary()
    {
        var snapshot = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.AntigravityWeb,
            Succeeded = true,
            Windows =
            [
                new QuotaWindow { Group = "Gemini Models", Label = "Five Hour Limit Remaining", RemainingPercent = 80.0 },
                new QuotaWindow { Group = "Gemini Models", Label = "Weekly Limit Remaining", RemainingPercent = 60.0 },
                new QuotaWindow { Group = "Claude and GPT models", Label = "Five Hour Limit Remaining", RemainingPercent = 10.0 },
                new QuotaWindow { Group = "Claude and GPT models", Label = "Weekly Limit Remaining", RemainingPercent = 20.0 },
            ],
        };

        IReadOnlyList<QuotaWindow> visible = snapshot.VisibleWindows();
        Assert.Equal(2, visible.Count);
        Assert.All(visible, window => Assert.Equal("Gemini Models", window.Group));

        IReadOnlyList<CapsuleQuotaTier> tiers = CapsuleSummary.FormatQuotaTiers(snapshot);
        Assert.Equal("20%", tiers[0].Value);
        Assert.Equal("40%", tiers[1].Value);
        Assert.Equal(60.0, snapshot.TightestRemainingPercent()!.Value, 6);
    }

    [Fact]
    public void FormatQuotaRingTooltip_JoinsProviderAndTiers()
    {
        var snapshot = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.GeminiWeb,
            DisplayName = "Gemini",
            Succeeded = true,
            Windows =
            [
                new QuotaWindow { Label = "当前用量", RemainingPercent = 36.0 },
                new QuotaWindow { Label = "每周限额", RemainingPercent = 8.0 },
            ],
        };

        Assert.Equal("Gemini · 5h 64% / 周 92%", CapsuleSummary.FormatQuotaRingTooltip(snapshot));
    }

    [Fact]
    public void FormatQuotaRingTooltip_IncludesStaleAndFailureDetails()
    {
        var stale = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.GeminiWeb,
            DisplayName = "Gemini",
            Succeeded = true,
            IsStale = true,
            FetchedAt = Now,
            Windows = [new QuotaWindow { Label = "5h", RemainingPercent = 25.0 }],
        };

        string staleTooltip = CapsuleSummary.FormatQuotaRingTooltip(stale, Now);
        Assert.Contains("Gemini · 5h 75%", staleTooltip, StringComparison.Ordinal);
        Assert.Contains("更新）", staleTooltip, StringComparison.Ordinal);
        Assert.Contains("数据已过期", staleTooltip, StringComparison.Ordinal);

        var failed = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.OpenCodeGo,
            DisplayName = "OpenCode Go",
            Succeeded = false,
            ErrorMessage = "登录已失效。",
        };

        Assert.Equal("OpenCode Go：登录已失效", CapsuleSummary.FormatQuotaRingTooltip(failed, Now));
    }

    [Fact]
    public void FormatAiTooltip_MarksStaleData()
    {
        var snapshot = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.AntigravityWeb,
            DisplayName = "Antigravity",
            Succeeded = true,
            IsStale = true,
            FetchedAt = Now,
            Windows = [new QuotaWindow { Label = "Weekly Limit Remaining", RemainingPercent = 90.0 }],
        };

        string tooltip = CapsuleSummary.FormatAiTooltip(snapshot, Now);

        Assert.Contains("Antigravity", tooltip, StringComparison.Ordinal);
        Assert.Contains("10%", tooltip, StringComparison.Ordinal);
        Assert.Contains("数据已过期", tooltip, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatTooltips_IncludeDateAndExpiryForOldOrResetSnapshots()
    {
        DateTimeOffset daysAgo = Now.AddDays(-2);
        var oldSnapshot = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.GeminiWeb,
            DisplayName = "Gemini",
            Succeeded = true,
            IsStale = false,
            FetchedAt = daysAgo,
            Windows =
            [
                new QuotaWindow
                {
                    Label = "5 小时",
                    RemainingPercent = 80.0,
                    ResetsAt = daysAgo.AddHours(5),
                },
            ],
        };

        string ringTooltip = CapsuleSummary.FormatQuotaRingTooltip(oldSnapshot, Now);
        string textTooltip = CapsuleSummary.FormatAiTooltip(oldSnapshot, Now);
        string expectedDate = daysAgo.ToLocalTime().ToString("M月d日 HH:mm", System.Globalization.CultureInfo.InvariantCulture);

        Assert.True(oldSnapshot.IsExpiredAt(Now));
        Assert.Contains(expectedDate, ringTooltip, StringComparison.Ordinal);
        Assert.Contains("数据已过期", ringTooltip, StringComparison.Ordinal);
        Assert.Contains(expectedDate, textTooltip, StringComparison.Ordinal);
        Assert.Contains("数据已过期", textTooltip, StringComparison.Ordinal);

        // 未过期来源悬停提示显示相对更新时间。
        var freshSnapshot = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.OpenCodeGo,
            DisplayName = "OpenCode Go",
            Succeeded = true,
            FetchedAt = Now.AddMinutes(-5),
            Windows = [new QuotaWindow { Label = "5 小时", RemainingPercent = 99.0, ResetsAt = Now.AddHours(3) }],
        };
        Assert.Equal("OpenCode Go · 5h 1%（5 分钟前更新）", CapsuleSummary.FormatQuotaRingTooltip(freshSnapshot, Now));
    }

    [Fact]
    public void IsExpiredAt_DetectsStaleFlagAgeAndPassedResetWindow()
    {
        var fresh = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.OpenCodeGo,
            FetchedAt = Now.AddMinutes(-30),
            Windows = [new QuotaWindow { Label = "5 小时", ResetsAt = Now.AddHours(4) }],
        };
        Assert.False(fresh.IsExpiredAt(Now));

        var aged = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.WorkBuddy,
            FetchedAt = Now - AiQuotaSnapshot.DefaultStaleAge - TimeSpan.FromMinutes(1),
        };
        Assert.True(aged.IsExpiredAt(Now));

        var passedReset = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.GeminiWeb,
            FetchedAt = Now.AddMinutes(-10),
            Windows = [new QuotaWindow { Label = "5 小时", ResetsAt = Now }],
        };
        Assert.True(passedReset.IsExpiredAt(Now));
    }

    [Theory]
    [InlineData(AiQuotaProviderKind.WorkBuddy, true)]
    [InlineData(AiQuotaProviderKind.DeepSeekWeb, true)]
    [InlineData(AiQuotaProviderKind.GoogleFlowWeb, true)]
    [InlineData(AiQuotaProviderKind.AiStudioBillingWeb, true)]
    [InlineData(AiQuotaProviderKind.GeminiWeb, false)]
    [InlineData(AiQuotaProviderKind.OpenCodeGo, false)]
    [InlineData(AiQuotaProviderKind.AntigravityWeb, false)]
    [InlineData(AiQuotaProviderKind.StitchWeb, false)]
    public void IsBalanceProvider_MatchesDisplayKind(AiQuotaProviderKind kind, bool expected)
        => Assert.Equal(expected, CapsuleSummary.IsBalanceProvider(kind));

    [Theory]
    [InlineData(AiQuotaProviderKind.GeminiWeb, true, false)]
    [InlineData(AiQuotaProviderKind.OpenCodeGo, true, false)]
    [InlineData(AiQuotaProviderKind.AntigravityWeb, true, false)]
    [InlineData(AiQuotaProviderKind.StitchWeb, true, false)]
    [InlineData(AiQuotaProviderKind.WorkBuddy, true, true)]
    [InlineData(AiQuotaProviderKind.AiStudioBillingWeb, true, true)]
    [InlineData(AiQuotaProviderKind.DeepSeekWeb, false, false)]
    [InlineData(AiQuotaProviderKind.GoogleFlowWeb, false, false)]
    public void UsesRingDisplay_And_IsCreditBucketRingProvider_MatchExpectedProviders(
        AiQuotaProviderKind kind,
        bool expectedUsesRing,
        bool expectedCreditBucket)
    {
        Assert.Equal(expectedUsesRing, CapsuleSummary.UsesRingDisplay(kind));
        Assert.Equal(expectedCreditBucket, CapsuleSummary.IsCreditBucketRingProvider(kind));
    }

    [Fact]
    public void ResolveRingState_WorkBuddy_ResolvesExpiringOuterAndRemainingInnerWithColors()
    {
        var both = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.WorkBuddy,
            Succeeded = true,
            FetchedAt = Now,
            Windows =
            [
                new QuotaWindow
                {
                    Label = WorkBuddyQuotaProvider.ExpiringSoonLabel,
                    RemainingAmount = 6,
                    TotalAmount = 6,
                    RemainingPercent = 100.0,
                },
                new QuotaWindow
                {
                    Label = WorkBuddyQuotaProvider.RemainingCreditsLabel,
                    RemainingAmount = 1640.28,
                    TotalAmount = 2195,
                    RemainingPercent = 74.73,
                },
            ],
        };

        QuotaRingState bothState = CapsuleSummary.ResolveRingState(AiQuotaProviderKind.WorkBuddy, both, Now);
        Assert.True(bothState.HasOuter);
        Assert.True(bothState.HasInner);
        Assert.Equal(0.0, bothState.OuterPercent);
        Assert.Equal(QuotaRingColorRole.Caution, bothState.OuterColor);
        Assert.Null(bothState.OuterPacePercent);
        Assert.Equal(25.27, bothState.InnerPercent!.Value, precision: 2);
        Assert.Equal(QuotaRingColorRole.Info, bothState.InnerColor);
        Assert.Null(bothState.InnerPacePercent);
        Assert.Equal("外环：7 天内过期已用 0% · 内环：积分已用 25%", bothState.DetailTooltip);

        var remainingOnly = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.WorkBuddy,
            Succeeded = true,
            FetchedAt = Now,
            Windows =
            [
                new QuotaWindow
                {
                    Label = WorkBuddyQuotaProvider.RemainingCreditsLabel,
                    RemainingAmount = 500,
                    TotalAmount = 1000,
                    RemainingPercent = 50.0,
                },
            ],
        };

        QuotaRingState remainingState = CapsuleSummary.ResolveRingState(AiQuotaProviderKind.WorkBuddy, remainingOnly, Now);
        Assert.True(remainingState.HasOuter);
        Assert.False(remainingState.HasInner);
        Assert.Equal(50.0, remainingState.OuterPercent);
        Assert.Equal(QuotaRingColorRole.Info, remainingState.OuterColor);
        Assert.Equal("外环：积分已用 50%", remainingState.DetailTooltip);

        var expiringOnly = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.WorkBuddy,
            Succeeded = true,
            FetchedAt = Now,
            Windows =
            [
                new QuotaWindow
                {
                    Label = WorkBuddyQuotaProvider.ExpiringSoonLabel,
                    RemainingAmount = 2,
                    TotalAmount = 10,
                    RemainingPercent = 20.0,
                },
            ],
        };

        QuotaRingState expiringState = CapsuleSummary.ResolveRingState(AiQuotaProviderKind.WorkBuddy, expiringOnly, Now);
        Assert.True(expiringState.HasOuter);
        Assert.False(expiringState.HasInner);
        Assert.Equal(80.0, expiringState.OuterPercent);
        Assert.Equal(QuotaRingColorRole.Caution, expiringState.OuterColor);
        Assert.Equal("外环：7 天内过期已用 80%", expiringState.DetailTooltip);

        var noPercent = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.WorkBuddy,
            Succeeded = true,
            FetchedAt = Now,
            Windows =
            [
                new QuotaWindow
                {
                    Label = WorkBuddyQuotaProvider.RemainingCreditsLabel,
                    RemainingAmount = 300,
                    Unit = "积分",
                },
            ],
        };

        QuotaRingState emptyState = CapsuleSummary.ResolveRingState(AiQuotaProviderKind.WorkBuddy, noPercent, Now);
        Assert.False(emptyState.HasAny);
        Assert.Null(emptyState.DetailTooltip);
    }

    [Fact]
    public void ResolveRingState_AiStudioBillingWeb_ResolvesExpiringOuterAndAvailableInnerWithColors()
    {
        var snapshot = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.AiStudioBillingWeb,
            Succeeded = true,
            FetchedAt = Now,
            Windows =
            [
                new QuotaWindow
                {
                    Label = AiStudioBillingWebQuotaProvider.ExpiringSoonLabel,
                    RemainingAmount = 2.0,
                    TotalAmount = 5.0,
                    RemainingPercent = 40.0,
                    Unit = "$",
                },
                new QuotaWindow
                {
                    Label = AiStudioBillingWebQuotaProvider.AvailableBalanceLabel,
                    RemainingAmount = 4.7,
                    TotalAmount = 10.0,
                    RemainingPercent = 47.0,
                    Unit = "$",
                },
                new QuotaWindow
                {
                    Label = AiStudioBillingWebQuotaProvider.OtherCreditsLabel,
                    RemainingAmount = 1.0,
                    TotalAmount = 2.0,
                    RemainingPercent = 50.0,
                    Unit = "$",
                },
                new QuotaWindow
                {
                    Label = AiStudioBillingWebQuotaProvider.MonthlySpendLabel,
                    UsedAmount = 1.25,
                    Unit = "$",
                },
            ],
        };

        QuotaRingState state = CapsuleSummary.ResolveRingState(AiQuotaProviderKind.AiStudioBillingWeb, snapshot, Now);
        Assert.True(state.HasOuter);
        Assert.True(state.HasInner);
        Assert.Equal(60.0, state.OuterPercent!.Value, precision: 2);
        Assert.Equal(QuotaRingColorRole.Caution, state.OuterColor);
        Assert.Equal(53.0, state.InnerPercent!.Value, precision: 2);
        Assert.Equal(QuotaRingColorRole.Info, state.InnerColor);
        Assert.Equal("外环：7 天内过期已用 60% · 内环：余额已用 53%", state.DetailTooltip);
    }

    [Fact]
    public void ResolveRingState_StitchWeb_OnlyExposesOuterRing()
    {
        var snapshot = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.StitchWeb,
            Succeeded = true,
            FetchedAt = Now,
            Windows =
            [
                new QuotaWindow { Label = "今日积分", RemainingPercent = 70.0, ResetsAt = Now.AddHours(6) },
                new QuotaWindow { Label = "每周", RemainingPercent = 30.0, ResetsAt = Now.AddDays(3) },
            ],
        };

        QuotaRingState state = CapsuleSummary.ResolveRingState(AiQuotaProviderKind.StitchWeb, snapshot, Now);
        Assert.True(state.HasOuter);
        Assert.False(state.HasInner);
        Assert.Equal(30.0, state.OuterPercent!.Value, precision: 2);
        Assert.Equal(QuotaRingColorRole.Semantic, state.OuterColor);
        Assert.DoesNotContain("内环", state.DetailTooltip, StringComparison.Ordinal);
        Assert.Single(CapsuleSummary.FormatQuotaTiers(snapshot));
        Assert.DoesNotContain("周", CapsuleSummary.FormatQuotaRingTooltip(snapshot, Now), StringComparison.Ordinal);
    }

    [Fact]
    public void FormatQuotaRingTooltip_WorkBuddyAndAiStudioBillingWeb_FormatsAmountsAndUsedPercents()
    {
        var workBuddy = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.WorkBuddy,
            DisplayName = "WorkBuddy",
            Succeeded = true,
            FetchedAt = Now.AddMinutes(-5),
            Windows =
            [
                new QuotaWindow
                {
                    Label = WorkBuddyQuotaProvider.ExpiringSoonLabel,
                    RemainingAmount = 6,
                    TotalAmount = 6,
                    RemainingPercent = 100.0,
                    Unit = "积分",
                },
                new QuotaWindow
                {
                    Label = WorkBuddyQuotaProvider.RemainingCreditsLabel,
                    RemainingAmount = 1640.28,
                    TotalAmount = 2195,
                    RemainingPercent = 74.73,
                    Unit = "积分",
                },
            ],
        };

        Assert.Equal(
            "WorkBuddy · 1640.28分（已用 25%） / 7 天内过期 6分（已用 0%）（5 分钟前更新）",
            CapsuleSummary.FormatQuotaRingTooltip(workBuddy, Now));

        var monthlySpendOnly = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.AiStudioBillingWeb,
            DisplayName = "Gemini API",
            Succeeded = true,
            FetchedAt = Now.AddMinutes(-3),
            Windows =
            [
                new QuotaWindow
                {
                    Label = AiStudioBillingWebQuotaProvider.MonthlySpendLabel,
                    UsedAmount = 1.25,
                    Unit = "$",
                },
            ],
        };

        Assert.Equal(
            "Gemini API · $1.25（3 分钟前更新）",
            CapsuleSummary.FormatQuotaRingTooltip(monthlySpendOnly, Now));

        var failed = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.AiStudioBillingWeb,
            DisplayName = "Gemini API",
            Succeeded = false,
            ErrorMessage = "登录已失效",
        };

        Assert.Equal("Gemini API：登录已失效", CapsuleSummary.FormatQuotaRingTooltip(failed, Now));
    }

    [Fact]
    public void UsesRingDisplay_WithSnapshot_FallsBackToTextSlotWhenRingHasNoData()
    {
        var monthlySpendOnly = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.AiStudioBillingWeb,
            DisplayName = "Gemini API",
            Succeeded = true,
            FetchedAt = Now.AddMinutes(-3),
            Windows =
            [
                new QuotaWindow
                {
                    Label = AiStudioBillingWebQuotaProvider.MonthlySpendLabel,
                    UsedAmount = 1.25,
                    Unit = "$",
                },
            ],
        };

        Assert.False(CapsuleSummary.UsesRingDisplay(AiQuotaProviderKind.AiStudioBillingWeb, monthlySpendOnly, Now));
        Assert.Equal("$1.25", CapsuleSummary.FormatAiSlot(monthlySpendOnly));

        var noPercent = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.WorkBuddy,
            DisplayName = "WorkBuddy",
            Succeeded = true,
            FetchedAt = Now.AddMinutes(-2),
            Windows =
            [
                new QuotaWindow
                {
                    Label = WorkBuddyQuotaProvider.RemainingCreditsLabel,
                    RemainingAmount = 1200,
                    Unit = "积分",
                },
            ],
        };

        Assert.False(CapsuleSummary.UsesRingDisplay(AiQuotaProviderKind.WorkBuddy, noPercent, Now));
        Assert.Equal("1,200分", CapsuleSummary.FormatAiSlot(noPercent));

        AiQuotaProviderKind[] ringProviders =
        [
            AiQuotaProviderKind.AiStudioBillingWeb,
            AiQuotaProviderKind.WorkBuddy,
            AiQuotaProviderKind.AntigravityWeb,
        ];

        foreach (AiQuotaProviderKind provider in ringProviders)
        {
            var failed = new AiQuotaSnapshot
            {
                Provider = provider,
                Succeeded = false,
                ErrorMessage = "登录已失效",
            };

            Assert.False(CapsuleSummary.UsesRingDisplay(provider, failed, Now));
            Assert.Equal(CapsuleSummary.AiUnavailable, CapsuleSummary.FormatAiSlot(failed));
        }

        var validWorkBuddy = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.WorkBuddy,
            Succeeded = true,
            Windows =
            [
                new QuotaWindow
                {
                    Label = WorkBuddyQuotaProvider.RemainingCreditsLabel,
                    RemainingAmount = 1200,
                    TotalAmount = 2000,
                    RemainingPercent = 60.0,
                    Unit = "积分",
                },
            ],
        };

        var validGeminiApi = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.AiStudioBillingWeb,
            Succeeded = true,
            Windows =
            [
                new QuotaWindow
                {
                    Label = AiStudioBillingWebQuotaProvider.AvailableBalanceLabel,
                    RemainingAmount = 80,
                    TotalAmount = 100,
                    RemainingPercent = 80.0,
                    Unit = "$",
                },
            ],
        };

        var validAntigravity = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.AntigravityWeb,
            Succeeded = true,
            Windows =
            [
                new QuotaWindow
                {
                    Label = "5 小时",
                    RemainingPercent = 70.0,
                },
            ],
        };

        Assert.True(CapsuleSummary.UsesRingDisplay(AiQuotaProviderKind.WorkBuddy, validWorkBuddy, Now));
        Assert.True(CapsuleSummary.UsesRingDisplay(AiQuotaProviderKind.AiStudioBillingWeb, validGeminiApi, Now));
        Assert.True(CapsuleSummary.UsesRingDisplay(AiQuotaProviderKind.AntigravityWeb, validAntigravity, Now));

        Assert.True(CapsuleSummary.UsesRingDisplay(AiQuotaProviderKind.WorkBuddy, null, Now));
        Assert.True(CapsuleSummary.UsesRingDisplay(AiQuotaProviderKind.AiStudioBillingWeb, null, Now));
        Assert.False(CapsuleSummary.UsesRingDisplay(AiQuotaProviderKind.DeepSeekWeb, null, Now));
        Assert.False(CapsuleSummary.UsesRingDisplay(AiQuotaProviderKind.GoogleFlowWeb, null, Now));
    }

    [Fact]
    public void FormatAmount_HandlesUnitsAndDecimals()
    {
        Assert.Equal("¥24.5", CapsuleSummary.FormatAmount(24.5, "CNY"));
        Assert.Equal("$8", CapsuleSummary.FormatAmount(8.0, "USD"));
        Assert.Equal("$4.70", CapsuleSummary.FormatAmount(4.7, "$"));
        Assert.Equal("$10.00", CapsuleSummary.FormatAmount(10.0, "$"));
        Assert.Equal("$0.00", CapsuleSummary.FormatAmount(0.0, "$"));
        Assert.Equal("¥12.50", CapsuleSummary.FormatAmount(12.5, "¥"));
        Assert.Equal("€3.00", CapsuleSummary.FormatAmount(3.0, "€"));
        Assert.Equal("£1.25", CapsuleSummary.FormatAmount(1.25, "£"));
        Assert.Equal("10,050 点", CapsuleSummary.FormatAmount(10050.0, "点"));
        Assert.Equal("1,280分", CapsuleSummary.FormatAmount(1280.0, "积分"));
        Assert.Equal("37 次", CapsuleSummary.FormatAmount(37.0, "次"));
        Assert.Equal(CapsuleSummary.AiPlaceholder, CapsuleSummary.FormatAmount(double.NaN, "CNY"));
    }

    [Theory]
    [InlineData(0.0, 0)]
    [InlineData(0.9, 0)]
    [InlineData(1.0, 1)]
    [InlineData(9.0, 2)]
    [InlineData(11.9, 2)]
    [InlineData(12.0, 3)]
    [InlineData(45.0, 6)]
    [InlineData(50.0, 7)]
    [InlineData(118.0, 12)]
    [InlineData(240.0, 12)]
    [InlineData(double.NaN, 0)]
    [InlineData(double.PositiveInfinity, 0)]
    [InlineData(-3.0, 0)]
    public void ToBeaufortScale_MapsSpeedToLevel(double kilometersPerHour, int expected)
    {
        Assert.Equal(expected, WindDirection.ToBeaufortScale(kilometersPerHour));
    }

    [Fact]
    public void FormatPrecipitation_PrefersProbabilityOverAmount()
    {
        var withBoth = new WeatherSnapshot
        {
            PrecipitationProbabilityPercent = 35.0,
            PrecipitationMillimeters = 0.4,
        };
        var amountOnly = new WeatherSnapshot { PrecipitationMillimeters = 0.46 };

        Assert.Equal("35%", CapsuleSummary.FormatPrecipitation(withBoth));
        Assert.Equal("0.5 mm", CapsuleSummary.FormatPrecipitation(amountOnly));
    }

    [Fact]
    public void FormatWind_BuildsDirectionAndLevel()
    {
        var byDegrees = new WeatherSnapshot
        {
            WindDirectionDegrees = 135.0,
            WindSpeedKilometersPerHour = 9.0,
        };

        // 和风天气的 windDir 自带「风」字，拼接时不得重复。
        var byText = new WeatherSnapshot
        {
            WindDirectionText = "东北风",
            WindSpeedKilometersPerHour = 45.0,
        };

        Assert.Equal("东南风 2 级", CapsuleSummary.FormatWind(byDegrees));
        Assert.Equal("东北风 6 级", CapsuleSummary.FormatWind(byText));
    }

    [Fact]
    public void FormatHumidity_ClampsAndRounds()
    {
        Assert.Equal("58%", CapsuleSummary.FormatHumidity(new WeatherSnapshot { RelativeHumidityPercent = 58.4 }));
        Assert.Equal("100%", CapsuleSummary.FormatHumidity(new WeatherSnapshot { RelativeHumidityPercent = 130.0 }));
    }

    [Fact]
    public void WeatherMetrics_WithoutData_FallBackToPlaceholder()
    {
        var empty = new WeatherSnapshot();

        Assert.Equal(CapsuleSummary.MetricPlaceholder, CapsuleSummary.FormatPrecipitation(null));
        Assert.Equal(CapsuleSummary.MetricPlaceholder, CapsuleSummary.FormatWind(null));
        Assert.Equal(CapsuleSummary.MetricPlaceholder, CapsuleSummary.FormatHumidity(null));

        Assert.Equal(CapsuleSummary.MetricPlaceholder, CapsuleSummary.FormatPrecipitation(empty));
        Assert.Equal(CapsuleSummary.MetricPlaceholder, CapsuleSummary.FormatWind(empty));
        Assert.Equal(CapsuleSummary.MetricPlaceholder, CapsuleSummary.FormatHumidity(empty));
    }

    [Fact]
    public void WeatherMetrics_WithNonFiniteValues_FallBackToPlaceholder()
    {
        var dirty = new WeatherSnapshot
        {
            PrecipitationProbabilityPercent = double.NaN,
            PrecipitationMillimeters = double.NaN,
            WindSpeedKilometersPerHour = double.NaN,
            RelativeHumidityPercent = double.NaN,
        };

        Assert.Equal(CapsuleSummary.MetricPlaceholder, CapsuleSummary.FormatPrecipitation(dirty));
        Assert.Equal(CapsuleSummary.MetricPlaceholder, CapsuleSummary.FormatWind(dirty));
        Assert.Equal(CapsuleSummary.MetricPlaceholder, CapsuleSummary.FormatHumidity(dirty));
    }

    [Fact]
    public void UsesRingDisplay_UndefinedEnum_ReturnsFalse()
    {
        var unknown = (AiQuotaProviderKind)99;
        Assert.False(CapsuleSummary.UsesRingDisplay(unknown));
        Assert.False(CapsuleSummary.UsesRingDisplay(unknown, snapshot: null));
    }

    [Fact]
    public void FormatCreditBucketTooltip_WhenFallbackToOtherCredits_OmitsPrimaryUsedPercent()
    {
        var snapshot = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.AiStudioBillingWeb,
            DisplayName = "Gemini API",
            Succeeded = true,
            FetchedAt = Now,
            Windows =
            [
                new QuotaWindow
                {
                    Label = AiStudioBillingWebQuotaProvider.AvailableBalanceLabel,
                    RemainingPercent = 40.0,
                },
                new QuotaWindow
                {
                    Label = AiStudioBillingWebQuotaProvider.OtherCreditsLabel,
                    RemainingAmount = 3.5,
                    Unit = "$",
                },
            ],
        };

        string tooltip = CapsuleSummary.FormatQuotaRingTooltip(snapshot, Now);
        Assert.DoesNotContain("已用 60%", tooltip, StringComparison.Ordinal);
        Assert.Contains("$3.5", tooltip, StringComparison.Ordinal);
    }

    [Fact]
    public void ResolveRingState_ClampsAndIgnoresInvalidRemainingPercent()
    {
        var invalid = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.WorkBuddy,
            Succeeded = true,
            FetchedAt = Now,
            Windows =
            [
                new QuotaWindow { Label = WorkBuddyQuotaProvider.ExpiringSoonLabel, RemainingPercent = double.NaN },
                new QuotaWindow { Label = WorkBuddyQuotaProvider.RemainingCreditsLabel, RemainingPercent = double.PositiveInfinity },
            ],
        };

        Assert.False(CapsuleSummary.ResolveRingState(AiQuotaProviderKind.WorkBuddy, invalid, Now).HasAny);

        var outOfRange = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.WorkBuddy,
            Succeeded = true,
            FetchedAt = Now,
            Windows =
            [
                new QuotaWindow { Label = WorkBuddyQuotaProvider.ExpiringSoonLabel, RemainingPercent = -20.0 },
                new QuotaWindow { Label = WorkBuddyQuotaProvider.RemainingCreditsLabel, RemainingPercent = 140.0 },
            ],
        };

        QuotaRingState clamped = CapsuleSummary.ResolveRingState(AiQuotaProviderKind.WorkBuddy, outOfRange, Now);
        Assert.Equal(100.0, clamped.OuterPercent);
        Assert.Equal(0.0, clamped.InnerPercent);
    }

    [Fact]
    public void CreditBucketRing_StaleFailedSnapshotWithWindows_KeepsRingAndStaleTooltip()
    {
        var stale = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.WorkBuddy,
            DisplayName = "WorkBuddy",
            Succeeded = false,
            IsStale = true,
            FetchedAt = Now.AddMinutes(-30),
            ErrorMessage = "网络超时",
            Windows =
            [
                new QuotaWindow
                {
                    Label = WorkBuddyQuotaProvider.RemainingCreditsLabel,
                    RemainingAmount = 500,
                    TotalAmount = 1000,
                    RemainingPercent = 50.0,
                    Unit = "积分",
                },
            ],
        };

        Assert.True(CapsuleSummary.UsesRingDisplay(AiQuotaProviderKind.WorkBuddy, stale, Now));
        string tooltip = CapsuleSummary.FormatQuotaRingTooltip(stale, Now);
        Assert.Contains("500分（已用 50%）", tooltip, StringComparison.Ordinal);
        Assert.Contains("数据已过期", tooltip, StringComparison.Ordinal);
    }
}
