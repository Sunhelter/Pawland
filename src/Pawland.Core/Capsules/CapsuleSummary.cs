using System.Globalization;

namespace Pawland.Core.Capsules;

/// <summary>
/// 收起态灵动岛与展开卡片的短文案（ADR-0007）。槽位宽度只有几十像素，
/// 这里统一产出最短形态：温度取整到度、百分比取整到 1%、余额保留必要小数。
/// </summary>
/// <remarks>
/// <para>没有可用数据时统一返回占位符而不是隐藏：胶囊宽度档位是预设的，隐藏槽位会让内容整体位移。</para>
/// <para>未知或采集失败一律不写成 <c>0%</c>：失败展示「未连接」，没有数值展示占位符，
/// 避免把「不知道」误读成「额度用光」。</para>
/// </remarks>
public static class CapsuleSummary
{
    /// <summary>温度缺失时的占位符。</summary>
    public const string TemperaturePlaceholder = "--°";

    /// <summary>百分比缺失时的占位符。</summary>
    public const string PercentPlaceholder = "--%";

    /// <summary>模型用量槽位无数据时的占位符。</summary>
    public const string AiPlaceholder = "--";

    /// <summary>模型用量来源未连接或同步失败时的短提示。</summary>
    public const string AiUnavailable = "未连接";

    /// <summary>将温度格式化为整数加度数符号。</summary>
    /// <param name="celsius">摄氏温度，可以为 <see langword="null"/> 或非有限数。</param>
    /// <returns>形如 <c>24°</c> 的文本；无可用数值时返回 <see cref="TemperaturePlaceholder"/>。</returns>
    public static string FormatTemperature(double? celsius)
    {
        if (celsius is not double value || !double.IsFinite(value))
        {
            return TemperaturePlaceholder;
        }

        double rounded = Math.Round(value, MidpointRounding.AwayFromZero);
        return string.Create(CultureInfo.InvariantCulture, $"{(int)rounded}°");
    }

    /// <summary>将百分比格式化为整数百分比文本（兼用于已用与剩余比例）。</summary>
    /// <param name="percent">0 到 100 的百分比，可以为 <see langword="null"/> 或非有限数。</param>
    /// <returns>形如 <c>84%</c> 的文本；无可用数值时返回 <see cref="PercentPlaceholder"/>。</returns>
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

    /// <summary>获取天气快照对应的胶囊温度文本。</summary>
    /// <param name="snapshot">天气快照，可以为 <see langword="null"/>。</param>
    /// <returns>形如 <c>24°</c> 的文本；无快照或无温度时返回占位符。</returns>
    public static string FormatWeatherTemperature(WeatherSnapshot? snapshot)
        => FormatTemperature(snapshot?.TemperatureCelsius);

    /// <summary>判断来源是否以余额或积分作为主指标。</summary>
    /// <param name="kind">模型用量来源。</param>
    /// <returns>WorkBuddy 积分与 DeepSeek 账户余额返回 <see langword="true"/>。</returns>
    public static bool IsBalanceProvider(AiQuotaProviderKind kind)
        => kind is AiQuotaProviderKind.WorkBuddy or AiQuotaProviderKind.DeepSeekWeb;

    /// <summary>获取来源的简短展示名，用于卡片标题与提示。</summary>
    /// <param name="kind">模型用量来源。</param>
    /// <returns>展示名称；未定义来源返回「模型用量」。</returns>
    public static string DisplayNameOf(AiQuotaProviderKind kind)
        => Enum.IsDefined(kind) ? AiQuotaSettingsText.ProviderName(kind) : "模型用量";

    /// <summary>获取圆环中心使用的平台短标识（两个字母以内）。</summary>
    /// <param name="kind">模型用量来源。</param>
    /// <returns>形如 <c>G</c>、<c>WB</c> 的短标识。</returns>
    public static string MonogramOf(AiQuotaProviderKind kind) => kind switch
    {
        AiQuotaProviderKind.GeminiWeb => "G",
        AiQuotaProviderKind.WorkBuddy => "WB",
        AiQuotaProviderKind.OpenCodeGo => "OC",
        AiQuotaProviderKind.AntigravityWeb => "AG",
        AiQuotaProviderKind.DeepSeekWeb => "DS",
        AiQuotaProviderKind.StitchWeb => "ST",
        _ => "AI",
    };

    /// <summary>将单个来源的快照压缩为收起态槽位摘要文本。</summary>
    /// <param name="snapshot">当前轮播到的来源快照，可以为 <see langword="null"/>。</param>
    /// <returns>
    /// 百分比类返回形如 <c>84%</c>（已用比例，与双环弧长、三档语义色同一口径），
    /// 余额类返回形如 <c>¥24.5</c> 或 <c>1,280分</c>；
    /// 无数据时返回占位符，未连接或失败时返回「未连接」。
    /// </returns>
    public static string FormatAiSlot(AiQuotaSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return AiPlaceholder;
        }

        QuotaWindow? amount = FirstAmountWindow(snapshot);
        if (IsBalanceProvider(snapshot.Provider) && amount is QuotaWindow wallet)
        {
            return FormatAmount(wallet.RemainingAmount!.Value, wallet.Unit);
        }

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
    /// 生成收起态槽位的悬停提示：包含来源名称、数值或失败原因及更新时间（统一不带句末句号）。
    /// </summary>
    /// <param name="snapshot">当前轮播到的来源快照，可以为 <see langword="null"/>。</param>
    /// <returns>单行或双行中文提示；无快照时为空串。</returns>
    public static string FormatAiTooltip(AiQuotaSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return string.Empty;
        }

        string name = string.IsNullOrWhiteSpace(snapshot.DisplayName)
            ? DisplayNameOf(snapshot.Provider)
            : snapshot.DisplayName;

        if (!snapshot.Succeeded && snapshot.Windows.Count == 0)
        {
            string reason = string.IsNullOrWhiteSpace(snapshot.ErrorMessage)
                ? "未连接，请在设置中确认该来源已启用"
                : snapshot.ErrorMessage!.Trim().TrimEnd('。');

            return string.Concat(name, "：", reason);
        }

        string value = FormatAiSlot(snapshot);
        string updated = snapshot.FetchedAt == default
            ? string.Empty
            : string.Create(
                CultureInfo.InvariantCulture,
                $"（{snapshot.FetchedAt.ToLocalTime():HH:mm} 更新）");

        return snapshot.IsStale
            ? string.Concat(name, "：", value, updated, " · 数据已过期")
            : string.Concat(name, "：", value, updated);
    }

    /// <summary>把金额格式化成紧凑文本：积分按整数、货币按必要小数。</summary>
    /// <param name="amount">金额或积分数量。</param>
    /// <param name="unit">接口给出的单位，例如 <c>CNY</c>、<c>积分</c>。</param>
    /// <returns>形如 <c>¥24.5</c>、<c>1,280分</c>；金额非法时返回占位符。</returns>
    public static string FormatAmount(double amount, string unit)
    {
        if (!double.IsFinite(amount))
        {
            return AiPlaceholder;
        }

        double rounded = Math.Round(amount, 2, MidpointRounding.AwayFromZero);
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

    /// <summary>取第一个带数值额度的窗口，余额类来源用它做主指标。</summary>
    /// <returns>第一个带有限数值额度的窗口；没有时返回 <see langword="null"/>。</returns>
    private static QuotaWindow? FirstAmountWindow(AiQuotaSnapshot snapshot)
    {
        foreach (QuotaWindow window in snapshot.Windows)
        {
            if (window?.RemainingAmount is double amount && double.IsFinite(amount))
            {
                return window;
            }
        }

        return null;
    }
}
