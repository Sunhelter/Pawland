namespace Pawland.Core.Location;

/// <summary>
/// 「其他地区」的出口 IP 归属查询契约（ADR-0007）：只读查询，不携带任何凭据。
/// </summary>
/// <remarks>
/// 返回的位置始终带坐标与时区；出口位于中国大陆时，位置标记为属于中国大陆但可能没有区划代码，
/// 由自动定位决定是否再用内置对照表细化。
/// </remarks>
public interface IGlobalIpLocationLookup
{
    /// <summary>查询本机出口 IP 对应的位置。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>位置；网络失败、业务失败或字段缺失时为 <see langword="null"/>。</returns>
    Task<LocationPlace?> LookupAsync(CancellationToken cancellationToken = default);
}
