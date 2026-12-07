using Pawland.Core.Location;
using Pawland.Core.Settings;

namespace Pawland.Core.Weather;

/// <summary>
/// 第二层「位置 → 数据源位置」的转换结果（ADR-0007）。按位置键与数据源成对缓存，
/// 命中后直接复用，避免重复消耗第三方地理编码请求与和风天气月度配额。
/// </summary>
/// <remarks>
/// <see cref="LocationKey"/> 是缓存的主键：中国大陆为六位行政区划代码，其他地区为规范化坐标键。
/// 只保存旧行政层级字段的缓存条目没有该字段，匹配时按 <see cref="RegionCode"/> 回退，
/// 使同一区划代码在新旧两种写入方式下共用同一个槽位。
/// </remarks>
public sealed class WeatherLocationMapping
{
    /// <summary>位置键：中国大陆为六位行政区划代码，其他地区为规范化坐标键。</summary>
    public string LocationKey { get; set; } = string.Empty;

    /// <summary>对应的行政区划代码；其他地区与未匹配到区划代码时为空串。</summary>
    public string RegionCode { get; set; } = string.Empty;

    /// <summary>该转换结果适用的天气数据源。</summary>
    public WeatherProviderKind Provider { get; set; }

    /// <summary>数据源专用的位置参数；和风天气为官方 <c>LocationID</c>，其他数据源为对应元数据。</summary>
    public string ProviderRemark { get; set; } = string.Empty;

    /// <summary>位置的展示名，取位置的简短展示名。</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>纬度（-90 到 90）。</summary>
    public double Latitude { get; set; }

    /// <summary>经度（-180 到 180）。</summary>
    public double Longitude { get; set; }

    /// <summary>时区标识。</summary>
    public string TimeZone { get; set; } = string.Empty;

    /// <summary>本次转换完成的时刻，仅用于排查。</summary>
    public DateTimeOffset ResolvedAt { get; set; }

    /// <summary>该条目参与匹配时使用的位置键。</summary>
    /// <remarks>缓存文件可被人工编辑，两个字段都可能缺失或为 <see langword="null"/>，匹配前统一清洗。</remarks>
    internal string MatchKey
    {
        get
        {
            string locationKey = LocationKey?.Trim() ?? string.Empty;

            return locationKey.Length > 0 ? locationKey : RegionCode?.Trim() ?? string.Empty;
        }
    }

    /// <summary>把缓存内容转换为可用的位置对象。</summary>
    /// <returns>坐标合法的位置；缓存被篡改或坐标越界时为 <see langword="null"/>。</returns>
    public WeatherLocation? ToLocation()
        => WeatherLocation.TryCreate(Name, Latitude, Longitude, TimeZone, Provider, ProviderRemark);

    /// <summary>用一次成功的转换结果构造缓存条目（统一位置模型）。</summary>
    /// <param name="place">转换使用的统一位置模型。</param>
    /// <param name="provider">目标天气数据源。</param>
    /// <param name="location">转换得到的位置。</param>
    /// <param name="resolvedAt">转换完成的时刻。</param>
    /// <returns>可直接落盘的缓存条目。</returns>
    public static WeatherLocationMapping FromLocation(
        LocationPlace place,
        WeatherProviderKind provider,
        WeatherLocation location,
        DateTimeOffset resolvedAt)
        => new()
        {
            LocationKey = place.LocationKey,
            RegionCode = place.RegionCode,
            Provider = provider,
            ProviderRemark = location.ProviderRemark,
            Name = location.Name,
            Latitude = location.Latitude,
            Longitude = location.Longitude,
            TimeZone = location.TimeZone,
            ResolvedAt = resolvedAt,
        };

    /// <summary>用一次成功的转换结果构造缓存条目（旧行政层级定位）。</summary>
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
