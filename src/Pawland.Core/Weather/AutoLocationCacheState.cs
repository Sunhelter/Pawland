namespace Pawland.Core.Weather;

/// <summary>
/// 自动定位的持久化缓存（ADR-0007）。只保存定位元信息与匹配到的结构化区划，不含任何凭据；
/// 重启后断网或首次定位失败时用上一次有效区划作为回退候选。
/// </summary>
/// <remarks>
/// 有效期由 <see cref="WeatherCapsuleService.LocationLifetime"/> 约束，不在此处重复定义。
/// </remarks>
public sealed class AutoLocationCacheState
{
    /// <summary>定位时使用的出口 IP；接口未返回时为空串，仅用于排查。</summary>
    public string Ip { get; set; } = string.Empty;

    /// <summary>匹配到的行政区划代码。</summary>
    public string RegionCode { get; set; } = string.Empty;

    /// <summary>匹配到的省级名称。</summary>
    public string Province { get; set; } = string.Empty;

    /// <summary>匹配到的地级市名称；直辖市与省直辖县级行政区为空串。</summary>
    public string City { get; set; } = string.Empty;

    /// <summary>匹配到的区县名称；不设区的地级市为空串。</summary>
    public string District { get; set; } = string.Empty;

    /// <summary>本次定位完成的时刻，用于判定缓存是否仍在有效期内。</summary>
    public DateTimeOffset ResolvedAt { get; set; }

    /// <summary>把缓存内容转换为可用的区划条目。</summary>
    /// <returns>可用的区划条目；缓存被篡改或区划不可用时为 <see langword="null"/>。</returns>
    public AdministrativeRegion? ToRegion()
        => AdministrativeRegion.TryCreate(RegionCode, Province, City, District);
}
