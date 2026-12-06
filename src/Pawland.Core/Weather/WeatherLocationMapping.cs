using Pawland.Core.Settings;

namespace Pawland.Core.Weather;

/// <summary>
/// 第二层「区划条目 → 数据源位置」的转换结果（ADR-0007）。按区划代码与数据源成对缓存，
/// 命中后直接复用，避免重复消耗第三方地理编码请求与和风天气月度配额。
/// </summary>
public sealed class WeatherLocationMapping
{
    /// <summary>对应的行政区划代码。</summary>
    public string RegionCode { get; set; } = string.Empty;

    /// <summary>该转换结果适用的天气数据源。</summary>
    public WeatherProviderKind Provider { get; set; }

    /// <summary>数据源专用的位置参数；和风天气为官方 <c>LocationID</c>，其他数据源为对应元数据。</summary>
    public string ProviderRemark { get; set; } = string.Empty;

    /// <summary>位置的展示名，取区划条目的简短展示名。</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>纬度（-90 到 90）。</summary>
    public double Latitude { get; set; }

    /// <summary>经度（-180 到 180）。</summary>
    public double Longitude { get; set; }

    /// <summary>时区标识。</summary>
    public string TimeZone { get; set; } = string.Empty;

    /// <summary>本次转换完成的时刻，仅用于排查。</summary>
    public DateTimeOffset ResolvedAt { get; set; }

    /// <summary>把缓存内容转换为可用的位置对象。</summary>
    /// <returns>坐标合法的位置；缓存被篡改或坐标越界时为 <see langword="null"/>。</returns>
    public WeatherLocation? ToLocation()
        => WeatherLocation.TryCreate(Name, Latitude, Longitude, TimeZone, Provider, ProviderRemark);

    /// <summary>用一次成功的转换结果构造缓存条目。</summary>
    /// <param name="region">第一层的区划条目。</param>
    /// <param name="provider">目标天气数据源。</param>
    /// <param name="location">转换得到的位置。</param>
    /// <param name="resolvedAt">转换完成的时刻。</param>
    /// <returns>可直接落盘的缓存条目。</returns>
    public static WeatherLocationMapping FromLocation(
        AdministrativeRegion region,
        WeatherProviderKind provider,
        WeatherLocation location,
        DateTimeOffset resolvedAt)
        => new()
        {
            RegionCode = region.Code,
            Provider = provider,
            ProviderRemark = location.ProviderRemark,
            Name = location.Name,
            Latitude = location.Latitude,
            Longitude = location.Longitude,
            TimeZone = location.TimeZone,
            ResolvedAt = resolvedAt,
        };
}
