namespace Pawland.Core.Settings;

/// <summary>天气数据源。</summary>
public enum WeatherProviderKind
{
    /// <summary>Open-Meteo，免 Key，默认数据源。</summary>
    OpenMeteo = 0,

    /// <summary>和风天气，需用户自备 API Key 与官方分配的专属 Host。</summary>
    QWeather = 1,
}
