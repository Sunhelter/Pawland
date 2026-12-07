namespace Pawland.Core.Location;

/// <summary>手动地点检索的只读契约（ADR-0007）：先查内置中国大陆目录，本地无命中时再查其他地区。</summary>
public interface ILocationSearchService
{
    /// <summary>检索结果的默认数量上限。</summary>
    const int DefaultSearchResults = 8;

    /// <summary>按关键词检索地点。</summary>
    /// <param name="query">地点关键词，支持省市区县名、六位代码、全拼与简拼。</param>
    /// <param name="maxResults">结果数量上限。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>候选地点；本地命中时不发起任何网络请求。</returns>
    Task<IReadOnlyList<LocationPlace>> SearchAsync(
        string query,
        int maxResults = DefaultSearchResults,
        CancellationToken cancellationToken = default);
}
