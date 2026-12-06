namespace Pawland.Core.Capsules;

/// <summary>
/// 归一化后的天气状态。各数据源将 WMO 代码或和风图标码映射至此枚举，
/// 上层统一依据该枚举获取图标与文案。
/// </summary>
public enum WeatherCondition
{
    /// <summary>无法识别的天气代码。</summary>
    Unknown = 0,

    /// <summary>晴。</summary>
    Clear = 1,

    /// <summary>多云。</summary>
    PartlyCloudy = 2,

    /// <summary>阴。</summary>
    Cloudy = 3,

    /// <summary>雾。</summary>
    Fog = 4,

    /// <summary>毛毛雨。</summary>
    Drizzle = 5,

    /// <summary>雨。</summary>
    Rain = 6,

    /// <summary>雪。</summary>
    Snow = 7,

    /// <summary>雷雨。</summary>
    Thunderstorm = 8,

    /// <summary>大风或沙尘。</summary>
    Windy = 9,
}
