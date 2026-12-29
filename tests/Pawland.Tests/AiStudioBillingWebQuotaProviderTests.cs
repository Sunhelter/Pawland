using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;

namespace Pawland.Tests;

/// <summary>
/// Gemini API 结算赠金与本月费用解析测试
/// </summary>
public sealed class AiStudioBillingWebQuotaProviderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 10, 0, 0, TimeSpan.FromHours(8));

    [Fact]
    public void ParseBillingResponse_AggregatesEligibleOtherAndMonthlySpend()
    {
        long soonExpire = Now.AddDays(10).ToUnixTimeSeconds();
        long laterExpire = Now.AddDays(40).ToUnixTimeSeconds();
        long trialExpire = Now.AddDays(25).ToUnixTimeSeconds();
        long expired = Now.AddDays(-1).ToUnixTimeSeconds();

        string creditsJson = $$"""
            )]}'
            [[
              ["grant-eligible-1",null,["USD","6",0],["USD","2",500000000],["USD","3",500000000],null,[1],null,["{{soonExpire}}",0]],
              ["grant-eligible-2",null,["USD",4,0],["USD",2,800000000],["USD",1,200000000],null,[1],null,[{{laterExpire}},0]],
              ["grant-trial",null,["USD","300"],["USD",null,null],["USD","300"],null,[4],null,["{{trialExpire}}"]],
              ["grant-expired",null,["USD","50"],["USD","0"],["USD","50"],null,[1],null,[{{expired}}]]
            ]]
            """;

        const string costSduiJson = """
            )]}'
            [
              [
                ["费用", "$5.30"],
                ["节省的费用", "-$5.30"],
                ["总费用", "$0.00"]
              ]
            ]
            """;

        AiQuotaSnapshot snapshot = AiStudioBillingWebQuotaProvider.ParseBillingResponse(creditsJson, costSduiJson, Now);

        Assert.True(snapshot.Succeeded, snapshot.ErrorMessage);
        Assert.Equal(AiQuotaProviderKind.AiStudioBillingWeb, snapshot.Provider);
        Assert.Equal("Gemini API", snapshot.DisplayName);
        Assert.Equal(3, snapshot.Windows.Count);

        QuotaWindow eligible = snapshot.Windows[0];
        Assert.Equal(AiStudioBillingWebQuotaProvider.AvailableBalanceLabel, eligible.Label);
        Assert.Equal(4.70, eligible.RemainingAmount!.Value, 6);
        Assert.Equal(5.30, eligible.UsedAmount!.Value, 6);
        Assert.Equal(10.00, eligible.TotalAmount!.Value, 6);
        Assert.Equal(47.0, eligible.RemainingPercent!.Value, 4);
        Assert.Equal("$", eligible.Unit);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(soonExpire), eligible.ResetsAt);
        Assert.Equal(ResetTimePrecision.Day, eligible.ResetPrecision);

        QuotaWindow other = snapshot.Windows[1];
        Assert.Equal(AiStudioBillingWebQuotaProvider.OtherCreditsLabel, other.Label);
        Assert.Equal(300.0, other.RemainingAmount!.Value, 6);
        Assert.Equal(0.0, other.UsedAmount!.Value, 6);
        Assert.Equal(300.0, other.TotalAmount!.Value, 6);
        Assert.Equal(100.0, other.RemainingPercent!.Value, 6);
        Assert.Equal("$", other.Unit);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(trialExpire), other.ResetsAt);
        Assert.Equal(ResetTimePrecision.Day, other.ResetPrecision);

        QuotaWindow spend = snapshot.Windows[2];
        Assert.Equal(AiStudioBillingWebQuotaProvider.MonthlySpendLabel, spend.Label);
        Assert.Null(spend.RemainingAmount);
        Assert.Null(spend.RemainingPercent);
        Assert.Equal(0.0, spend.UsedAmount!.Value, 6);
        Assert.Equal("$", spend.Unit);
        Assert.Equal("账面 $5.30 · 抵扣 $5.30", spend.ResetInText);
    }

    [Theory]
    [InlineData("USD", "$")]
    [InlineData("CNY", "¥")]
    [InlineData("EUR", "€")]
    [InlineData("GBP", "£")]
    [InlineData("JPY", "JPY")]
    public void ParseBillingResponse_MapsCurrencySymbolsAndDefaultsMissingUnitsToZero(string code, string expectedUnit)
    {
        long future = Now.AddDays(10).ToUnixTimeSeconds();
        string creditsJson = $$"""
            [[
              ["grant-subdollar",null,["{{code}}",null,500000000],["{{code}}"],["{{code}}",null,500000000],null,[1],null,[{{future}}]]
            ]]
            """;

        AiQuotaSnapshot snapshot = AiStudioBillingWebQuotaProvider.ParseBillingResponse(creditsJson, null, Now);

        Assert.True(snapshot.Succeeded, snapshot.ErrorMessage);
        QuotaWindow window = Assert.Single(snapshot.Windows);
        Assert.Equal(expectedUnit, window.Unit);
        Assert.Equal(0.5, window.RemainingAmount!.Value, 6);
        Assert.Equal(0.5, window.TotalAmount!.Value, 6);
        Assert.Equal(0.0, window.UsedAmount!.Value, 6);
    }

    [Fact]
    public void ParseBillingResponse_GroupsByPrimaryCurrencyWithoutMixingDifferentCurrencies()
    {
        long future = Now.AddDays(10).ToUnixTimeSeconds();
        string creditsJson = $$"""
            [[
              ["grant-usd",null,["USD","10"],["USD","2"],["USD","8"],null,[1],null,[{{future}}]],
              ["grant-eur",null,["EUR","20"],["EUR","0"],["EUR","20"],null,[1],null,[{{future}}]]
            ]]
            """;

        AiQuotaSnapshot snapshot = AiStudioBillingWebQuotaProvider.ParseBillingResponse(creditsJson, null, Now);

        Assert.True(snapshot.Succeeded, snapshot.ErrorMessage);
        QuotaWindow window = Assert.Single(snapshot.Windows);
        Assert.Equal("$", window.Unit);
        Assert.Equal(8.0, window.RemainingAmount!.Value, 6);
        Assert.Equal(10.0, window.TotalAmount!.Value, 6);
    }

    [Fact]
    public void ParseBillingResponse_SupportsEnglishSduiLabelsAndIgnoresCorruptSdui()
    {
        long future = Now.AddDays(10).ToUnixTimeSeconds();
        string creditsJson = $$"""
            [[
              ["grant-usd",null,["USD","10"],["USD","3"],["USD","7"],null,[1],null,[{{future}}]]
            ]]
            """;

        const string englishSdui = """
            {"sections":[{"rows":[
              {"title":"Cost","badge":{"text":"info"},"value":"$12.40"},
              {"title":"Savings","value":"$2.40"},
              {"title":"Total","value":"$10.00"}
            ]}]}
            """;

        AiQuotaSnapshot withEnglish = AiStudioBillingWebQuotaProvider.ParseBillingResponse(creditsJson, englishSdui, Now);
        Assert.True(withEnglish.Succeeded, withEnglish.ErrorMessage);
        Assert.Equal(2, withEnglish.Windows.Count);
        Assert.Equal(10.0, withEnglish.Windows[1].UsedAmount!.Value, 6);
        Assert.Equal("账面 $12.40 · 抵扣 $2.40", withEnglish.Windows[1].ResetInText);

        AiQuotaSnapshot withBrokenSdui = AiStudioBillingWebQuotaProvider.ParseBillingResponse(creditsJson, "{not json", Now);
        Assert.True(withBrokenSdui.Succeeded, withBrokenSdui.ErrorMessage);
        Assert.Single(withBrokenSdui.Windows);
    }

    [Fact]
    public void ParseBillingResponse_EmptyCreditsWithValidMonthlySpend_StillSucceeds()
    {
        const string costSduiJson = """[["总费用","$0.00"]]""";

        AiQuotaSnapshot snapshot = AiStudioBillingWebQuotaProvider.ParseBillingResponse("[[]]", costSduiJson, Now);

        Assert.True(snapshot.Succeeded, snapshot.ErrorMessage);
        QuotaWindow spend = Assert.Single(snapshot.Windows);
        Assert.Equal(AiStudioBillingWebQuotaProvider.MonthlySpendLabel, spend.Label);
        Assert.Equal(0.0, spend.UsedAmount!.Value, 6);
        Assert.Equal("$", spend.Unit);
    }

    [Fact]
    public void ParseBillingResponse_LoginHtml_ReturnsExpiredMessage()
    {
        const string html = "<!DOCTYPE html><html><body><form action=\"https://accounts.google.com/ServiceLogin\"></form></body></html>";

        AiQuotaSnapshot snapshot = AiStudioBillingWebQuotaProvider.ParseBillingResponse(html, null, Now);

        Assert.False(snapshot.Succeeded);
        Assert.Empty(snapshot.Windows);
        Assert.Equal(
            "Gemini API 网页登录已失效，请在浏览器中重新登录 aistudio.google.com 后重新同步。",
            snapshot.ErrorMessage);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("[[]]", null)]
    [InlineData("{ broken", null)]
    [InlineData("{}", null)]
    public void ParseBillingResponse_NoUsableWindows_ReturnsFailureSnapshot(string? creditsJson, string? costSduiJson)
    {
        AiQuotaSnapshot snapshot = AiStudioBillingWebQuotaProvider.ParseBillingResponse(creditsJson, costSduiJson, Now);

        Assert.False(snapshot.Succeeded);
        Assert.Empty(snapshot.Windows);
        Assert.False(string.IsNullOrWhiteSpace(snapshot.ErrorMessage));
    }

    [Fact]
    public void ProviderMetadataAndConstants_MatchSpecification()
    {
        var provider = new AiStudioBillingWebQuotaProvider();

        Assert.Equal(AiQuotaProviderKind.AiStudioBillingWeb, provider.Kind);
        Assert.Equal("Gemini API", provider.DisplayName);
        Assert.Equal(AiQuotaProviderTransport.BridgePush, ((IAiQuotaProvider)provider).Transport);
        Assert.Equal("https://aistudio.google.com/billing", AiStudioBillingWebQuotaProvider.UsagePageUrl);
        Assert.Equal("可用余额", AiStudioBillingWebQuotaProvider.AvailableBalanceLabel);
        Assert.Equal("7 天内过期余额", AiStudioBillingWebQuotaProvider.ExpiringSoonLabel);
        Assert.Equal("其他赠金", AiStudioBillingWebQuotaProvider.OtherCreditsLabel);
        Assert.Equal("本月费用", AiStudioBillingWebQuotaProvider.MonthlySpendLabel);
    }

    [Theory]
    [InlineData("""{"headline":"$5.00"}""", "$", 5.0)]
    [InlineData("""{"headline":"US$5.00"}""", "$", 5.0)]
    [InlineData("""{"headline":"€5.00"}""", "€", 5.0)]
    [InlineData("""{"headline":"£5.00"}""", "£", 5.0)]
    [InlineData("""{"headline":"¥5.00"}""", "¥", 5.0)]
    [InlineData("""{"headline":"USD 5.00"}""", "$", 5.0)]
    [InlineData("""{"amount":5,"currency":"USD"}""", "$", 5.0)]
    [InlineData("""{"amount":12.5,"currency":"CNY"}""", "¥", 12.5)]
    public void ParseBillingResponse_ParsesValidPrepayFormats(string prepayJson, string expectedUnit, double expectedAmount)
    {
        string withPrefix = ")]}'\n" + prepayJson;
        AiQuotaSnapshot snapshot = AiStudioBillingWebQuotaProvider.ParseBillingResponse("[[]]", null, withPrefix, Now);

        Assert.True(snapshot.Succeeded, snapshot.ErrorMessage);
        QuotaWindow available = Assert.Single(snapshot.Windows);
        Assert.Equal(AiStudioBillingWebQuotaProvider.AvailableBalanceLabel, available.Label);
        Assert.Equal(expectedAmount, available.RemainingAmount!.Value, 6);
        Assert.Equal(expectedUnit, available.Unit);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{ broken")]
    [InlineData("[]")]
    [InlineData("<html>login</html>")]
    [InlineData("""{"headline":"-$5.00"}""")]
    [InlineData("""{"headline":"$NaN"}""")]
    [InlineData("""{"headline":"$Infinity"}""")]
    [InlineData("""{"amount":-5,"currency":"USD"}""")]
    [InlineData("""{"amount":5}""")]
    [InlineData("""{"headline":"invalid"}""")]
    public void ParseBillingResponse_InvalidOrNegativePrepay_IsIgnored(string? prepayJson)
    {
        AiQuotaSnapshot snapshot = AiStudioBillingWebQuotaProvider.ParseBillingResponse("[[]]", null, prepayJson, Now);

        Assert.False(snapshot.Succeeded);
        Assert.Empty(snapshot.Windows);
    }

    [Fact]
    public void ParseBillingResponse_OrdersExpiringAvailableOtherAndSpendWindows()
    {
        long expiringSoon = Now.AddDays(3).ToUnixTimeSeconds();
        long laterEligible = Now.AddDays(30).ToUnixTimeSeconds();
        long trialExpire = Now.AddDays(5).ToUnixTimeSeconds();

        string creditsJson = $$"""
            [[
              ["grant-expiring",null,["USD","10"],["USD","2"],["USD","8"],null,[1],null,[{{expiringSoon}}]],
              ["grant-later",null,["USD","40"],["USD","8"],["USD","32"],null,[1],null,[{{laterEligible}}]],
              ["grant-other",null,["USD","50"],["USD","0"],["USD","50"],null,[4],null,[{{trialExpire}}]]
            ]]
            """;
        const string costSduiJson = """[["总费用","$2.00"]]""";
        const string prepayJson = """{"headline":"$5.00"}""";

        AiQuotaSnapshot snapshot = AiStudioBillingWebQuotaProvider.ParseBillingResponse(
            creditsJson,
            costSduiJson,
            prepayJson,
            Now);

        Assert.True(snapshot.Succeeded, snapshot.ErrorMessage);
        Assert.Equal(4, snapshot.Windows.Count);

        Assert.Equal(AiStudioBillingWebQuotaProvider.ExpiringSoonLabel, snapshot.Windows[0].Label);
        Assert.Equal(8.0, snapshot.Windows[0].RemainingAmount!.Value, 6);
        Assert.Equal(2.0, snapshot.Windows[0].UsedAmount!.Value, 6);
        Assert.Equal(10.0, snapshot.Windows[0].TotalAmount!.Value, 6);
        Assert.Equal(80.0, snapshot.Windows[0].RemainingPercent!.Value, 4);
        Assert.Equal("$", snapshot.Windows[0].Unit);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(expiringSoon), snapshot.Windows[0].ResetsAt);
        Assert.Equal(ResetTimePrecision.Day, snapshot.Windows[0].ResetPrecision);

        Assert.Equal(AiStudioBillingWebQuotaProvider.AvailableBalanceLabel, snapshot.Windows[1].Label);
        Assert.Equal(45.0, snapshot.Windows[1].RemainingAmount!.Value, 6);
        Assert.Equal(10.0, snapshot.Windows[1].UsedAmount!.Value, 6);
        Assert.Equal(55.0, snapshot.Windows[1].TotalAmount!.Value, 6);
        Assert.Equal("$", snapshot.Windows[1].Unit);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(expiringSoon), snapshot.Windows[1].ResetsAt);

        Assert.Equal(AiStudioBillingWebQuotaProvider.OtherCreditsLabel, snapshot.Windows[2].Label);
        Assert.Equal(AiStudioBillingWebQuotaProvider.MonthlySpendLabel, snapshot.Windows[3].Label);
    }

    [Fact]
    public void ParseBillingResponse_ThirtyDayEligibleGrant_DoesNotEmitExpiringSoonWindow()
    {
        long thirtyDays = Now.AddDays(30).ToUnixTimeSeconds();
        string creditsJson = $$"""
            [[
              ["grant-30d",null,["USD","50"],["USD","10"],["USD","40"],null,[1],null,[{{thirtyDays}}]]
            ]]
            """;

        AiQuotaSnapshot snapshot = AiStudioBillingWebQuotaProvider.ParseBillingResponse(creditsJson, null, null, Now);

        Assert.True(snapshot.Succeeded, snapshot.ErrorMessage);
        QuotaWindow available = Assert.Single(snapshot.Windows);
        Assert.Equal(AiStudioBillingWebQuotaProvider.AvailableBalanceLabel, available.Label);
        Assert.Equal(40.0, available.RemainingAmount!.Value, 6);
    }

    [Fact]
    public void ParseBillingResponse_PrepayOnlyAccount_HandlesPositiveAndZeroBalance()
    {
        AiQuotaSnapshot positive = AiStudioBillingWebQuotaProvider.ParseBillingResponse(
            "[]",
            null,
            """{"headline":"$5.00"}""",
            Now);

        Assert.True(positive.Succeeded, positive.ErrorMessage);
        QuotaWindow positiveAvailable = Assert.Single(positive.Windows);
        Assert.Equal(AiStudioBillingWebQuotaProvider.AvailableBalanceLabel, positiveAvailable.Label);
        Assert.Equal(5.0, positiveAvailable.RemainingAmount!.Value, 6);
        Assert.Equal(5.0, positiveAvailable.TotalAmount!.Value, 6);
        Assert.Equal("$", positiveAvailable.Unit);

        AiQuotaSnapshot zeroOnly = AiStudioBillingWebQuotaProvider.ParseBillingResponse(
            null,
            null,
            """{"headline":"$0.00"}""",
            Now);

        Assert.True(zeroOnly.Succeeded, zeroOnly.ErrorMessage);
        QuotaWindow zeroAvailable = Assert.Single(zeroOnly.Windows);
        Assert.Equal(AiStudioBillingWebQuotaProvider.AvailableBalanceLabel, zeroAvailable.Label);
        Assert.Equal(0.0, zeroAvailable.RemainingAmount!.Value, 6);
        Assert.Equal(0.0, zeroAvailable.TotalAmount!.Value, 6);
        Assert.Equal("$", zeroAvailable.Unit);

        // 已有其他窗口（如本月费用）时，$0.00 充值余额不占位。
        AiQuotaSnapshot zeroWithSpend = AiStudioBillingWebQuotaProvider.ParseBillingResponse(
            "[[]]",
            """[["总费用","$0.00"]]""",
            """{"headline":"$0.00"}""",
            Now);

        Assert.True(zeroWithSpend.Succeeded, zeroWithSpend.ErrorMessage);
        QuotaWindow spend = Assert.Single(zeroWithSpend.Windows);
        Assert.Equal(AiStudioBillingWebQuotaProvider.MonthlySpendLabel, spend.Label);
    }

    [Fact]
    public void ParseBillingResponse_MergesPrepayLotAndEligibleGrantIntoAvailableBalance()
    {
        long grantExpire = new DateTimeOffset(2027, 12, 16, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        string creditsJson = $$"""
            [[
              ["grant-40",null,["USD","40"],["USD","0"],["USD","40"],null,[1],null,[{{grantExpire}}]]
            ]]
            """;
        const string prepayJson = """
            )]}'
            {"headline":"$5.00","lots":[{"purchased":"Dec 16, 2026","amount":"$5.00","expires":"Jan 1, 2028"}]}
            """;

        AiQuotaSnapshot snapshot = AiStudioBillingWebQuotaProvider.ParseBillingResponse(
            creditsJson,
            null,
            prepayJson,
            Now);

        Assert.True(snapshot.Succeeded, snapshot.ErrorMessage);
        QuotaWindow available = Assert.Single(snapshot.Windows);
        Assert.Equal(AiStudioBillingWebQuotaProvider.AvailableBalanceLabel, available.Label);
        Assert.Equal(45.0, available.RemainingAmount!.Value, 6);
        Assert.Equal(0.0, available.UsedAmount!.Value, 6);
        Assert.Equal(45.0, available.TotalAmount!.Value, 6);
        Assert.Equal(100.0, available.RemainingPercent!.Value, 6);
        Assert.Equal("$", available.Unit);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(grantExpire), available.ResetsAt);
        Assert.Equal(ResetTimePrecision.Day, available.ResetPrecision);
    }

    [Fact]
    public void ParseBillingResponse_MergesExpiringPrepayLotAndExpiringGrant()
    {
        long grant5dExpire = Now.AddDays(5).ToUnixTimeSeconds();
        long grant40dExpire = Now.AddDays(40).ToUnixTimeSeconds();
        string creditsJson = $$"""
            [[
              ["grant-5d",null,["USD","10"],["USD","0"],["USD","10"],null,[1],null,[{{grant5dExpire}}]],
              ["grant-40d",null,["USD","30"],["USD","0"],["USD","30"],null,[1],null,[{{grant40dExpire}}]]
            ]]
            """;
        const string prepayJson = """
            {"headline":"$5.00","lots":[{"purchased":"Dec 19, 2025","amount":"$5.00","expires":"Dec 22, 2026"}]}
            """;

        AiQuotaSnapshot snapshot = AiStudioBillingWebQuotaProvider.ParseBillingResponse(
            creditsJson,
            null,
            prepayJson,
            Now);

        Assert.True(snapshot.Succeeded, snapshot.ErrorMessage);
        Assert.Equal(2, snapshot.Windows.Count);

        var expectedPrepayExpiry = new DateTimeOffset(2026, 12, 22, 23, 59, 59, Now.Offset);

        QuotaWindow expiring = snapshot.Windows[0];
        Assert.Equal(AiStudioBillingWebQuotaProvider.ExpiringSoonLabel, expiring.Label);
        Assert.Equal(15.0, expiring.RemainingAmount!.Value, 6);
        Assert.Equal(15.0, expiring.TotalAmount!.Value, 6);
        Assert.Equal(expectedPrepayExpiry, expiring.ResetsAt);
        Assert.Equal(ResetTimePrecision.Day, expiring.ResetPrecision);

        QuotaWindow available = snapshot.Windows[1];
        Assert.Equal(AiStudioBillingWebQuotaProvider.AvailableBalanceLabel, available.Label);
        Assert.Equal(45.0, available.RemainingAmount!.Value, 6);
        Assert.Equal(45.0, available.TotalAmount!.Value, 6);
        Assert.Equal(expectedPrepayExpiry, available.ResetsAt);
    }

    [Fact]
    public void ParseBillingResponse_ReconcilesPrepayLotsFifoWhenHeadlineBelowLotsSum()
    {
        const string singleLotJson = """
            {"headline":"$3.00","lots":[{"purchased":"Dec 16, 2026","amount":"$5.00","expires":"Jan 1, 2028"}]}
            """;

        AiQuotaSnapshot single = AiStudioBillingWebQuotaProvider.ParseBillingResponse("[]", null, singleLotJson, Now);
        Assert.True(single.Succeeded, single.ErrorMessage);
        QuotaWindow singleAvailable = Assert.Single(single.Windows);
        Assert.Equal(AiStudioBillingWebQuotaProvider.AvailableBalanceLabel, singleAvailable.Label);
        Assert.Equal(3.0, singleAvailable.RemainingAmount!.Value, 6);
        Assert.Equal(2.0, singleAvailable.UsedAmount!.Value, 6);
        Assert.Equal(5.0, singleAvailable.TotalAmount!.Value, 6);
        Assert.Equal(60.0, singleAvailable.RemainingPercent!.Value, 4);

        // 多批次 FIFO：较早到期（Dec 22，3 天内）的 $2 批次先被全部扣光，7 天内过期余额不再出现。
        const string multiLotJson = """
            {
              "headline":"$4.00",
              "lots":[
                {"purchased":"Dec 16, 2026","amount":"$5.00","expires":"Dec 30, 2026"},
                {"purchased":"Dec 10, 2026","amount":"$2.00","expires":"Dec 22, 2026"}
              ]
            }
            """;

        AiQuotaSnapshot multi = AiStudioBillingWebQuotaProvider.ParseBillingResponse("[]", null, multiLotJson, Now);
        Assert.True(multi.Succeeded, multi.ErrorMessage);
        QuotaWindow multiAvailable = Assert.Single(multi.Windows);
        Assert.Equal(AiStudioBillingWebQuotaProvider.AvailableBalanceLabel, multiAvailable.Label);
        Assert.Equal(4.0, multiAvailable.RemainingAmount!.Value, 6);
        Assert.Equal(3.0, multiAvailable.UsedAmount!.Value, 6);
        Assert.Equal(7.0, multiAvailable.TotalAmount!.Value, 6);

        // 多批次部分扣减：较早到期（Dec 22）的 $5 批次扣减 $3 后剩 $2（仍在 7 天内过期），$3 晚到期批次保持完整。
        const string partialLotJson = """
            {
              "headline":"$5.00",
              "lots":[
                {"purchased":"Dec 16, 2026","amount":"$3.00","expires":"Dec 30, 2026"},
                {"purchased":"Dec 10, 2026","amount":"$5.00","expires":"Dec 22, 2026"}
              ]
            }
            """;

        AiQuotaSnapshot partial = AiStudioBillingWebQuotaProvider.ParseBillingResponse("[]", null, partialLotJson, Now);
        Assert.True(partial.Succeeded, partial.ErrorMessage);
        Assert.Equal(2, partial.Windows.Count);
        Assert.Equal(AiStudioBillingWebQuotaProvider.ExpiringSoonLabel, partial.Windows[0].Label);
        Assert.Equal(2.0, partial.Windows[0].RemainingAmount!.Value, 6);
        Assert.Equal(5.0, partial.Windows[0].TotalAmount!.Value, 6);
        Assert.Equal(AiStudioBillingWebQuotaProvider.AvailableBalanceLabel, partial.Windows[1].Label);
        Assert.Equal(5.0, partial.Windows[1].RemainingAmount!.Value, 6);
        Assert.Equal(3.0, partial.Windows[1].UsedAmount!.Value, 6);
        Assert.Equal(8.0, partial.Windows[1].TotalAmount!.Value, 6);
    }

    [Fact]
    public void ParseBillingResponse_AddsResidualPrepayBucketWhenHeadlineExceedsLotsSum()
    {
        const string prepayJson = """
            {"headline":"$8.00","lots":[{"purchased":"Dec 16, 2026","amount":"$5.00","expires":"Jan 1, 2028"}]}
            """;

        AiQuotaSnapshot snapshot = AiStudioBillingWebQuotaProvider.ParseBillingResponse("[]", null, prepayJson, Now);

        Assert.True(snapshot.Succeeded, snapshot.ErrorMessage);
        QuotaWindow available = Assert.Single(snapshot.Windows);
        Assert.Equal(AiStudioBillingWebQuotaProvider.AvailableBalanceLabel, available.Label);
        Assert.Equal(8.0, available.RemainingAmount!.Value, 6);
        Assert.Equal(0.0, available.UsedAmount!.Value, 6);
        Assert.Equal(8.0, available.TotalAmount!.Value, 6);
        Assert.Equal(new DateTimeOffset(2028, 1, 1, 23, 59, 59, Now.Offset), available.ResetsAt);
    }

    [Theory]
    [InlineData("Jan 1, 2028")]
    [InlineData("2028年1月1日")]
    [InlineData("2028-01-01")]
    public void ParseBillingResponse_ParsesLocalizedPrepayLotExpiryFormatsAndExcludesExpired(string expiryText)
    {
        string prepayJson = $$"""
            {
              "lots":[
                {"amount":"$10.00","expires":"2026-12-01"},
                {"amount":"$5.00","expires":"{{expiryText}}"}
              ]
            }
            """;

        AiQuotaSnapshot snapshot = AiStudioBillingWebQuotaProvider.ParseBillingResponse("[]", null, prepayJson, Now);

        Assert.True(snapshot.Succeeded, snapshot.ErrorMessage);
        QuotaWindow available = Assert.Single(snapshot.Windows);
        Assert.Equal(AiStudioBillingWebQuotaProvider.AvailableBalanceLabel, available.Label);
        Assert.Equal(5.0, available.RemainingAmount!.Value, 6);
        Assert.Equal(5.0, available.TotalAmount!.Value, 6);
        Assert.Equal(new DateTimeOffset(2028, 1, 1, 23, 59, 59, Now.Offset), available.ResetsAt);
    }

    [Fact]
    public void ParseBillingResponse_UsesFetchedAtOffsetForPrepayExpiry()
    {
        var fetchedAt = new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.FromHours(8));
        const string prepayJson = """
            {"lots":[{"amount":"$5.00","expires":"2026-12-22"}]}
            """;

        AiQuotaSnapshot snapshot = AiStudioBillingWebQuotaProvider.ParseBillingResponse("[]", null, prepayJson, fetchedAt);

        Assert.True(snapshot.Succeeded, snapshot.ErrorMessage);
        Assert.Equal(2, snapshot.Windows.Count);
        var expectedExpiry = new DateTimeOffset(2026, 12, 22, 23, 59, 59, TimeSpan.FromHours(8));
        Assert.Equal(expectedExpiry, snapshot.Windows[0].ResetsAt);
        Assert.Equal(expectedExpiry, snapshot.Windows[1].ResetsAt);
    }

    [Fact]
    public void ParseBillingResponse_RejectsScientificNotationPrepayAmount()
    {
        const string prepayJson = """
            {"headline":"$1e309","lots":[{"amount":"$1e100","expires":"2028-01-01"}]}
            """;

        AiQuotaSnapshot snapshot = AiStudioBillingWebQuotaProvider.ParseBillingResponse("[]", null, prepayJson, Now);

        Assert.Empty(snapshot.Windows);
    }
}
