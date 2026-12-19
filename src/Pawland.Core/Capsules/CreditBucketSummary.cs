namespace Pawland.Core.Capsules;

/// <summary>
/// 积分或赠金单包条目
/// </summary>
public readonly record struct CreditBucket(
    string Name,
    double Remaining,
    double Used,
    double Total,
    string Unit,
    DateTimeOffset? ExpiresAt,
    bool IsEligible = true);

/// <summary>
/// 积分或赠金汇总指标
/// </summary>
public sealed record CreditBucketMetrics(
    bool HasBuckets,
    double TotalRemaining,
    double TotalUsed,
    double TotalCapacity,
    double? RemainingPercent,
    DateTimeOffset? NearestExpiry,
    double ExpiringRemaining,
    double ExpiringTotal,
    DateTimeOffset? ExpiringNearestExpiry);

/// <summary>
/// 积分或赠金包聚合器
/// </summary>
public static class CreditBucketSummary
{
    /// <summary>
    /// 聚合未过期的有效积分或赠金条目
    /// </summary>
    public static CreditBucketMetrics Aggregate(
        IReadOnlyList<CreditBucket> buckets,
        DateTimeOffset now,
        TimeSpan? expiringWindow = null)
    {
        ArgumentNullException.ThrowIfNull(buckets);

        bool hasBuckets = false;
        double totalRemaining = 0.0;
        double totalUsed = 0.0;
        double totalCapacity = 0.0;
        DateTimeOffset? nearestExpiry = null;

        bool trackExpiring = expiringWindow is TimeSpan window && window > TimeSpan.Zero;
        DateTimeOffset expiringHorizon = default;
        if (trackExpiring)
        {
            TimeSpan span = expiringWindow!.Value;
            expiringHorizon = span > DateTimeOffset.MaxValue - now
                ? DateTimeOffset.MaxValue
                : now.Add(span);
        }

        double expiringRemaining = 0.0;
        double expiringTotal = 0.0;
        DateTimeOffset? expiringNearestExpiry = null;

        foreach (CreditBucket bucket in buckets)
        {
            if (!double.IsFinite(bucket.Remaining) || bucket.Remaining < 0.0
                || !double.IsFinite(bucket.Used) || bucket.Used < 0.0
                || !double.IsFinite(bucket.Total) || bucket.Total < 0.0)
            {
                continue;
            }

            if (bucket.ExpiresAt is DateTimeOffset expiry && expiry <= now)
            {
                continue;
            }

            hasBuckets = true;
            totalRemaining += bucket.Remaining;
            totalUsed += bucket.Used;

            double bucketCapacity = bucket.Total > 0.0
                ? Math.Max(bucket.Total, bucket.Remaining)
                : 0.0;
            if (bucketCapacity > 0.0)
            {
                totalCapacity += bucketCapacity;
            }

            if (bucket.ExpiresAt is DateTimeOffset validExpiry)
            {
                if (nearestExpiry is null || validExpiry < nearestExpiry.Value)
                {
                    nearestExpiry = validExpiry;
                }

                if (trackExpiring && validExpiry <= expiringHorizon)
                {
                    expiringRemaining += bucket.Remaining;
                    if (bucketCapacity > 0.0)
                    {
                        expiringTotal += bucketCapacity;
                    }

                    if (expiringNearestExpiry is null || validExpiry < expiringNearestExpiry.Value)
                    {
                        expiringNearestExpiry = validExpiry;
                    }
                }
            }
        }

        double? remainingPercent = totalCapacity > 0.0
            ? Math.Clamp(totalRemaining / totalCapacity * 100.0, 0.0, 100.0)
            : null;

        return new CreditBucketMetrics(
            hasBuckets,
            totalRemaining,
            totalUsed,
            totalCapacity,
            remainingPercent,
            nearestExpiry,
            expiringRemaining,
            expiringTotal,
            expiringNearestExpiry);
    }
}
