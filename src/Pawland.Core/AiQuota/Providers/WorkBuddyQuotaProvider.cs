using System.Text.Json;
using Pawland.Core.Capsules;

namespace Pawland.Core.AiQuota.Providers;

/// <summary>
/// WorkBuddy（含 CodeBuddy）额度源（ADR-0008）：提供积分汇总接口响应的纯函数解析与协议常量。
/// </summary>
/// <remarks>
/// <para>数据由篡改猴脚本在浏览器内请求只读汇总接口后推送，应用不持有凭据也不发起外部请求。</para>
/// <para>积分明细按套餐类型分组成窗口：<c>plan_base</c> 套餐基础、<c>plan_bonus</c> 加赠、
/// <c>addon</c> 加量包、<c>benefit</c> 赠送，单位统一为「积分」。</para>
/// </remarks>
public sealed class WorkBuddyQuotaProvider : IAiQuotaProvider
{
    // 协议常量：站点根地址、只读汇总接口路径、用量页地址与额度展示单位。
    public const string DefaultSiteUrl = "https://www.workbuddy.cn";
    public const string SummaryApiPath = "/billing/meter/get-user-resource-summary";
    public const string UsagePageUrl = "https://www.workbuddy.cn/profile/plans-usage#usage-detail";
    public const string CreditUnit = "积分";

    /// <inheritdoc />
    public AiQuotaProviderKind Kind => AiQuotaProviderKind.WorkBuddy;

    /// <inheritdoc />
    public string DisplayName => "WorkBuddy";

    /// <summary>解析资源汇总接口响应；无可用积分明细时返回失败快照。</summary>
    public static AiQuotaSnapshot ParseResourceSummary(string? json, DateTimeOffset fetchedAt)
    {
        AiQuotaSnapshot snapshot = AiQuotaText.CreateSnapshot(AiQuotaProviderKind.WorkBuddy, "WorkBuddy", fetchedAt);

        if (string.IsNullOrWhiteSpace(json))
        {
            return snapshot.AsFailure("WorkBuddy 额度接口未返回内容。");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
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

            snapshot.Windows = windows;
            return snapshot;
        }
    }

    /// <summary>将接口返回的积分分组逐项转换为额度窗口（<paramref name="root"/> 已解包 <c>data</c>）。</summary>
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
}
