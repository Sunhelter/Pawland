using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;

namespace Pawland.Tests;

/// <summary>
/// WorkBuddy 额度源的测试（ADR-0008）：只覆盖积分汇总响应的纯函数解析。
/// 响应样本沿用真实接口返回字段名与层级，数值与积分包编码已替换为占位值。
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
    public void ParseResourceSummary_WithPackages_AggregatesExpiringCreditsWithinSevenDays()
    {
        long threeDaysEpoch = Now.AddDays(3).ToUnixTimeMilliseconds();
        long eightDaysEpoch = Now.AddDays(8).ToUnixTimeMilliseconds();
        long twoDaysEpoch = Now.AddDays(2).ToUnixTimeMilliseconds();

        string freePackages =
            $$"""
            {
              "code": 0,
              "data": {
                "Accounts": [
                  {
                    "AccountId": "acc-soon",
                    "Status": 0,
                    "CycleCapacityRemainPrecise": "21.33",
                    "DeductionEndTime": {{threeDaysEpoch}}
                  },
                  {
                    "AccountId": "acc-later",
                    "Status": 0,
                    "CycleCapacityRemainPrecise": "500",
                    "DeductionEndTime": {{eightDaysEpoch}}
                  },
                  {
                    "AccountId": "acc-inactive",
                    "Status": 2,
                    "CycleCapacityRemainPrecise": "100",
                    "DeductionEndTime": {{twoDaysEpoch}}
                  }
                ]
              }
            }
            """;

        string paidPackages =
            $$"""
            {
              "code": 0,
              "data": {
                "Accounts": [
                  {
                    "AccountId": "acc-soon",
                    "Status": 0,
                    "CycleCapacityRemainPrecise": "21.33",
                    "DeductionEndTime": {{threeDaysEpoch}}
                  },
                  {
                    "AccountId": "acc-paid-lump",
                    "Status": 0,
                    "CycleCapacityRemainPrecise": "0",
                    "CapacityRemainPrecise": "50.5",
                    "CycleEndTime": "2026-12-07 20:00:00"
                  }
                ]
              }
            }
            """;

        AiQuotaSnapshot snapshot = WorkBuddyQuotaProvider.ParseResourceSummary(
            SummaryJson,
            freePackages,
            paidPackages,
            Now);

        Assert.True(snapshot.Succeeded);
        Assert.Equal(5, snapshot.Windows.Count);

        QuotaWindow expiring = Assert.Single(
            snapshot.Windows,
            window => window.Label == WorkBuddyQuotaProvider.ExpiringSoonLabel);
        Assert.Equal(71.83, expiring.RemainingAmount!.Value, 6);
        Assert.Equal(WorkBuddyQuotaProvider.CreditUnit, expiring.Unit);
        Assert.Equal(Now.AddDays(3), expiring.ResetsAt);
    }

    [Fact]
    public void ParseResourceSummary_WithEmptyPackages_AddsZeroExpiringSoonWindow()
    {
        const string emptyAccounts = """{ "code": 0, "data": { "Accounts": [] } }""";

        AiQuotaSnapshot snapshot = WorkBuddyQuotaProvider.ParseResourceSummary(
            SummaryJson,
            emptyAccounts,
            emptyAccounts,
            Now);

        Assert.True(snapshot.Succeeded);
        QuotaWindow expiring = Assert.Single(
            snapshot.Windows,
            window => window.Label == WorkBuddyQuotaProvider.ExpiringSoonLabel);
        Assert.Equal(0.0, expiring.RemainingAmount!.Value, 6);
        Assert.Null(expiring.ResetsAt);
    }
}
