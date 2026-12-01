using Pawland.Core.Settings;

namespace Pawland.Core.Capsules;

/// <summary>
/// 天气胶囊的一次快照（ADR-0007）。成功拉取与缓存回退共用同一模型，
/// 回退时保持原始的 <see cref="FetchedAt"/> 并置 <see cref="IsStale"/>，让界面能如实标注「数据来自何时」。
/// </summary>
public sealed class WeatherSnapshot
{
    /// <summary>数据来源。</summary>
    public WeatherProviderKind Provider { get; set; } = WeatherProviderKind.OpenMeteo;

    /// <summary>城市名，自动定位时为定位服务返回的地名。</summary>
    public string CityName { get; set; } = string.Empty;

    /// <summary>当前温度（°C）；没有可用数据时为 <see langword="null"/>。</summary>
    public double? TemperatureCelsius { get; set; }

    /// <summary>归一化后的天气状态。</summary>
    public WeatherCondition Condition { get; set; } = WeatherCondition.Unknown;

    /// <summary>天气的中文描述，优先使用数据源返回的原文。</summary>
    public string ConditionText { get; set; } = string.Empty;

    /// <summary>今日最高温（°C）。</summary>
    public double? TodayHighCelsius { get; set; }

    /// <summary>今日最低温（°C）。</summary>
    public double? TodayLowCelsius { get; set; }

    /// <summary>今日降水概率（百分比，0 到 100）；数据源不提供时为 <see langword="null"/>。</summary>
    public double? PrecipitationProbabilityPercent { get; set; }

    /// <summary>今日降水量（毫米）。</summary>
    public double? PrecipitationMillimeters { get; set; }

    /// <summary>风速（千米/小时）。</summary>
    public double? WindSpeedKilometersPerHour { get; set; }

    /// <summary>风向角（度，0 为正北、顺时针增大）。</summary>
    public double? WindDirectionDegrees { get; set; }

    /// <summary>风向的中文方位，例如「东北」。</summary>
    public string WindDirectionText { get; set; } = string.Empty;

    /// <summary>这份数据被拉取到的时刻；缓存回退时保持原值不变。</summary>
    public DateTimeOffset FetchedAt { get; set; }

    /// <summary>是否来自过期缓存：为 <see langword="true"/> 时界面须标注更新时间。</summary>
    public bool IsStale { get; set; }

    /// <summary>本次拉取失败的原因摘要；成功时为 <see langword="null"/>。</summary>
    public string? ErrorMessage { get; set; }

    /// <summary>复制一份快照，用于在不改动缓存原件的前提下标注「过期 + 错误原因」。</summary>
    /// <returns>字段完全相同的独立实例。</returns>
    public WeatherSnapshot Clone() => (WeatherSnapshot)MemberwiseClone();
}
