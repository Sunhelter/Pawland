namespace Pawland.Core.Location;

/// <summary>
/// 自动定位的持久化缓存内容（ADR-0007）。只保存位置本身与定位时刻，不含任何凭据；
/// 重启后无需重新探测即可复用仍在有效期内的结果。
/// </summary>
public sealed class LocationCacheState
{
    /// <summary>缓存的位置；为空表示没有可用结果。</summary>
    public LocationPlace? Place { get; set; }

    /// <summary>本次定位完成的时刻，用于判定缓存是否仍在有效期内。</summary>
    public DateTimeOffset ResolvedAt { get; set; }
}
