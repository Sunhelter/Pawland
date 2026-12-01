namespace Pawland.Core.Settings;

/// <summary>天气定位方式。</summary>
public enum WeatherLocationMode
{
    /// <summary>按 IP 自动定位；失败时退回手动城市。</summary>
    Auto = 0,

    /// <summary>使用手动填写的城市与经纬度。</summary>
    Manual = 1,
}
