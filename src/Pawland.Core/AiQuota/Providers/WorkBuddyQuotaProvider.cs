using System.Globalization;
using System.Text.Json;
using Pawland.Core.Capsules;

namespace Pawland.Core.AiQuota.Providers;

/// <summary>
/// WorkBuddy 网页额度源
/// </summary>
public sealed class WorkBuddyQuotaProvider : IAiQuotaProvider
{
    // 协议常量：只读汇总与积分包明细接口路径、用量页地址及展示文案。
    public const string SummaryApiPath = "/billing/meter/get-user-resource-summary";
    public const string FreePackagesApiPath = "/billing/meter/get-user-resource-free-packages";
    public const string PaidPackagesApiPath = "/billing/meter/get-user-resource-paid-packages";
    public const string UsagePageUrl = "https://www.workbuddy.cn/profile/plans-usage#usage-detail";
    public const string CreditUnit = "积分";
    public const string ExpiringSoonLabel = "7 天内过期积分";
    public const string RemainingCreditsLabel = "剩余积分";

    private static readonly TimeSpan ExpiringHorizon = TimeSpan.FromDays(7);
    private static readonly TimeSpan ServiceTimeOffset = TimeSpan.FromHours(8);
    private static readonly string[] PackageRemainFields =
    [
        "CycleCapacityRemainPrecise",
        "CycleCapacityRemain",
        "CapacityRemainPrecise",
        "CapacityRemain",
    ];

    private static readonly string[] PackageTotalFields =
    [
        "CycleCapacitySizePrecise",
        "CycleCapacitySize",
        "CapacitySizePrecise",
        "CapacitySize",
        "CycleTotalCapacity",
        "TotalCapacity",
        "OriginalCapacity",
        "Capacity",
    ];

    public AiQuotaProviderKind Kind => AiQuotaProviderKind.WorkBuddy;

    public string DisplayName => "WorkBuddy";

    public static AiQuotaSnapshot ParseResourceSummary(string? json, DateTimeOffset fetchedAt)
        => ParseResourceSummary(json, freePackagesJson: null, paidPackagesJson: null, fetchedAt);

    /// <summary>
    /// 解析汇总接口与积分包明细为七天内过期积分与剩余积分窗口
    /// </summary>
    public static AiQuotaSnapshot ParseResourceSummary(
        string? summaryJson,
        string? freePackagesJson,
        string? paidPackagesJson,
        DateTimeOffset fetchedAt)
    {
        AiQuotaSnapshot snapshot = AiQuotaText.CreateSnapshot(AiQuotaProviderKind.WorkBuddy, "WorkBuddy", fetchedAt);

        if (string.IsNullOrWhiteSpace(summaryJson))
        {
            return snapshot.AsFailure("WorkBuddy 额度接口未返回内容。");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(summaryJson);
        }
        catch (JsonException)
        {
            return snapshot.AsFailure("WorkBuddy 额度接口返回的内容无法解析，接口结构可能已变更。");
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return snapshot.AsFailure("WorkBuddy 额度接口返回的数据结构无法识别。");
            }

            // 兼容 { "code": 0, "data": { ... } } 包装结构。
            if (AiQuotaText.TryGetProperty(root, "data", out JsonElement data)
                && data.ValueKind == JsonValueKind.Object)
            {
                root = data;
            }

            snapshot.PlanName = AiQuotaText.ReadString(root, "SubscriptionPackageName", "subscriptionPackageName");

            if (!TryReadSummaryCredits(root, out double totalRemaining, out double groupsTotalCapacity))
            {
                return snapshot.AsFailure("WorkBuddy 额度接口未返回可用的积分分组。");
            }

            PackageMetrics packages = CollectPackageMetrics(freePackagesJson, paidPackagesJson, fetchedAt);
            var windows = new List<QuotaWindow>(2);

            if (packages.HasPackageData)
            {
                double? expiringTotal = packages.ExpiringTotal > 0.0
                    ? Math.Max(packages.ExpiringTotal, packages.ExpiringRemaining)
                    : null;
                double? expiringPercent = expiringTotal is double total && total > 0.0
                    ? Math.Clamp(packages.ExpiringRemaining / total * 100.0, 0.0, 100.0)
                    : null;

                windows.Add(new QuotaWindow
                {
                    Label = ExpiringSoonLabel,
                    RemainingAmount = packages.ExpiringRemaining,
                    TotalAmount = expiringTotal,
                    RemainingPercent = expiringPercent,
                    Unit = CreditUnit,
                    ResetsAt = packages.NearestExpiry,
                    ResetPrecision = packages.NearestExpiry.HasValue ? ResetTimePrecision.Second : ResetTimePrecision.Unknown,
                });
            }

            double rawTotalCapacity = packages.ActiveTotal > 0.0 ? packages.ActiveTotal : groupsTotalCapacity;
            double? remainingTotalCapacity = rawTotalCapacity > 0.0
                ? Math.Max(rawTotalCapacity, totalRemaining)
                : null;
            double? remainingPercent = remainingTotalCapacity is double capacity && capacity > 0.0
                ? Math.Clamp(totalRemaining / capacity * 100.0, 0.0, 100.0)
                : null;

            windows.Add(new QuotaWindow
            {
                Label = RemainingCreditsLabel,
                RemainingAmount = totalRemaining,
                TotalAmount = remainingTotalCapacity,
                RemainingPercent = remainingPercent,
                Unit = CreditUnit,
            });

            snapshot.Windows = windows;
            return snapshot;
        }
    }

    private static bool TryReadSummaryCredits(
        JsonElement root,
        out double totalRemaining,
        out double groupsTotalCapacity)
    {
        totalRemaining = 0.0;
        groupsTotalCapacity = 0.0;

        bool hasGroups = false;
        double groupsRemaining = 0.0;

        if (AiQuotaText.TryGetProperty(root, "CreditGroups", out JsonElement groups)
            && groups.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement group in groups.EnumerateArray())
            {
                if (group.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                if (AiQuotaText.ReadNumber(group, "CycleRemainCapacity") is double remain
                    && double.IsFinite(remain)
                    && remain >= 0.0)
                {
                    groupsRemaining += remain;
                    hasGroups = true;
                }

                if (AiQuotaText.ReadNumber(group, "CycleTotalCapacity") is double total
                    && double.IsFinite(total)
                    && total > 0.0)
                {
                    groupsTotalCapacity += total;
                }
            }
        }

        if (AiQuotaText.ReadNumber(root, "TotalCredits", "totalCredits") is double totalCredits
            && double.IsFinite(totalCredits)
            && totalCredits >= 0.0)
        {
            totalRemaining = totalCredits;
            return true;
        }

        if (hasGroups)
        {
            totalRemaining = groupsRemaining;
            return true;
        }

        return false;
    }

    private static PackageMetrics CollectPackageMetrics(
        string? freePackagesJson,
        string? paidPackagesJson,
        DateTimeOffset fetchedAt)
    {
        if (string.IsNullOrWhiteSpace(freePackagesJson) && string.IsNullOrWhiteSpace(paidPackagesJson))
        {
            return default;
        }

        var seenPackageIds = new HashSet<string>(StringComparer.Ordinal);
        bool hasPackageData = false;
        double expiringRemaining = 0.0;
        double expiringTotal = 0.0;
        double activeTotal = 0.0;
        DateTimeOffset? nearestExpiry = null;
        DateTimeOffset horizon = fetchedAt.Add(ExpiringHorizon);

        hasPackageData |= CollectPackagesFromJson(
            freePackagesJson,
            fetchedAt,
            horizon,
            seenPackageIds,
            ref expiringRemaining,
            ref expiringTotal,
            ref activeTotal,
            ref nearestExpiry);

        hasPackageData |= CollectPackagesFromJson(
            paidPackagesJson,
            fetchedAt,
            horizon,
            seenPackageIds,
            ref expiringRemaining,
            ref expiringTotal,
            ref activeTotal,
            ref nearestExpiry);

        return new PackageMetrics(hasPackageData, expiringRemaining, expiringTotal, activeTotal, nearestExpiry);
    }

    private static bool CollectPackagesFromJson(
        string? json,
        DateTimeOffset fetchedAt,
        DateTimeOffset horizon,
        HashSet<string> seenPackageIds,
        ref double expiringRemaining,
        ref double expiringTotal,
        ref double activeTotal,
        ref DateTimeOffset? nearestExpiry)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return false;
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (AiQuotaText.TryGetProperty(root, "code", out JsonElement codeElement)
                && codeElement.ValueKind == JsonValueKind.Number
                && codeElement.TryGetInt32(out int code)
                && code != 0)
            {
                return false;
            }

            if (AiQuotaText.TryGetProperty(root, "data", out JsonElement data)
                && data.ValueKind == JsonValueKind.Object)
            {
                root = data;
            }

            if (!AiQuotaText.TryGetProperty(root, "Accounts", out JsonElement accounts)
                || accounts.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            foreach (JsonElement item in accounts.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                string packageId = AiQuotaText.ReadString(item, "AccountId", "ResourceId");
                if (packageId.Length > 0 && !seenPackageIds.Add(packageId))
                {
                    continue;
                }

                // 仅统计有效中的积分包（Status == 0），过滤退费、已过期与已耗尽条目。
                if (AiQuotaText.ReadNumber(item, "Status") is double status && Math.Abs(status) > 0.001)
                {
                    continue;
                }

                if (ReadPackageExpiry(item) is not DateTimeOffset expiry || expiry <= fetchedAt)
                {
                    continue;
                }

                double? packageTotal = ReadPackageTotal(item);
                if (packageTotal is double totalCapacity && totalCapacity > 0.0)
                {
                    activeTotal += totalCapacity;
                }

                if (expiry > horizon)
                {
                    continue;
                }

                if (ReadPackageRemaining(item) is not double amount
                    || !double.IsFinite(amount)
                    || amount <= 0.0)
                {
                    continue;
                }

                expiringRemaining += amount;
                if (packageTotal is double expiringCapacity && expiringCapacity > 0.0)
                {
                    expiringTotal += Math.Max(expiringCapacity, amount);
                }

                if (nearestExpiry is null || expiry < nearestExpiry.Value)
                {
                    nearestExpiry = expiry;
                }
            }

            return true;
        }
    }

    private static double? ReadPackageRemaining(JsonElement item)
    {
        foreach (string field in PackageRemainFields)
        {
            if (AiQuotaText.ReadNumber(item, field) is double value
                && double.IsFinite(value)
                && value > 0.0)
            {
                return value;
            }
        }

        return null;
    }

    private static double? ReadPackageTotal(JsonElement item)
    {
        foreach (string field in PackageTotalFields)
        {
            if (AiQuotaText.ReadNumber(item, field) is double value
                && double.IsFinite(value)
                && value > 0.0)
            {
                return value;
            }
        }

        return null;
    }

    private static DateTimeOffset? ReadPackageExpiry(JsonElement item)
    {
        if (AiQuotaText.ReadTimestamp(item, "DeductionEndTime") is DateTimeOffset epochExpiry)
        {
            return epochExpiry;
        }

        string raw = AiQuotaText.ReadString(item, "CycleEndTime", "ExpiredTime");
        if (raw.Length == 0)
        {
            return null;
        }

        if (HasExplicitOffset(raw)
            && DateTimeOffset.TryParse(
                raw,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out DateTimeOffset withOffset))
        {
            return withOffset;
        }

        if (DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime naive))
        {
            return naive.Kind == DateTimeKind.Utc
                ? new DateTimeOffset(naive, TimeSpan.Zero)
                : new DateTimeOffset(DateTime.SpecifyKind(naive, DateTimeKind.Unspecified), ServiceTimeOffset);
        }

        return null;
    }

    private static bool HasExplicitOffset(string text)
    {
        if (text.EndsWith('Z') || text.EndsWith('z') || text.Contains('+', StringComparison.Ordinal))
        {
            return true;
        }

        int lastColon = text.LastIndexOf(':');
        return lastColon >= 0 && text.LastIndexOf('-') > lastColon;
    }

    private readonly record struct PackageMetrics(
        bool HasPackageData,
        double ExpiringRemaining,
        double ExpiringTotal,
        double ActiveTotal,
        DateTimeOffset? NearestExpiry);
}
