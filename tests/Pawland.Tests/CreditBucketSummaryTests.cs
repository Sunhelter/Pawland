using Pawland.Core.Capsules;

namespace Pawland.Tests;

/// <summary>
/// 公共积分与赠金汇总纯函数单元测试
/// </summary>
public sealed class CreditBucketSummaryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 10, 0, 0, TimeSpan.FromHours(8));

    [Fact]
    public void Aggregate_NullBuckets_ThrowsArgumentNullException()
        => Assert.Throws<ArgumentNullException>(() => CreditBucketSummary.Aggregate(null!, Now));

    [Fact]
    public void Aggregate_EmptyBuckets_ReturnsEmptyMetrics()
    {
        CreditBucketMetrics metrics = CreditBucketSummary.Aggregate([], Now, TimeSpan.FromDays(7));

        Assert.False(metrics.HasBuckets);
        Assert.Equal(0.0, metrics.TotalRemaining);
        Assert.Equal(0.0, metrics.TotalUsed);
        Assert.Equal(0.0, metrics.TotalCapacity);
        Assert.Null(metrics.RemainingPercent);
        Assert.Null(metrics.NearestExpiry);
        Assert.Equal(0.0, metrics.ExpiringRemaining);
        Assert.Equal(0.0, metrics.ExpiringTotal);
        Assert.Null(metrics.ExpiringNearestExpiry);
    }

    [Fact]
    public void Aggregate_IgnoresExpiredAndInvalidEntriesAndComputesTotals()
    {
        CreditBucket[] buckets =
        [
            new("valid-a", 4.70, 5.30, 10.00, "$", Now.AddDays(5)),
            new("valid-b-over", 12.00, 0.00, 10.00, "$", Now.AddDays(12)),
            new("valid-no-total", 3.00, 1.00, 0.00, "$", null),
            new("expired-at-now", 50.00, 0.00, 50.00, "$", Now),
            new("expired-past", 20.00, 5.00, 25.00, "$", Now.AddMinutes(-1)),
            new("nan-remain", double.NaN, 0.0, 10.0, "$", Now.AddDays(2)),
            new("inf-total", 1.0, 0.0, double.PositiveInfinity, "$", Now.AddDays(2)),
            new("neg-used", 1.0, -0.5, 10.0, "$", Now.AddDays(2)),
            new("neg-remain", -1.0, 0.0, 10.0, "$", Now.AddDays(2)),
        ];

        CreditBucketMetrics metrics = CreditBucketSummary.Aggregate(buckets, Now, TimeSpan.FromDays(7));

        Assert.True(metrics.HasBuckets);
        Assert.Equal(19.70, metrics.TotalRemaining, 6);
        Assert.Equal(6.30, metrics.TotalUsed, 6);
        // valid-a 容量 10 + valid-b-over 容量按 Math.Max(10, 12) = 12 + valid-no-total 0 = 22。
        Assert.Equal(22.00, metrics.TotalCapacity, 6);
        Assert.Equal(19.70 / 22.00 * 100.0, metrics.RemainingPercent!.Value, 4);
        Assert.Equal(Now.AddDays(5), metrics.NearestExpiry);

        Assert.Equal(4.70, metrics.ExpiringRemaining, 6);
        Assert.Equal(10.00, metrics.ExpiringTotal, 6);
        Assert.Equal(Now.AddDays(5), metrics.ExpiringNearestExpiry);
    }

    [Fact]
    public void Aggregate_ExpiringWindowBoundary_IncludesExactHorizonAndExcludesBeyond()
    {
        TimeSpan window = TimeSpan.FromDays(7);
        CreditBucket[] buckets =
        [
            new("at-horizon", 15.0, 5.0, 20.0, "积分", Now.Add(window)),
            new("after-horizon", 30.0, 10.0, 40.0, "积分", Now.Add(window).AddTicks(1)),
        ];

        CreditBucketMetrics metrics = CreditBucketSummary.Aggregate(buckets, Now, window);

        Assert.True(metrics.HasBuckets);
        Assert.Equal(45.0, metrics.TotalRemaining, 6);
        Assert.Equal(60.0, metrics.TotalCapacity, 6);
        Assert.Equal(75.0, metrics.RemainingPercent!.Value, 6);
        Assert.Equal(Now.Add(window), metrics.NearestExpiry);
        Assert.Equal(15.0, metrics.ExpiringRemaining, 6);
        Assert.Equal(20.0, metrics.ExpiringTotal, 6);
        Assert.Equal(Now.Add(window), metrics.ExpiringNearestExpiry);
    }

    [Fact]
    public void Aggregate_WithoutCapacityOrNonPositiveWindow_HandlesNullPercentAndZeroExpiring()
    {
        CreditBucket[] buckets =
        [
            new("no-cap", 100.0, 0.0, 0.0, "积分", Now.AddDays(2)),
        ];

        CreditBucketMetrics metrics = CreditBucketSummary.Aggregate(buckets, Now, TimeSpan.Zero);

        Assert.True(metrics.HasBuckets);
        Assert.Equal(100.0, metrics.TotalRemaining, 6);
        Assert.Equal(0.0, metrics.TotalCapacity, 6);
        Assert.Null(metrics.RemainingPercent);
        Assert.Equal(Now.AddDays(2), metrics.NearestExpiry);
        Assert.Equal(0.0, metrics.ExpiringRemaining, 6);
        Assert.Equal(0.0, metrics.ExpiringTotal, 6);
        Assert.Null(metrics.ExpiringNearestExpiry);
    }

    [Fact]
    public void Aggregate_ClampsRemainingPercentAt100WhenNoTotalExceedsRemaining()
    {
        CreditBucket[] buckets =
        [
            new("with-cap", 5.0, 0.0, 10.0, "$", null),
            new("bonus-without-cap", 8.0, 0.0, 0.0, "$", null),
        ];

        CreditBucketMetrics metrics = CreditBucketSummary.Aggregate(buckets, Now);

        Assert.Equal(13.0, metrics.TotalRemaining, 6);
        Assert.Equal(10.0, metrics.TotalCapacity, 6);
        Assert.Equal(100.0, metrics.RemainingPercent!.Value, 6);
    }

    [Fact]
    public void Aggregate_HugeOverflowingBuckets_DoesNotProduceInfinityOrNaN()
    {
        CreditBucket[] buckets =
        [
            new("huge-1", double.MaxValue * 0.8, 0.0, double.MaxValue * 0.8, "$", null),
            new("huge-2", double.MaxValue * 0.8, 0.0, double.MaxValue * 0.8, "$", null),
        ];

        CreditBucketMetrics metrics = CreditBucketSummary.Aggregate(buckets, Now);

        Assert.True(double.IsFinite(metrics.TotalRemaining));
        Assert.True(double.IsFinite(metrics.TotalCapacity));
        Assert.True(metrics.RemainingPercent is null || double.IsFinite(metrics.RemainingPercent.Value));
    }
}
