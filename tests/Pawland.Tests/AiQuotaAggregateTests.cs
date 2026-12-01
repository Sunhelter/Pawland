using Pawland.Core.Capsules;

namespace Pawland.Tests;

/// <summary>多源额度聚合的测试：只取百分比窗口，取最紧的一个（ADR-0007）。</summary>
public sealed class AiQuotaAggregateTests
{
    [Fact]
    public void Create_PicksTightestPercentWindowAcrossProviders()
    {
        AiQuotaSnapshot[] snapshots =
        [
            new()
            {
                Provider = AiQuotaProviderKind.GeminiWeb,
                Succeeded = true,
                Windows =
                [
                    new QuotaWindow { Label = "每周", RemainingPercent = 72.0 },
                    new QuotaWindow { Label = "5 小时", RemainingPercent = 48.5 },
                ],
            },
            new()
            {
                Provider = AiQuotaProviderKind.WorkBuddy,
                Succeeded = true,
                Windows =
                [
                    new QuotaWindow { Label = "本月积分", RemainingPercent = 12.0 },
                ],
            },
        ];

        AiQuotaAggregate aggregate = AiQuotaAggregate.Create(snapshots);

        Assert.Equal(AiQuotaProviderKind.WorkBuddy, aggregate.TightestProvider);
        Assert.Equal("本月积分", aggregate.TightestLabel);
        Assert.Equal(12.0, aggregate.TightestRemainingPercent!.Value, 6);
        Assert.Equal(0.12, aggregate.TightestRemainingRatio!.Value, 6);
        Assert.Equal(2, aggregate.ProviderCount);
        Assert.Equal(0, aggregate.FailedProviderCount);
    }

    [Fact]
    public void Create_IgnoresNonPercentageAndNonFiniteWindows()
    {
        AiQuotaSnapshot[] snapshots =
        [
            new()
            {
                Provider = AiQuotaProviderKind.OpenCodeGo,
                Windows =
                [
                    new QuotaWindow { Label = "剩余次数", RemainingAmount = 5, Unit = "次" },
                    new QuotaWindow { Label = "每周", RemainingPercent = double.NaN },
                    new QuotaWindow { Label = "每月", RemainingPercent = 250.0 },
                ],
            },
        ];

        AiQuotaAggregate aggregate = AiQuotaAggregate.Create(snapshots);

        // 只在百分比窗口里挑；越界值裁剪到 100，NaN 直接跳过。
        Assert.Equal("每月", aggregate.TightestLabel);
        Assert.Equal(100.0, aggregate.TightestRemainingPercent!.Value, 6);
    }

    [Fact]
    public void Create_SkipsFailedProvidersButCountsThem()
    {
        AiQuotaSnapshot[] snapshots =
        [
            new()
            {
                Provider = AiQuotaProviderKind.AntigravityWeb,
                Succeeded = false,
                ErrorMessage = "未找到已打开的面板",
                Windows = [new QuotaWindow { Label = "每周", RemainingPercent = 1.0 }],
            },
            new()
            {
                Provider = AiQuotaProviderKind.GeminiWeb,
                Succeeded = true,
                Windows = [new QuotaWindow { Label = "每周", RemainingPercent = 60.0 }],
            },
        ];

        AiQuotaAggregate aggregate = AiQuotaAggregate.Create(snapshots);

        Assert.Equal(AiQuotaProviderKind.GeminiWeb, aggregate.TightestProvider);
        Assert.Equal(60.0, aggregate.TightestRemainingPercent!.Value, 6);
        Assert.Equal(2, aggregate.ProviderCount);
        Assert.Equal(1, aggregate.FailedProviderCount);
    }

    [Fact]
    public void Create_WithoutPercentageWindows_ReturnsEmptyAggregate()
    {
        AiQuotaAggregate aggregate = AiQuotaAggregate.Create([]);

        Assert.Null(aggregate.TightestProvider);
        Assert.Null(aggregate.TightestLabel);
        Assert.Null(aggregate.TightestRemainingPercent);
        Assert.Null(aggregate.TightestRemainingRatio);
        Assert.Equal(0, aggregate.ProviderCount);
    }

    [Fact]
    public void Create_ToleratesNullElementsAndNullWindowLists()
    {
        var snapshot = new AiQuotaSnapshot { Provider = AiQuotaProviderKind.WorkBuddy, Windows = null! };

        AiQuotaAggregate aggregate = AiQuotaAggregate.Create([snapshot, null!]);

        Assert.Empty(snapshot.Windows);
        Assert.Equal(1, aggregate.ProviderCount);
        Assert.Null(aggregate.TightestRemainingPercent);
    }

    [Fact]
    public void Snapshot_TightestRemainingPercent_UsesOwnWindows()
    {
        var snapshot = new AiQuotaSnapshot
        {
            Windows =
            [
                new QuotaWindow { Label = "每周", RemainingPercent = 80.0 },
                new QuotaWindow { Label = "5 小时", RemainingPercent = 25.0 },
            ],
        };

        Assert.Equal(25.0, snapshot.TightestRemainingPercent()!.Value, 6);
        Assert.True(snapshot.Windows[0].IsPercentage);
        Assert.False(new QuotaWindow { RemainingAmount = 3 }.IsPercentage);
    }

    [Fact]
    public void Create_CountsFailedProvidersOncePerKind()
    {
        AiQuotaSnapshot[] snapshots =
        [
            new() { Provider = AiQuotaProviderKind.WorkBuddy, Succeeded = false, ErrorMessage = "未登录" },
            new() { Provider = AiQuotaProviderKind.WorkBuddy, Succeeded = false, ErrorMessage = "超时" },
            new()
            {
                Provider = AiQuotaProviderKind.GeminiWeb,
                Windows = [new QuotaWindow { Label = "每周", RemainingPercent = 40.0 }],
            },
        ];

        AiQuotaAggregate aggregate = AiQuotaAggregate.Create(snapshots);

        // 同一来源的多条失败快照只算一次，FailedProviderCount 不会超过 ProviderCount。
        Assert.Equal(2, aggregate.ProviderCount);
        Assert.Equal(1, aggregate.FailedProviderCount);
    }

    [Fact]
    public void Create_RejectsNullSequence()
    {
        Assert.Throws<ArgumentNullException>(() => AiQuotaAggregate.Create(null!));
    }
}
