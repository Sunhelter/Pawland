using Pawland.Core.Settings;

namespace Pawland.Core.Capsules;

/// <summary>
/// 归一化天气状态
/// </summary>
public enum WeatherCondition
{
    Unknown = 0,
    Clear = 1,
    PartlyCloudy = 2,
    Cloudy = 3,
    Fog = 4,
    Drizzle = 5,
    Rain = 6,
    Snow = 7,
    Thunderstorm = 8,
    Windy = 9,
}

/// <summary>
/// 天气状态中文映射
/// </summary>
public static class WeatherConditionText
{
    public static string ToDisplayText(WeatherCondition condition) => condition switch
    {
        WeatherCondition.Clear => "晴",
        WeatherCondition.PartlyCloudy => "多云",
        WeatherCondition.Cloudy => "阴",
        WeatherCondition.Fog => "雾",
        WeatherCondition.Drizzle => "毛毛雨",
        WeatherCondition.Rain => "雨",
        WeatherCondition.Snow => "雪",
        WeatherCondition.Thunderstorm => "雷雨",
        WeatherCondition.Windy => "大风",
        _ => "未知",
    };
}

/// <summary>
/// 风向角度中文映射
/// </summary>
public static class WindDirection
{
    // 八方位中文名，索引 0 为正北、顺时针递增。
    private static readonly string[] Names = ["北", "东北", "东", "东南", "南", "西南", "西", "西北"];

    public static string ToText(double degrees)
    {
        if (!double.IsFinite(degrees))
        {
            return string.Empty;
        }

        double normalized = degrees % 360.0;
        if (normalized < 0.0)
        {
            normalized += 360.0;
        }

        int index = (int)Math.Round(normalized / 45.0, MidpointRounding.AwayFromZero) % Names.Length;
        return Names[index];
    }

    /// <summary>
    /// 风速换算蒲福风级
    /// </summary>
    public static int ToBeaufortScale(double kilometersPerHour)
    {
        // 非有限值与负值按无风处理，避免脏数据向上取到高风级。
        if (!double.IsFinite(kilometersPerHour) || kilometersPerHour < 0.0)
        {
            return 0;
        }

        return kilometersPerHour switch
        {
            < 1.0 => 0,
            < 6.0 => 1,
            < 12.0 => 2,
            < 20.0 => 3,
            < 29.0 => 4,
            < 39.0 => 5,
            < 50.0 => 6,
            < 62.0 => 7,
            < 75.0 => 8,
            < 89.0 => 9,
            < 103.0 => 10,
            < 118.0 => 11,
            _ => 12,
        };
    }
}

/// <summary>
/// 天气胶囊快照
/// </summary>
public sealed class WeatherSnapshot
{
    public WeatherProviderKind Provider { get; set; } = WeatherProviderKind.OpenMeteo;

    public string CityName { get; set; } = string.Empty;

    public double? TemperatureCelsius { get; set; }

    public WeatherCondition Condition { get; set; } = WeatherCondition.Unknown;

    public string ConditionText { get; set; } = string.Empty;

    public double? TodayHighCelsius { get; set; }

    public double? TodayLowCelsius { get; set; }

    public double? PrecipitationProbabilityPercent { get; set; }

    public double? PrecipitationMillimeters { get; set; }

    public double? RelativeHumidityPercent { get; set; }

    public double? WindSpeedKilometersPerHour { get; set; }

    public double? WindDirectionDegrees { get; set; }

    public string WindDirectionText { get; set; } = string.Empty;

    public static readonly TimeSpan DefaultStaleAge = TimeSpan.FromHours(2);

    public DateTimeOffset FetchedAt { get; set; }

    public bool IsStale { get; set; }

    public string? ErrorMessage { get; set; }

    /// <summary>
    /// 判断快照在指定时刻是否已过期
    /// </summary>
    public bool IsExpiredAt(DateTimeOffset now, TimeSpan? maxAge = null)
    {
        if (IsStale)
        {
            return true;
        }

        return FetchedAt != default && now - FetchedAt > (maxAge ?? DefaultStaleAge);
    }

    public WeatherSnapshot Clone() => (WeatherSnapshot)MemberwiseClone();
}
