using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;

namespace Pawland.Tests;

/// <summary>
/// WorkBuddy 额度源纯函数解析测试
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
    public void ParseResourceSummary_ReturnsSingleRemainingCreditsWindowWithoutLegacyGroupBreakdown()
    {
        AiQuotaSnapshot snapshot = WorkBuddyQuotaProvider.ParseResourceSummary(SummaryJson, Now);

        Assert.True(snapshot.Succeeded);
        Assert.Null(snapshot.ErrorMessage);
        Assert.Equal(AiQuotaProviderKind.WorkBuddy, snapshot.Provider);
        Assert.Equal("体验版", snapshot.PlanName);

        QuotaWindow remaining = Assert.Single(snapshot.Windows);
        Assert.Equal(WorkBuddyQuotaProvider.RemainingCreditsLabel, remaining.Label);
        Assert.Equal(1239.19, remaining.RemainingAmount!.Value, 6);
        Assert.Equal(6650.0, remaining.TotalAmount!.Value, 6);
        Assert.Equal(1239.19 / 6650.0 * 100.0, remaining.RemainingPercent!.Value, 4);
        Assert.Equal(WorkBuddyQuotaProvider.CreditUnit, remaining.Unit);

        Assert.DoesNotContain(snapshot.Windows, window => window.Label is "套餐基础积分" or "套餐赠送积分" or "购买积分" or "平台奖励积分");
    }

    [Fact]
    public void ParseResourceSummary_ReadsThousandSeparatedStringsAndFallsBackToCreditGroups()
    {
        AiQuotaSnapshot snapshot = WorkBuddyQuotaProvider.ParseResourceSummary(
            """
            { "CreditGroups": [
                { "Name": "套餐基础积分", "CycleTotalCapacity": "2,000", "CycleRemainCapacity": "1,500.50" } ] }
            """,
            Now);

        Assert.True(snapshot.Succeeded);
        QuotaWindow window = Assert.Single(snapshot.Windows);
        Assert.Equal(WorkBuddyQuotaProvider.RemainingCreditsLabel, window.Label);
        Assert.Equal(1500.50, window.RemainingAmount!.Value, 6);
        Assert.Equal(2000.0, window.TotalAmount!.Value, 6);
        Assert.Equal(75.025, window.RemainingPercent!.Value, 3);
    }

    [Fact]
    public void ParseResourceSummary_EnsuresTotalCapacityIsAtLeastRemainingCredits()
    {
        AiQuotaSnapshot snapshot = WorkBuddyQuotaProvider.ParseResourceSummary(
            """
            {
              "TotalCredits": "1200",
              "CreditGroups": [
                { "Name": "套餐基础积分", "CycleTotalCapacity": "800", "CycleRemainCapacity": "800" }
              ]
            }
            """,
            Now);

        Assert.True(snapshot.Succeeded);
        QuotaWindow window = Assert.Single(snapshot.Windows);
        Assert.Equal(1200.0, window.RemainingAmount!.Value, 6);
        Assert.Equal(1200.0, window.TotalAmount!.Value, 6);
        Assert.Equal(100.0, window.RemainingPercent!.Value, 6);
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
    public void ParseResourceSummary_WithPackages_BuildsExpiringSoonAndRemainingCreditsWindows()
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
                    "CycleCapacitySizePrecise": "100",
                    "DeductionEndTime": {{threeDaysEpoch}}
                  },
                  {
                    "AccountId": "acc-later",
                    "Status": 0,
                    "CycleCapacityRemainPrecise": "500",
                    "CapacitySize": "2000",
                    "DeductionEndTime": {{eightDaysEpoch}}
                  },
                  {
                    "AccountId": "acc-inactive",
                    "Status": 2,
                    "CycleCapacityRemainPrecise": "100",
                    "CycleCapacitySizePrecise": "500",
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
                    "CycleCapacitySizePrecise": "100",
                    "DeductionEndTime": {{threeDaysEpoch}}
                  },
                  {
                    "AccountId": "acc-paid-lump",
                    "Status": 0,
                    "CycleCapacityRemainPrecise": "0",
                    "CapacityRemainPrecise": "50.5",
                    "OriginalCapacity": "200",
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
        Assert.Equal(2, snapshot.Windows.Count);

        QuotaWindow expiring = snapshot.Windows[0];
        Assert.Equal(WorkBuddyQuotaProvider.ExpiringSoonLabel, expiring.Label);
        Assert.Equal(71.83, expiring.RemainingAmount!.Value, 6);
        Assert.Equal(300.0, expiring.TotalAmount!.Value, 6);
        Assert.Equal(71.83 / 300.0 * 100.0, expiring.RemainingPercent!.Value, 4);
        Assert.Equal(WorkBuddyQuotaProvider.CreditUnit, expiring.Unit);
        Assert.Equal(Now.AddDays(3), expiring.ResetsAt);

        // 有效包原始上限累加：100 + 2000 + 200 = 2300（acc-soon 去重，acc-inactive 过滤）。
        QuotaWindow remaining = snapshot.Windows[1];
        Assert.Equal(WorkBuddyQuotaProvider.RemainingCreditsLabel, remaining.Label);
        Assert.Equal(1239.19, remaining.RemainingAmount!.Value, 6);
        Assert.Equal(2300.0, remaining.TotalAmount!.Value, 6);
        Assert.Equal(1239.19 / 2300.0 * 100.0, remaining.RemainingPercent!.Value, 4);
    }

    [Fact]
    public void ParseResourceSummary_WithEmptyPackages_AddsZeroExpiringSoonAndFallsBackToGroupsCapacity()
    {
        const string emptyAccounts = """{ "code": 0, "data": { "Accounts": [] } }""";

        AiQuotaSnapshot snapshot = WorkBuddyQuotaProvider.ParseResourceSummary(
            SummaryJson,
            emptyAccounts,
            emptyAccounts,
            Now);

        Assert.True(snapshot.Succeeded);
        Assert.Equal(2, snapshot.Windows.Count);

        QuotaWindow expiring = snapshot.Windows[0];
        Assert.Equal(WorkBuddyQuotaProvider.ExpiringSoonLabel, expiring.Label);
        Assert.Equal(0.0, expiring.RemainingAmount!.Value, 6);
        Assert.Null(expiring.TotalAmount);
        Assert.Null(expiring.RemainingPercent);
        Assert.Null(expiring.ResetsAt);

        QuotaWindow remaining = snapshot.Windows[1];
        Assert.Equal(WorkBuddyQuotaProvider.RemainingCreditsLabel, remaining.Label);
        Assert.Equal(1239.19, remaining.RemainingAmount!.Value, 6);
        Assert.Equal(6650.0, remaining.TotalAmount!.Value, 6);
    }
}
