using Pawland.Core.Capsules;

namespace Pawland.Core.Weather;

/// <summary>Open-Meteo 使用的 WMO 天气代码到 <see cref="WeatherCondition"/> 的映射。</summary>
/// <remarks>对应关系见 WMO 4677 与 Open-Meteo 文档中 <c>weather_code</c> 的说明。</remarks>
internal static class WmoWeatherCode
{
    /// <summary>把 WMO 天气代码归一化成天气状态。</summary>
    /// <param name="code">Open-Meteo 返回的 <c>weather_code</c> 数值。</param>
    /// <returns>归一化后的状态；无法识别的代码返回 <see cref="WeatherCondition.Unknown"/>。</returns>
    internal static WeatherCondition ToCondition(int code) => code switch
    {
        0 => WeatherCondition.Clear,
        1 or 2 => WeatherCondition.PartlyCloudy,
        3 => WeatherCondition.Cloudy,
        45 or 48 => WeatherCondition.Fog,
        51 or 53 or 55 or 56 or 57 => WeatherCondition.Drizzle,
        61 or 63 or 65 or 66 or 67 or 80 or 81 or 82 => WeatherCondition.Rain,
        71 or 73 or 75 or 77 or 85 or 86 => WeatherCondition.Snow,
        95 or 96 or 99 => WeatherCondition.Thunderstorm,
        _ => WeatherCondition.Unknown,
    };
}
