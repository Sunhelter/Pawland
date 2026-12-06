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
                new QuotaWindow { Label = "订阅积分", RemainingAmount = 1280.0, Unit = "积分" },
            ],
        };

        Assert.Equal("1,280分", CapsuleSummary.FormatAiSlot(snapshot));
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
                new QuotaWindow { Label = "账户余额", RemainingAmount = 24.5, Unit = "CNY" },
            ],
        };

        Assert.Equal("¥24.5", CapsuleSummary.FormatAiSlot(snapshot));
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

        string tooltip = CapsuleSummary.FormatAiTooltip(snapshot);

        Assert.Contains("Antigravity", tooltip, StringComparison.Ordinal);
        Assert.Contains("10%", tooltip, StringComparison.Ordinal);
        Assert.Contains("数据已过期", tooltip, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(AiQuotaProviderKind.WorkBuddy, true)]
    [InlineData(AiQuotaProviderKind.DeepSeekWeb, true)]
    [InlineData(AiQuotaProviderKind.GeminiWeb, false)]
    [InlineData(AiQuotaProviderKind.OpenCodeGo, false)]
    [InlineData(AiQuotaProviderKind.AntigravityWeb, false)]
    public void IsBalanceProvider_MatchesDisplayKind(AiQuotaProviderKind kind, bool expected)
        => Assert.Equal(expected, CapsuleSummary.IsBalanceProvider(kind));

    [Fact]
    public void FormatAmount_HandlesUnitsAndDecimals()
    {
        Assert.Equal("¥24.5", CapsuleSummary.FormatAmount(24.5, "CNY"));
        Assert.Equal("$8", CapsuleSummary.FormatAmount(8.0, "USD"));
        Assert.Equal("1,280分", CapsuleSummary.FormatAmount(1280.0, "积分"));
        Assert.Equal("37 次", CapsuleSummary.FormatAmount(37.0, "次"));
        Assert.Equal(CapsuleSummary.AiPlaceholder, CapsuleSummary.FormatAmount(double.NaN, "CNY"));
    }
}
