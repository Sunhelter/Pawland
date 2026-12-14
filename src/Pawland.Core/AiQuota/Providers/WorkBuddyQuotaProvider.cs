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

    private static readonly TimeSpan ExpiringHorizon = TimeSpan.FromDays(7);
    private static readonly TimeSpan ServiceTimeOffset = TimeSpan.FromHours(8);
    private static readonly string[] PackageRemainFields =
    [
        "CycleCapacityRemainPrecise",
        "CycleCapacityRemain",
        "CapacityRemainPrecise",
        "CapacityRemain",
    ];

    public AiQuotaProviderKind Kind => AiQuotaProviderKind.WorkBuddy;

    public string DisplayName => "WorkBuddy";

    public static AiQuotaSnapshot ParseResourceSummary(string? json, DateTimeOffset fetchedAt)
        => ParseResourceSummary(json, freePackagesJson: null, paidPackagesJson: null, fetchedAt);

    /// <summary>
    /// 解析汇总接口并在提供明细响应时附加七天内过期积分窗口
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

            var windows = new List<QuotaWindow>();

            // 仅读取接口给出的分组明细；Packages 为同一额度的重复视图。
            AppendCreditGroups(root, windows);

            if (windows.Count == 0)
            {
                return snapshot.AsFailure("WorkBuddy 额度接口未返回可用的积分分组。");
            }

            AppendExpiringSoonWindow(freePackagesJson, paidPackagesJson, fetchedAt, windows);

            snapshot.Windows = windows;
            return snapshot;
        }
    }

    private static void AppendCreditGroups(JsonElement root, List<QuotaWindow> windows)
    {
        if (!AiQuotaText.TryGetProperty(root, "CreditGroups", out JsonElement groups)
            || groups.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (JsonElement group in groups.EnumerateArray())
        {
            if (group.ValueKind != JsonValueKind.Object
                || AiQuotaText.ReadString(group, "Name") is not { Length: > 0 } name
                || AiQuotaText.ReadNumber(group, "CycleRemainCapacity") is not double remaining
                || !double.IsFinite(remaining))
            {
                continue;
            }

            windows.Add(new QuotaWindow
            {
                Label = name,
                RemainingAmount = remaining,
                RemainingPercent = AiQuotaText.ReadNumber(group, "CycleTotalCapacity")
                    is double total && total > 0
                    ? Math.Clamp(remaining / total * 100.0, 0.0, 100.0)
                    : null,
                Unit = CreditUnit,
            });
        }
    }

    private static void AppendExpiringSoonWindow(
        string? freePackagesJson,
        string? paidPackagesJson,
        DateTimeOffset fetchedAt,
        List<QuotaWindow> windows)
    {
        if (string.IsNullOrWhiteSpace(freePackagesJson) && string.IsNullOrWhiteSpace(paidPackagesJson))
        {
            return;
        }

        var seenPackageIds = new HashSet<string>(StringComparer.Ordinal);
        bool hasPackageData = false;
        double expiringTotal = 0.0;
        DateTimeOffset? nearestExpiry = null;
        DateTimeOffset horizon = fetchedAt.Add(ExpiringHorizon);

        hasPackageData |= CollectExpiringPackages(
            freePackagesJson,
            fetchedAt,
            horizon,
            seenPackageIds,
            ref expiringTotal,
            ref nearestExpiry);

        hasPackageData |= CollectExpiringPackages(
            paidPackagesJson,
            fetchedAt,
            horizon,
            seenPackageIds,
            ref expiringTotal,
            ref nearestExpiry);

        if (!hasPackageData)
        {
            return;
        }

        windows.Add(new QuotaWindow
        {
            Label = ExpiringSoonLabel,
            RemainingAmount = expiringTotal,
            Unit = CreditUnit,
            ResetsAt = nearestExpiry,
            ResetPrecision = nearestExpiry.HasValue ? ResetTimePrecision.Second : ResetTimePrecision.Unknown,
        });
    }

    private static bool CollectExpiringPackages(
        string? json,
        DateTimeOffset fetchedAt,
        DateTimeOffset horizon,
        HashSet<string> seenPackageIds,
        ref double expiringTotal,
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

                if (ReadPackageRemaining(item) is not double amount
                    || !double.IsFinite(amount)
                    || amount <= 0.0)
                {
                    continue;
                }

                if (ReadPackageExpiry(item) is not DateTimeOffset expiry
                    || expiry <= fetchedAt
                    || expiry > horizon)
                {
                    continue;
                }

                expiringTotal += amount;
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
}
