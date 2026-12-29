using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Storage;
using Pawland.Core.Weather;

namespace Pawland.Core.Capsules;

/// <summary>
/// 灵动岛槽位与卡片短文案
/// </summary>
public static class CapsuleSummary
{
    public const string TemperaturePlaceholder = "--°";
    public const string PercentPlaceholder = "--%";
    public const string MetricPlaceholder = "--";
    public const string AiPlaceholder = "--";
    public const string AiUnavailable = "未连接";

    public static string FormatTemperature(double? celsius)
    {
        if (celsius is not double value || !double.IsFinite(value))
        {
            return TemperaturePlaceholder;
        }

        double rounded = Math.Round(value, MidpointRounding.AwayFromZero);
        return string.Create(CultureInfo.InvariantCulture, $"{(int)rounded}°");
    }

    public static string FormatPercent(double? percent)
    {
        if (percent is not double value || !double.IsFinite(value))
        {
            return PercentPlaceholder;
        }

        double clamped = Math.Clamp(value, 0.0, 100.0);
        double rounded = Math.Round(clamped, MidpointRounding.AwayFromZero);
        return string.Create(CultureInfo.InvariantCulture, $"{(int)rounded}%");
    }

    public static string FormatWeatherTemperature(WeatherSnapshot? snapshot)
        => FormatTemperature(snapshot?.TemperatureCelsius);

    /// <summary>
    /// 格式化收起态温度并带摄氏度单位
    /// </summary>
    public static string FormatCapsuleTemperature(WeatherSnapshot? snapshot)
        => string.Concat(FormatTemperature(snapshot?.TemperatureCelsius), "C");

    /// <summary>
    /// 格式化降水概率与降水量短文本
    /// </summary>
    public static string FormatPrecipitation(WeatherSnapshot? snapshot)
    {
        if (snapshot?.PrecipitationProbabilityPercent is double probability && double.IsFinite(probability))
        {
            return FormatPercent(probability);
        }

        if (snapshot?.PrecipitationMillimeters is double amount && double.IsFinite(amount))
        {
            double rounded = Math.Round(amount, 1, MidpointRounding.AwayFromZero);
            return string.Create(CultureInfo.InvariantCulture, $"{rounded:0.#} mm");
        }

        return MetricPlaceholder;
    }

    /// <summary>
    /// 格式化风向与蒲福风级短文本
    /// </summary>
    public static string FormatWind(WeatherSnapshot? snapshot)
    {
        if (snapshot?.WindSpeedKilometersPerHour is not double speed || !double.IsFinite(speed))
        {
            return MetricPlaceholder;
        }

        int level = WindDirection.ToBeaufortScale(speed);
        string direction = WindDirectionLabel(snapshot);
        return direction.Length == 0
            ? string.Create(CultureInfo.InvariantCulture, $"{level} 级")
            : string.Create(CultureInfo.InvariantCulture, $"{direction}风 {level} 级");
    }

    /// <summary>
    /// 格式化相对湿度短文本
    /// </summary>
    public static string FormatHumidity(WeatherSnapshot? snapshot)
        => snapshot?.RelativeHumidityPercent is double humidity && double.IsFinite(humidity)
            ? FormatPercent(humidity)
            : MetricPlaceholder;

    private static string WindDirectionLabel(WeatherSnapshot snapshot)
    {
        // 和风天气的 windDir 自带「风」字，这里统一剥掉后再拼接风级。
        string label = snapshot.WindDirectionText.Trim().TrimEnd('风');
        if (label.Length == 0 && snapshot.WindDirectionDegrees is double degrees)
        {
            label = WindDirection.ToText(degrees);
        }

        return label;
    }

    public static bool IsBalanceProvider(AiQuotaProviderKind kind)
        => kind is AiQuotaProviderKind.WorkBuddy
            or AiQuotaProviderKind.DeepSeekWeb
            or AiQuotaProviderKind.GoogleFlowWeb
            or AiQuotaProviderKind.AiStudioBillingWeb;

    /// <summary>
    /// 判断是否为积分或余额桶双环来源
    /// </summary>
    public static bool IsCreditBucketRingProvider(AiQuotaProviderKind kind)
        => kind is AiQuotaProviderKind.WorkBuddy
            or AiQuotaProviderKind.AiStudioBillingWeb;

    /// <summary>
    /// 判断来源类型是否采用双环形态展示
    /// </summary>
    public static bool UsesRingDisplay(AiQuotaProviderKind kind)
        => Enum.IsDefined(kind) && (!IsBalanceProvider(kind) || IsCreditBucketRingProvider(kind));

    /// <summary>
    /// 判断当前快照是否具备可绘制的圆环数据
    /// </summary>
    public static bool UsesRingDisplay(AiQuotaProviderKind kind, AiQuotaSnapshot? snapshot, DateTimeOffset? now = null)
    {
        if (!UsesRingDisplay(kind))
        {
            return false;
        }

        if (snapshot is null)
        {
            return true;
        }

        return ResolveRingState(kind, snapshot, now).HasAny;
    }

    public static string DisplayNameOf(AiQuotaProviderKind kind)
        => Enum.IsDefined(kind) ? AiQuotaSettingsText.ProviderName(kind) : "模型用量";

    public static string MonogramOf(AiQuotaProviderKind kind) => kind switch
    {
        AiQuotaProviderKind.GeminiWeb => "G",
        AiQuotaProviderKind.WorkBuddy => "WB",
        AiQuotaProviderKind.OpenCodeGo => "OC",
        AiQuotaProviderKind.AntigravityWeb => "AG",
        AiQuotaProviderKind.DeepSeekWeb => "DS",
        AiQuotaProviderKind.StitchWeb => "ST",
        AiQuotaProviderKind.GoogleFlowWeb => "FL",
        AiQuotaProviderKind.AiStudioBillingWeb => "GA",
        _ => "AI",
    };

    /// <summary>
    /// 压缩来源快照为槽位摘要
    /// </summary>
    public static string FormatAiSlot(AiQuotaSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return AiPlaceholder;
        }

        if (IsBalanceProvider(snapshot.Provider)
            && ResolveBalanceSummary(snapshot) is BalanceSummary summary)
        {
            return FormatAmount(summary.Amount, summary.Unit);
        }

        QuotaWindow? amount = FirstAmountWindow(snapshot);
        if (QuotaUsage.UsedPercent(snapshot.TightestRemainingPercent()) is double used)
        {
            return FormatPercent(used);
        }

        if (amount is QuotaWindow fallback)
        {
            return FormatAmount(fallback.RemainingAmount!.Value, fallback.Unit);
        }

        // 窗口为空且同步失败时不显示 0%，避免误判为额度耗尽。
        return snapshot.Succeeded ? AiPlaceholder : AiUnavailable;
    }

    /// <summary>
    /// 提取余额类来源主展示数值与标签
    /// </summary>
    public static BalanceSummary? ResolveBalanceSummary(AiQuotaSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return null;
        }

        if (snapshot.Provider == AiQuotaProviderKind.WorkBuddy)
        {
            double? remainingCredits = null;
            double fallbackTotal = 0.0;
            bool hasFallback = false;
            double? expiringSoon = null;
            string unit = WorkBuddyQuotaProvider.CreditUnit;

            foreach (QuotaWindow window in snapshot.VisibleWindows())
            {
                if (window?.RemainingAmount is not double remaining || !double.IsFinite(remaining))
                {
                    continue;
                }

                if (string.Equals(window.Label, WorkBuddyQuotaProvider.ExpiringSoonLabel, StringComparison.Ordinal))
                {
                    expiringSoon = Math.Max(0.0, remaining);
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(window.Unit))
                {
                    unit = window.Unit;
                }

                if (string.Equals(window.Label, WorkBuddyQuotaProvider.RemainingCreditsLabel, StringComparison.Ordinal))
                {
                    remainingCredits = Math.Max(0.0, remaining);
                    continue;
                }

                fallbackTotal += Math.Max(0.0, remaining);
                hasFallback = true;
            }

            if (remainingCredits is double directTotal)
            {
                return new BalanceSummary(directTotal, unit, "可用总积分", expiringSoon);
            }

            return hasFallback ? new BalanceSummary(fallbackTotal, unit, "可用总积分", expiringSoon) : null;
        }

        if (snapshot.Provider == AiQuotaProviderKind.AiStudioBillingWeb)
        {
            QuotaWindow? available = FindWindowByLabel(snapshot, AiStudioBillingWebQuotaProvider.AvailableBalanceLabel)
                ?? FirstAmountWindow(
                    snapshot,
                    AiStudioBillingWebQuotaProvider.ExpiringSoonLabel,
                    AiStudioBillingWebQuotaProvider.OtherCreditsLabel);
            QuotaWindow? expiring = FindWindowByLabel(snapshot, AiStudioBillingWebQuotaProvider.ExpiringSoonLabel);

            double? expiringAmount = expiring?.RemainingAmount is double exp && double.IsFinite(exp) && exp > 0.0
                ? exp
                : null;

            if (available?.RemainingAmount is double availableAmount && double.IsFinite(availableAmount))
            {
                return new BalanceSummary(
                    availableAmount,
                    available.Unit,
                    AiStudioBillingWebQuotaProvider.AvailableBalanceLabel,
                    expiringAmount);
            }

            if (FindWindowByLabel(snapshot, AiStudioBillingWebQuotaProvider.OtherCreditsLabel) is QuotaWindow other
                && other.RemainingAmount is double otherAmount
                && double.IsFinite(otherAmount))
            {
                return new BalanceSummary(
                    otherAmount,
                    other.Unit,
                    AiStudioBillingWebQuotaProvider.OtherCreditsLabel,
                    expiringAmount);
            }

            if (FirstAmountWindow(snapshot, AiStudioBillingWebQuotaProvider.ExpiringSoonLabel) is QuotaWindow fallback
                && fallback.RemainingAmount is double fallbackAmount
                && double.IsFinite(fallbackAmount))
            {
                string fallbackLabel = string.IsNullOrWhiteSpace(fallback.Label)
                    ? AiStudioBillingWebQuotaProvider.AvailableBalanceLabel
                    : fallback.Label;
                return new BalanceSummary(fallbackAmount, fallback.Unit, fallbackLabel, expiringAmount);
            }

            if (FindWindowByLabel(snapshot, AiStudioBillingWebQuotaProvider.MonthlySpendLabel) is QuotaWindow spend
                && spend.UsedAmount is double used
                && double.IsFinite(used))
            {
                return new BalanceSummary(used, spend.Unit, AiStudioBillingWebQuotaProvider.MonthlySpendLabel, expiringAmount);
            }

            return null;
        }

        QuotaWindow? primary = FirstAmountWindow(snapshot);
        if (primary is null)
        {
            return null;
        }

        string label = string.IsNullOrWhiteSpace(primary.Label) ? "账户余额" : primary.Label;
        return new BalanceSummary(primary.RemainingAmount!.Value, primary.Unit, label);
    }

    /// <summary>
    /// 压缩来源快照为短周期与周两档摘要
    /// </summary>
    public static IReadOnlyList<CapsuleQuotaTier> FormatQuotaTiers(AiQuotaSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return [];
        }

        IReadOnlyList<QuotaWindow> scope = QuotaWindowClassifier.SelectTightestGroup(snapshot.VisibleWindows());
        RingWindows windows = QuotaWindowClassifier.SelectRingWindows(scope);
        var tiers = new List<CapsuleQuotaTier>(2);

        AppendTier(tiers, windows.Rolling);
        if (snapshot.Provider != AiQuotaProviderKind.StitchWeb)
        {
            AppendTier(tiers, windows.Weekly);
        }

        return tiers;
    }

    /// <summary>
    /// 取双环的已用比例，缺失的一环返回 null
    /// </summary>
    public static (double? Outer, double? Inner) RingUsedPercents(AiQuotaSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return (null, null);
        }

        QuotaRingState ring = ResolveRingState(snapshot.Provider, snapshot);
        return (ring.OuterPercent, ring.InnerPercent);
    }

    /// <summary>
    /// 解析来源的双环进度、时间刻度、着色角色与明细提示
    /// </summary>
    public static QuotaRingState ResolveRingState(
        AiQuotaProviderKind provider,
        AiQuotaSnapshot? snapshot,
        DateTimeOffset? now = null)
    {
        if (snapshot is null || !UsesRingDisplay(provider))
        {
            return QuotaRingState.Empty;
        }

        if (provider == AiQuotaProviderKind.WorkBuddy)
        {
            return ResolveCreditBucketRing(
                snapshot,
                WorkBuddyQuotaProvider.ExpiringSoonLabel,
                WorkBuddyQuotaProvider.RemainingCreditsLabel,
                "积分");
        }

        if (provider == AiQuotaProviderKind.AiStudioBillingWeb)
        {
            return ResolveCreditBucketRing(
                snapshot,
                AiStudioBillingWebQuotaProvider.ExpiringSoonLabel,
                AiStudioBillingWebQuotaProvider.AvailableBalanceLabel,
                "余额");
        }

        return ResolvePercentageRing(provider, snapshot, now ?? DateTimeOffset.Now);
    }

    /// <summary>
    /// 生成迷你双环悬停提示文案
    /// </summary>
    public static string FormatQuotaRingTooltip(
        AiQuotaSnapshot? snapshot,
        DateTimeOffset? now = null,
        string? accountDisplay = null)
    {
        if (snapshot is null)
        {
            return string.Empty;
        }

        string name = SnapshotDisplayName(snapshot, accountDisplay);
        if (!snapshot.Succeeded && snapshot.Windows.Count == 0)
        {
            return FormatFailureTooltip(name, snapshot);
        }

        DateTimeOffset current = now ?? DateTimeOffset.Now;
        if (IsCreditBucketRingProvider(snapshot.Provider))
        {
            return FormatCreditBucketTooltip(name, snapshot, current);
        }

        IReadOnlyList<CapsuleQuotaTier> tiers = FormatQuotaTiers(snapshot);
        if (tiers.Count == 0)
        {
            return string.Concat(name, FormatStatusSuffix(snapshot, current));
        }

        var parts = new StringBuilder(name);
        parts.Append(" · ");

        for (int index = 0; index < tiers.Count; index++)
        {
            if (index > 0)
            {
                parts.Append(" / ");
            }

            parts.Append(tiers[index].Label).Append(' ').Append(tiers[index].Value);
        }

        parts.Append(FormatStatusSuffix(snapshot, current));
        return parts.ToString();
    }

    /// <summary>
    /// 生成槽位悬停提示文案
    /// </summary>
    public static string FormatAiTooltip(
        AiQuotaSnapshot? snapshot,
        DateTimeOffset? now = null,
        string? accountDisplay = null)
    {
        if (snapshot is null)
        {
            return string.Empty;
        }

        string name = SnapshotDisplayName(snapshot, accountDisplay);
        if (!snapshot.Succeeded && snapshot.Windows.Count == 0)
        {
            return FormatFailureTooltip(name, snapshot);
        }

        DateTimeOffset current = now ?? DateTimeOffset.Now;
        string value = FormatAiSlot(snapshot);
        string extra = IsBalanceProvider(snapshot.Provider)
            && ResolveBalanceSummary(snapshot) is BalanceSummary summary
            && summary.ExpiringSoonAmount is double expiring
            ? string.Concat(" · 7 天内过期 ", FormatAmount(expiring, summary.Unit))
            : string.Empty;
        return string.Concat(name, "：", value, extra, FormatStatusSuffix(snapshot, current));
    }

    /// <summary>
    /// 格式化数额与单位
    /// </summary>
    public static string FormatAmount(double amount, string unit)
    {
        if (!double.IsFinite(amount))
        {
            return AiPlaceholder;
        }

        double rounded = Math.Round(amount, 2, MidpointRounding.AwayFromZero);
        if (rounded == 0.0)
        {
            rounded = 0.0;
        }

        if (unit is "$" or "¥" or "€" or "£")
        {
            return string.Concat(unit, rounded.ToString("N2", CultureInfo.InvariantCulture));
        }

        string number = rounded == Math.Truncate(rounded)
            ? rounded.ToString("N0", CultureInfo.InvariantCulture)
            : rounded.ToString("0.##", CultureInfo.InvariantCulture);

        return unit switch
        {
            "CNY" or "RMB" => string.Concat("¥", number),
            "USD" => string.Concat("$", number),
            "积分" => string.Concat(number, "分"),
            "" => number,
            _ => string.Concat(number, " ", unit),
        };
    }

    private static string SnapshotDisplayName(AiQuotaSnapshot snapshot, string? accountDisplay = null)
    {
        string baseName = string.IsNullOrWhiteSpace(snapshot.DisplayName)
            ? DisplayNameOf(snapshot.Provider)
            : snapshot.DisplayName.Trim();
        string label = !string.IsNullOrWhiteSpace(accountDisplay)
            ? accountDisplay.Trim()
            : snapshot.AccountLabel?.Trim() ?? string.Empty;

        return label.Length == 0 ? baseName : string.Concat(baseName, " · ", label);
    }

    private static string FormatFailureTooltip(string name, AiQuotaSnapshot snapshot)
    {
        string reason = string.IsNullOrWhiteSpace(snapshot.ErrorMessage)
            ? "未连接，请在设置中确认该来源已启用"
            : snapshot.ErrorMessage!.Trim().TrimEnd('。');

        return string.Concat(name, "：", reason);
    }

    private static string FormatStatusSuffix(AiQuotaSnapshot snapshot, DateTimeOffset now)
    {
        if (snapshot.IsExpiredAt(now))
        {
            string updated = snapshot.FetchedAt == default
                ? string.Empty
                : string.Concat("（", AiQuotaSettingsText.FormatTimestamp(snapshot.FetchedAt, now), " 更新）");

            return string.Concat(updated, " · 数据已过期");
        }

        return snapshot.FetchedAt == default
            ? string.Empty
            : string.Concat("（", AiQuotaSettingsText.FormatFreshUpdateText(snapshot.FetchedAt, now), "）");
    }

    private static void AppendTier(List<CapsuleQuotaTier> tiers, QuotaWindow? window)
    {
        if (UsedPercentOrNull(window) is not double used)
        {
            return;
        }

        tiers.Add(new CapsuleQuotaTier(CompactLabel(window!), FormatPercent(used), QuotaUsage.FromUsed(used)));
    }

    private static double? UsedPercentOrNull(QuotaWindow? window)
        => window?.RemainingPercent is double percent && double.IsFinite(percent)
            ? Math.Clamp(QuotaUsage.UsedPercent(percent) ?? 0.0, 0.0, 100.0)
            : null;

    // 收起态只给一个短标签，按窗口周期角色取固定用字。
    public static string CompactLabel(QuotaWindow window) => QuotaWindowClassifier.Classify(window) switch
    {
        QuotaWindowRole.Weekly => "周",
        QuotaWindowRole.Monthly => "月",
        QuotaWindowRole.Daily => "日",
        _ => "5h",
    };

    private static QuotaWindow? FirstAmountWindow(
        AiQuotaSnapshot snapshot,
        string? excludedLabel1 = null,
        string? excludedLabel2 = null)
    {
        foreach (QuotaWindow window in snapshot.VisibleWindows())
        {
            if (window?.RemainingAmount is not double amount || !double.IsFinite(amount))
            {
                continue;
            }

            if ((excludedLabel1 is not null && string.Equals(window.Label, excludedLabel1, StringComparison.Ordinal))
                || (excludedLabel2 is not null && string.Equals(window.Label, excludedLabel2, StringComparison.Ordinal)))
            {
                continue;
            }

            return window;
        }

        return null;
    }

    private static QuotaRingState ResolveCreditBucketRing(
        AiQuotaSnapshot snapshot,
        string expiringLabel,
        string remainingLabel,
        string remainingSubject)
    {
        QuotaWindow? expiringWindow = FindWindowByLabel(snapshot, expiringLabel);
        QuotaWindow? remainingWindow = FindWindowByLabel(snapshot, remainingLabel);

        double? expiringUsed = UsedPercentOrNull(expiringWindow);
        double? remainingUsed = UsedPercentOrNull(remainingWindow);

        if (!expiringUsed.HasValue && !remainingUsed.HasValue)
        {
            return QuotaRingState.Empty;
        }

        if (expiringUsed.HasValue && remainingUsed.HasValue)
        {
            return new QuotaRingState(
                expiringUsed.Value,
                OuterPacePercent: null,
                QuotaRingColorRole.Caution,
                remainingUsed.Value,
                InnerPacePercent: null,
                QuotaRingColorRole.Info,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"外环：7 天内过期已用 {(int)Math.Round(expiringUsed.Value, MidpointRounding.AwayFromZero)}% · 内环：{remainingSubject}已用 {(int)Math.Round(remainingUsed.Value, MidpointRounding.AwayFromZero)}%"));
        }

        if (remainingUsed.HasValue)
        {
            return new QuotaRingState(
                remainingUsed.Value,
                OuterPacePercent: null,
                QuotaRingColorRole.Info,
                InnerPercent: null,
                InnerPacePercent: null,
                QuotaRingColorRole.Semantic,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"外环：{remainingSubject}已用 {(int)Math.Round(remainingUsed.Value, MidpointRounding.AwayFromZero)}%"));
        }

        return new QuotaRingState(
            expiringUsed!.Value,
            OuterPacePercent: null,
            QuotaRingColorRole.Caution,
            InnerPercent: null,
            InnerPacePercent: null,
            QuotaRingColorRole.Semantic,
            string.Create(
                CultureInfo.InvariantCulture,
                $"外环：7 天内过期已用 {(int)Math.Round(expiringUsed.Value, MidpointRounding.AwayFromZero)}%"));
    }

    private static QuotaRingState ResolvePercentageRing(
        AiQuotaProviderKind provider,
        AiQuotaSnapshot snapshot,
        DateTimeOffset now)
    {
        IReadOnlyList<QuotaWindow> scope = QuotaWindowClassifier.SelectTightestGroup(snapshot.VisibleWindows());
        RingWindows rings = QuotaWindowClassifier.SelectRingWindows(scope);

        double? outerUsed = UsedPercentOrNull(rings.Rolling);
        double? innerUsed = provider == AiQuotaProviderKind.StitchWeb ? null : UsedPercentOrNull(rings.Weekly);

        if (!outerUsed.HasValue && !innerUsed.HasValue)
        {
            return QuotaRingState.Empty;
        }

        double? outerPace = outerUsed.HasValue ? QuotaCyclePace.ElapsedPercent(rings.Rolling, now) : null;
        double? innerPace = innerUsed.HasValue ? QuotaCyclePace.ElapsedPercent(rings.Weekly, now) : null;

        var builder = new StringBuilder();
        if (outerUsed.HasValue && rings.Rolling is not null)
        {
            AppendRingTooltipPart(builder, "外环", rings.Rolling, outerUsed.Value, outerPace);
        }

        if (innerUsed.HasValue && rings.Weekly is not null)
        {
            if (builder.Length > 0)
            {
                builder.Append(" · ");
            }

            AppendRingTooltipPart(builder, "内环", rings.Weekly, innerUsed.Value, innerPace);
        }

        return new QuotaRingState(
            outerUsed,
            outerPace,
            QuotaRingColorRole.Semantic,
            innerUsed,
            innerPace,
            QuotaRingColorRole.Semantic,
            builder.Length > 0 ? builder.ToString() : null);
    }

    private static void AppendRingTooltipPart(
        StringBuilder builder,
        string ringName,
        QuotaWindow window,
        double usedPercent,
        double? pacePercent)
    {
        int usedInt = (int)Math.Round(usedPercent, MidpointRounding.AwayFromZero);
        builder.Append(CultureInfo.InvariantCulture, $"{ringName}：{CompactLabel(window)} {usedInt}%");

        if (pacePercent is double pace && double.IsFinite(pace))
        {
            int paceInt = (int)Math.Round(Math.Clamp(pace, 0.0, 100.0), MidpointRounding.AwayFromZero);
            builder.Append(CultureInfo.InvariantCulture, $"（时间 {paceInt}%）");
        }
    }

    private static string FormatCreditBucketTooltip(string name, AiQuotaSnapshot snapshot, DateTimeOffset now)
    {
        string expiringLabel = snapshot.Provider == AiQuotaProviderKind.WorkBuddy
            ? WorkBuddyQuotaProvider.ExpiringSoonLabel
            : AiStudioBillingWebQuotaProvider.ExpiringSoonLabel;
        string remainingLabel = snapshot.Provider == AiQuotaProviderKind.WorkBuddy
            ? WorkBuddyQuotaProvider.RemainingCreditsLabel
            : AiStudioBillingWebQuotaProvider.AvailableBalanceLabel;

        double? expiringUsed = UsedPercentOrNull(FindWindowByLabel(snapshot, expiringLabel));
        double? remainingUsed = UsedPercentOrNull(FindWindowByLabel(snapshot, remainingLabel));

        string? body = null;
        if (ResolveBalanceSummary(snapshot) is BalanceSummary summary)
        {
            var builder = new StringBuilder(FormatAmount(summary.Amount, summary.Unit));
            bool matchesPrimaryRemaining = snapshot.Provider == AiQuotaProviderKind.WorkBuddy
                || string.Equals(summary.Label, remainingLabel, StringComparison.Ordinal);
            if (matchesPrimaryRemaining && remainingUsed is double remPct)
            {
                builder.Append(
                    CultureInfo.InvariantCulture,
                    $"（已用 {(int)Math.Round(remPct, MidpointRounding.AwayFromZero)}%）");
            }

            if (summary.ExpiringSoonAmount is double expiring)
            {
                builder.Append(" / 7 天内过期 ").Append(FormatAmount(expiring, summary.Unit));
                if (expiringUsed is double expPct)
                {
                    builder.Append(
                        CultureInfo.InvariantCulture,
                        $"（已用 {(int)Math.Round(expPct, MidpointRounding.AwayFromZero)}%）");
                }
            }

            body = builder.ToString();
        }
        else
        {
            body = ResolveRingState(snapshot.Provider, snapshot, now).DetailTooltip;
        }

        string suffix = FormatStatusSuffix(snapshot, now);
        return string.IsNullOrEmpty(body)
            ? string.Concat(name, suffix)
            : string.Concat(name, " · ", body, suffix);
    }

    private static QuotaWindow? FindWindowByLabel(AiQuotaSnapshot snapshot, string label)
    {
        foreach (QuotaWindow window in snapshot.VisibleWindows())
        {
            if (window is not null && string.Equals(window.Label, label, StringComparison.Ordinal))
            {
                return window;
            }
        }

        return null;
    }
}

/// <summary>
/// 双环额度着色角色
/// </summary>
public enum QuotaRingColorRole
{
    Semantic = 0,
    Caution = 1,
    Info = 2,
}

/// <summary>
/// 双环展示状态与提示文案
/// </summary>
public sealed record QuotaRingState(
    double? OuterPercent,
    double? OuterPacePercent,
    QuotaRingColorRole OuterColor,
    double? InnerPercent,
    double? InnerPacePercent,
    QuotaRingColorRole InnerColor,
    string? DetailTooltip)
{
    public static QuotaRingState Empty { get; } = new(
        OuterPercent: null,
        OuterPacePercent: null,
        QuotaRingColorRole.Semantic,
        InnerPercent: null,
        InnerPacePercent: null,
        QuotaRingColorRole.Semantic,
        DetailTooltip: null);

    public bool HasOuter => OuterPercent.HasValue;

    public bool HasInner => InnerPercent.HasValue;

    public bool HasAny => HasOuter || HasInner;
}

/// <summary>
/// 余额类来源主指标摘要
/// </summary>
public readonly record struct BalanceSummary(
    double Amount,
    string Unit,
    string Label,
    double? ExpiringSoonAmount = null);

/// <summary>
/// 收起态额度单档摘要
/// </summary>
public readonly record struct CapsuleQuotaTier(string Label, string Value, QuotaUsageTone Tone);

/// <summary>
/// 后台刷新指数退避计算
/// </summary>
internal static class BackoffCalculator
{
    private const int MaxExponent = 6;

    internal static DateTimeOffset ComputeNextAttempt(
        DateTimeOffset lastAttemptAt,
        TimeSpan baseInterval,
        int consecutiveFailures,
        TimeSpan maxBackoff)
    {
        DateTimeOffset next = lastAttemptAt + baseInterval;

        if (consecutiveFailures > 0)
        {
            double factor = Math.Pow(2.0, Math.Min(consecutiveFailures, MaxExponent));
            TimeSpan backoff = TimeSpan.FromTicks((long)Math.Min(baseInterval.Ticks * factor, maxBackoff.Ticks));
            DateTimeOffset retry = lastAttemptAt + backoff;
            if (retry > next)
            {
                next = retry;
            }
        }

        return next;
    }
}

/// <summary>
/// 通用原子 JSON 缓存
/// </summary>
public sealed class JsonFileCache<T>
    where T : class
{
    public const string CorruptFileSuffix = ".corrupt";

    private readonly Lock _gate = new();
    private readonly string _filePath;
    private readonly JsonTypeInfo<T> _typeInfo;

    public JsonFileCache(string filePath, JsonTypeInfo<T> typeInfo)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(typeInfo);

        _filePath = filePath;
        _typeInfo = typeInfo;
    }

    public string FilePath => _filePath;

    public string CorruptFilePath => _filePath + CorruptFileSuffix;

    /// <summary>
    /// 读取缓存内容
    /// </summary>
    public T? Load()
    {
        lock (_gate)
        {
            if (!File.Exists(_filePath))
            {
                return null;
            }

            try
            {
                // 允许删除共享，避免写入方替换文件时互相阻塞。
                using var stream = new FileStream(
                    _filePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read | FileShare.Delete);

                T? value = JsonSerializer.Deserialize(stream, _typeInfo);
                if (value is not null)
                {
                    return value;
                }
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException)
            {
                // 内容损坏时隔离原文件后按无缓存处理。
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 文件被占用或权限不足时暂不隔离，保持原文件。
                return null;
            }

            Quarantine();
            return null;
        }
    }

    /// <summary>
    /// 原子写入缓存文件
    /// </summary>
    public void Save(T value)
    {
        ArgumentNullException.ThrowIfNull(value);

        lock (_gate)
        {
            AtomicFile.WriteJson(_filePath, value, _typeInfo);
        }
    }

    public bool Delete()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(_filePath))
                {
                    return false;
                }

                File.Delete(_filePath);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    private void Quarantine()
    {
        try
        {
            File.Move(_filePath, CorruptFilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 文件被其他进程占用时保持原样。
        }
    }
}

/// <summary>
/// 胶囊与缓存序列化上下文
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    UseStringEnumConverter = true,
    WriteIndented = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(WeatherSnapshot))]
[JsonSerializable(typeof(AiQuotaSnapshot))]
[JsonSerializable(typeof(AiQuotaCacheState))]
[JsonSerializable(typeof(WeatherLocationMapState))]
public sealed partial class CapsulesJsonContext : JsonSerializerContext
{
}
