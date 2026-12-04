using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;

namespace Pawland.Tests;

/// <summary>
/// WorkBuddy 额度源的测试（ADR-0008）：只覆盖积分汇总响应的纯函数解析。
/// 响应样本的字段名与层级取自 2026-12-02 的真实接口返回，数值与积分包编码已替换为占位值。
/// </summary>
public sealed class WorkBuddyQuotaProviderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 8, 0, 0, TimeSpan.FromHours(8));

    /// <summary>只含一个积分分组的最小成功响应。</summary>
    private const string MinimalSummaryJson =
        """
        {"data":{"SubscriptionPackageName":"体验版","CreditGroups":[
          {"Kind":"plan_base","Name":"套餐基础积分","CycleTotalCapacity":"1000","CycleRemainCapacity":"900"}]}}
        """;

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
}
