namespace Pawland.Core.Weather;

/// <summary>
/// 自动定位的持久化缓存（ADR-0007）。只保存定位元信息与坐标，不含任何凭据；
/// 重启后断网或首次定位失败时用上一次有效城市作为回退候选。
/// </summary>
/// <remarks>
/// 城市变化以 <see cref="City"/> 与 <see cref="Region"/> 共同判定，有效期由
/// <see cref="WeatherCapsuleService.LocationLifetime"/> 约束，不在此处重复定义。
/// </remarks>
public sealed class AutoLocationCacheState
{
    /// <summary>定位时使用的出口 IP；接口未返回时为空串，仅用于排查。</summary>
    public string Ip { get; set; } = string.Empty;

    /// <summary>出口 IP 归属的城市名，如「杭州」。</summary>
    public string City { get; set; } = string.Empty;

    /// <summary>出口 IP 归属的省级行政区名，如「浙江」；接口未返回时为空串。</summary>
    public string Region { get; set; } = string.Empty;

    /// <summary>面向展示的城市名，已去掉冗余行政级别后缀。</summary>
    public string LocationName { get; set; } = string.Empty;

    /// <summary>纬度（-90 到 90）。</summary>
    public double Latitude { get; set; }

    /// <summary>经度（-180 到 180）。</summary>
    public double Longitude { get; set; }

    /// <summary>城市时区标识。</summary>
    public string TimeZone { get; set; } = string.Empty;

    /// <summary>本次定位完成的时刻，用于判定缓存是否仍在有效期内。</summary>
    public DateTimeOffset ResolvedAt { get; set; }

    /// <summary>把缓存内容转换为可用的位置对象。</summary>
    /// <returns>坐标合法的位置；缓存被篡改或坐标越界时为 <see langword="null"/>。</returns>
    public WeatherLocation? ToLocation()
        => WeatherLocation.TryCreate(LocationName, Latitude, Longitude, TimeZone);

    /// <summary>判断缓存是否属于本次 IP 查询得到的城市。</summary>
    /// <param name="city">本次查询得到的城市名。</param>
    /// <param name="region">本次查询得到的省级行政区名，可为空。</param>
    /// <returns>
    /// 城市名指向同一地区（忽略「市」等行政级别后缀），且省名一致或任一方缺失时为 <see langword="true"/>。
    /// </returns>
    public bool MatchesCity(string? city, string? region)
    {
        if (!RegionName.Matches(City, city))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(region) || string.IsNullOrWhiteSpace(Region))
        {
            return true;
        }

        return RegionName.Matches(Region, region);
    }
}
