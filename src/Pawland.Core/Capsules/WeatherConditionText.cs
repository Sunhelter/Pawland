namespace Pawland.Core.Capsules;

/// <summary>把 <see cref="WeatherCondition"/> 转成界面上展示的中文描述。</summary>
public static class WeatherConditionText
{
    /// <summary>取天气状态的中文描述。</summary>
    /// <param name="condition">归一化后的天气状态。</param>
    /// <returns>固定的中文文案；未知状态返回「未知」。</returns>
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
