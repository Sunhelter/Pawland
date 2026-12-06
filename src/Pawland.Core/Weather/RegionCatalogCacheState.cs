namespace Pawland.Core.Weather;

/// <summary>
/// 民政部行政区划目录的本地缓存内容（ADR-0007）。只保存归一化后的区划条目与拉取时刻，
/// 不含任何凭据；供 1 天有效期判定与离线回退使用。
/// </summary>
public sealed class RegionCatalogCacheState
{
    /// <summary>目录拉取成功的时刻；接口未成功时保持默认值。</summary>
    public DateTimeOffset FetchedAt { get; set; }

    /// <summary>扁平化后的区划条目，按官方区划代码顺序排列。</summary>
    public List<AdministrativeRegion> Regions { get; set; } = [];
}
