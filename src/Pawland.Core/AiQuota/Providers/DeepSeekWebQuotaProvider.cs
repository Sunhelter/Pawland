using System.Text.Json;
using Pawland.Core.Capsules;

namespace Pawland.Core.AiQuota.Providers;

/// <summary>
/// DeepSeek Web 额度源（ADR-0008）：提供三个只读接口响应的纯函数解析与协议常量。
/// </summary>
/// <remarks>
/// 数据由篡改猴脚本在浏览器内请求用量接口后推送，应用不持有令牌且不发起外部请求；
/// 解析逻辑均为无状态纯函数。
/// </remarks>
public sealed class DeepSeekWebQuotaProvider : IAiQuotaProvider
{
    // 协议常量：站点根地址、用量页地址与三个只读接口路径。
    public const string SiteUrl = "https://platform.deepseek.com";
    public const string UsagePageUrl = "https://platform.deepseek.com/usage";
    public const string SummaryApiPath = "/api/v0/users/get_user_summary";
    public const string AmountApiPath = "/api/v0/usage/by_api_key/amount";
    public const string CostApiPath = "/api/v0/usage/by_api_key/cost";

    /// <summary>窗口数量上限，避免接口异常返回大量条目导致卡片过长。</summary>
    private const int MaxWindowCount = 40;

    private static readonly TimeSpan OneDay = TimeSpan.FromDays(1.0);

    /// <inheritdoc />
    public AiQuotaProviderKind Kind => AiQuotaProviderKind.DeepSeekWeb;

    /// <inheritdoc />
    public string DisplayName => "DeepSeek";

    /// <summary>
    /// 按页面使用的时区计算「今天」的查询区间：<c>start</c> 为当地零点，<c>end</c> 为次日零点，
    /// <c>tz</c> 为与 UTC 的秒差（GMT+8 为 28800）。
    /// </summary>
    public static (long Start, long End, int Tz) BuildRange(DateTimeOffset now)
    {
        var midnight = new DateTimeOffset(now.Year, now.Month, now.Day, 0, 0, 0, now.Offset);
        return (midnight.ToUnixTimeSeconds(), midnight.AddDays(1).ToUnixTimeSeconds(), (int)now.Offset.TotalSeconds);
    }

    /// <summary>
    /// 将三个只读接口的响应合并为单个快照：余额取自汇总接口，时段用量取自 amount 与 cost 接口；
    /// 任一响应缺失、报错或无可用窗口时返回失败快照。
    /// </summary>
    public static AiQuotaSnapshot ParseSnapshot(
        string? summaryJson,
        string? amountJson,
        string? costJson,
        DateTimeOffset fetchedAt)
    {
        AiQuotaSnapshot snapshot = AiQuotaText.CreateSnapshot(AiQuotaProviderKind.DeepSeekWeb, "DeepSeek", fetchedAt);

        if (string.IsNullOrWhiteSpace(summaryJson)
            || string.IsNullOrWhiteSpace(amountJson)
            || string.IsNullOrWhiteSpace(costJson))
        {
            return snapshot.AsFailure("DeepSeek 额度接口未返回完整内容，请稍后重试。");
        }

        var windows = new List<QuotaWindow>();

        try
        {
            using JsonDocument summary = JsonDocument.Parse(summaryJson);
            using JsonDocument amount = JsonDocument.Parse(amountJson);
            using JsonDocument cost = JsonDocument.Parse(costJson);

            if (!TryReadBizData(summary.RootElement, out JsonElement summaryBiz)
                || !TryReadBizData(amount.RootElement, out JsonElement amountBiz)
                || !TryReadBizData(cost.RootElement, out JsonElement costBiz))
            {
                return snapshot.AsFailure("DeepSeek 额度接口返回异常，请确认用量页仍处于登录状态。");
            }

            AppendWalletWindows(summaryBiz, windows);
            AppendCostTotals(summaryBiz, "累计消费金额", windows);
            AppendUsageWindows(amountBiz, costBiz, windows);
        }
        catch (JsonException)
        {
            return snapshot.AsFailure("DeepSeek 额度接口返回的内容无法解析，接口结构可能已变更。");
        }
        catch (ArgumentException)
        {
            return snapshot.AsFailure("DeepSeek 额度接口返回的数据无法识别。");
        }

        if (windows.Count == 0)
        {
            return snapshot.AsFailure("DeepSeek 额度接口未返回可用的余额或用量数据。");
        }

        snapshot.Windows = windows;
        return snapshot;
    }

    /// <summary>判断接口的 <c>code</c> / <c>biz_code</c> 是否为 0，并取出 <c>biz_data</c>。</summary>
    private static bool TryReadBizData(JsonElement root, out JsonElement bizData)
    {
        bizData = default;

        if (root.ValueKind != JsonValueKind.Object
            || AiQuotaText.ReadNumber(root, "code") is not double code
            || code != 0.0
            || !AiQuotaText.TryGetProperty(root, "data", out JsonElement data)
            || data.ValueKind != JsonValueKind.Object
            || AiQuotaText.ReadNumber(data, "biz_code") is not double bizCode
            || bizCode != 0.0)
        {
            return false;
        }

        return AiQuotaText.TryGetProperty(data, "biz_data", out bizData)
            && bizData.ValueKind == JsonValueKind.Object;
    }

    /// <summary>把汇总接口里的充值与赠送钱包、累计消费转成余额窗口。</summary>
    private static void AppendWalletWindows(JsonElement bizData, List<QuotaWindow> windows)
    {
        AppendWalletGroup(bizData, "normal_wallets", "充值余额", windows);
        AppendWalletGroup(bizData, "bonus_wallets", "赠送余额", windows);
    }

    /// <summary>将指定钱包数组字段转换为余额窗口。</summary>
    private static void AppendWalletGroup(
        JsonElement bizData,
        string field,
        string label,
        List<QuotaWindow> windows)
    {
        if (!AiQuotaText.TryGetProperty(bizData, field, out JsonElement wallets)
            || wallets.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (JsonElement wallet in wallets.EnumerateArray())
        {
            if (wallet.ValueKind != JsonValueKind.Object
                || ReadFiniteNumber(AiQuotaText.ReadNumber(wallet, "balance")) is not double balance)
            {
                continue;
            }

            AddWindow(windows, new QuotaWindow
            {
                Label = label,
                RemainingAmount = balance,
                Unit = AiQuotaText.ReadString(wallet, "currency"),
            });
        }
    }

    /// <summary>将累计消费总额转换为窗口。</summary>
    private static void AppendCostTotals(JsonElement bizData, string label, List<QuotaWindow> windows)
    {
        if (!AiQuotaText.TryGetProperty(bizData, "total_costs", out JsonElement totals)
            || totals.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (JsonElement total in totals.EnumerateArray())
        {
            if (total.ValueKind != JsonValueKind.Object
                || ReadFiniteNumber(AiQuotaText.ReadNumber(total, "amount")) is not double amount)
            {
                continue;
            }

            AddWindow(windows, new QuotaWindow
            {
                Label = label,
                RemainingAmount = amount,
                Unit = AiQuotaText.ReadString(total, "currency"),
            });
        }
    }

    /// <summary>把 amount / cost 接口的时段统计转为窗口；指标名直接保留接口字段名。</summary>
    private static void AppendUsageWindows(
        JsonElement amountBiz,
        JsonElement costBiz,
        List<QuotaWindow> windows)
    {
        string period = DescribePeriod(amountBiz);
        var counters = new Dictionary<string, double>(StringComparer.Ordinal);

        if (AiQuotaText.TryGetProperty(amountBiz, "series", out JsonElement series)
            && series.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in series.EnumerateArray())
            {
                AccumulateUsage(item, "buckets", "usage", counters);
            }
        }

        foreach ((string name, double value) in counters.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            AddWindow(windows, new QuotaWindow
            {
                Label = PeriodLabel(period, name),
                RemainingAmount = value,
                Unit = UnitForCounter(name),
            });
        }

        if (AiQuotaText.TryGetProperty(amountBiz, "function_series", out JsonElement functions)
            && functions.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement function in functions.EnumerateArray())
            {
                if (function.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var functionCounters = new Dictionary<string, double>(StringComparer.Ordinal);
                AccumulateUsage(function, "buckets", "usage", functionCounters);
                string unit = AiQuotaText.ReadString(function, "unit");

                foreach ((string name, double value) in functionCounters.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                {
                    AddWindow(windows, new QuotaWindow
                    {
                        Group = AiQuotaText.ReadString(function, "model"),
                        Label = PeriodLabel(period, name),
                        RemainingAmount = value,
                        Unit = unit,
                    });
                }
            }
        }

        if (AiQuotaText.TryGetProperty(costBiz, "data", out JsonElement costGroups)
            && costGroups.ValueKind == JsonValueKind.Array)
        {
            var costs = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (JsonElement group in costGroups.EnumerateArray())
            {
                if (group.ValueKind != JsonValueKind.Object
                    || !AiQuotaText.TryGetProperty(group, "series", out JsonElement costSeries)
                    || costSeries.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                string currency = AiQuotaText.ReadString(group, "currency");
                foreach (JsonElement item in costSeries.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object
                        || !AiQuotaText.TryGetProperty(item, "buckets", out JsonElement buckets)
                        || buckets.ValueKind != JsonValueKind.Array)
                    {
                        continue;
                    }

                    foreach (JsonElement bucket in buckets.EnumerateArray())
                    {
                        if (ReadFiniteNumber(AiQuotaText.ReadNumber(bucket, "cost")) is double number)
                        {
                            costs[currency] = costs.GetValueOrDefault(currency) + number;
                        }
                    }
                }
            }

            foreach ((string currency, double value) in costs.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                AddWindow(windows, new QuotaWindow
                {
                    Label = PeriodLabel(period, "消费金额"),
                    RemainingAmount = value,
                    Unit = currency,
                });
            }
        }
    }

    /// <summary>拼接时段与指标名；接口未提供时段时不保留前导空格。</summary>
    private static string PeriodLabel(string period, string name)
        => period.Length > 0 ? $"{period} {name}" : name;

    /// <summary>按接口提供的 start / end 生成时段标签；未提供时间时返回空串。</summary>
    private static string DescribePeriod(JsonElement amountBiz)
    {
        double? start = AiQuotaText.ReadNumber(amountBiz, "start");
        double? end = AiQuotaText.ReadNumber(amountBiz, "end");
        if (start is not double from || end is not double to || to <= from)
        {
            return string.Empty;
        }

        double days = Math.Round((to - from) / OneDay.TotalSeconds);
        if (days <= 1.0)
        {
            return "今天";
        }

        return $"近 {days:0} 天";
    }

    /// <summary>累加一组 buckets 中的用量字段，字段名沿用接口原文。</summary>
    private static void AccumulateUsage(
        JsonElement item,
        string bucketsField,
        string usageField,
        Dictionary<string, double> totals)
    {
        if (item.ValueKind != JsonValueKind.Object
            || !AiQuotaText.TryGetProperty(item, bucketsField, out JsonElement buckets)
            || buckets.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (JsonElement bucket in buckets.EnumerateArray())
        {
            if (bucket.ValueKind != JsonValueKind.Object
                || !AiQuotaText.TryGetProperty(bucket, usageField, out JsonElement usage)
                || usage.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            foreach (JsonProperty counter in usage.EnumerateObject())
            {
                if (ReadFiniteNumber(AiQuotaText.ReadNumber(usage, counter.Name)) is double value)
                {
                    totals[counter.Name] = totals.GetValueOrDefault(counter.Name) + value;
                }
            }
        }
    }

    /// <summary>按接口字段名返回展示单位；未知字段不附带单位。</summary>
    private static string UnitForCounter(string name)
        => string.Equals(name, "REQUEST", StringComparison.OrdinalIgnoreCase)
            ? "次"
            : name.Contains("TOKEN", StringComparison.OrdinalIgnoreCase) ? "Tokens" : string.Empty;

    /// <summary>仅接受有限数值，避免将 NaN 或 Infinity 写入快照。</summary>
    private static double? ReadFiniteNumber(double? value)
        => value is double number && double.IsFinite(number) ? number : null;

    /// <summary>追加窗口，达到上限后忽略其余项。</summary>
    private static void AddWindow(List<QuotaWindow> windows, QuotaWindow window)
    {
        if (windows.Count < MaxWindowCount)
        {
            windows.Add(window);
        }
    }
}
