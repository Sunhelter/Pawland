using Pawland.Core.Capsules;

namespace Pawland.Core.Weather;

/// <summary>和风天气图标码到 <see cref="WeatherCondition"/> 的映射。</summary>
/// <remarks>
/// 只用于给界面提供统一枚举与图标；展示文案优先使用接口返回的 <c>text</c> 字段，
/// 因此这里按百位区间粗分即可。
/// </remarks>
internal static class QWeatherIcon
{
    /// <summary>把和风图标码归一化成天气状态。</summary>
    /// <param name="icon">和风天气返回的 <c>icon</c> 代码。</param>
    /// <returns>归一化后的状态；无法识别的代码返回 <see cref="WeatherCondition.Unknown"/>。</returns>
    internal static WeatherCondition ToCondition(int icon) => icon switch
    {
        100 or 150 => WeatherCondition.Clear,
        101 or 102 or 103 or 151 or 152 or 153 => WeatherCondition.PartlyCloudy,
        104 or 154 => WeatherCondition.Cloudy,
        >= 200 and <= 213 => WeatherCondition.Windy,
        302 or 303 or 304 => WeatherCondition.Thunderstorm,
        309 => WeatherCondition.Drizzle,
        >= 300 and <= 399 => WeatherCondition.Rain,
        >= 400 and <= 499 => WeatherCondition.Snow,
        503 or 504 or 507 or 508 => WeatherCondition.Windy,
        >= 500 and <= 599 => WeatherCondition.Fog,
        _ => WeatherCondition.Unknown,
    };
}
