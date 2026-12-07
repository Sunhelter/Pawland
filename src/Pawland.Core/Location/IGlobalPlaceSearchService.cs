namespace Pawland.Core.Location;

/// <summary>
/// 「其他地区」的地点检索契约（ADR-0007）：按名称查询候选地点，直接给出 <c>WGS-84</c> 坐标与时区。
/// </summary>
public interface IGlobalPlaceSearchService
{
    /// <summary>检索结果的默认数量上限。</summary>
    const int DefaultSearchResults = 8;

    /// <summary>按名称检索其他地区的地点。</summary>
    /// <param name="query">地点名称。</param>
    /// <param name="maxResults">结果数量上限。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>候选地点；无结果或请求失败时返回空集合。</returns>
    Task<IReadOnlyList<LocationPlace>> SearchAsync(
        string query,
        int maxResults = DefaultSearchResults,
        CancellationToken cancellationToken = default);
}
