namespace Pawland.Core.Weather;

/// <summary>
/// 第一层自有行政区划目录契约（ADR-0007）。目录由民政部公开区划数据归一化而来，
/// 本地检索与自动定位匹配只读本地目录，不发起任何第三方天气或地理编码请求。
/// </summary>
public interface IRegionCatalogService
{
    /// <summary>本地检索的默认结果上限。</summary>
    public const int DefaultSearchResults = 20;

    /// <summary>当前内存中的区划目录；尚未载入且无磁盘缓存时为空集合。</summary>
    /// <remarks>读取只按需载入磁盘缓存，不发起网络请求。</remarks>
    IReadOnlyList<AdministrativeRegion> Regions { get; }

    /// <summary>取得可用的区划目录，有效期外重新拉取并更新缓存。</summary>
    /// <param name="cancellationToken">取消令牌，仅作用于当前调用方的等待。</param>
    /// <returns>区划目录；拉取失败时返回既有本地缓存，仍无数据时返回空集合。</returns>
    Task<IReadOnlyList<AdministrativeRegion>> GetRegionsAsync(CancellationToken cancellationToken = default);

    /// <summary>按关键词在本地目录中检索。</summary>
    /// <param name="query">关键词，可用空格分隔多个词，支持完整名、短名、省市区县名与区划代码。</param>
    /// <param name="maxResults">结果上限，非正数时返回空集合。</param>
    /// <returns>按匹配程度排序的区划条目，同分时保持官方区划代码顺序。</returns>
    IReadOnlyList<AdministrativeRegion> Search(string query, int maxResults = DefaultSearchResults);

    /// <summary>按出口 IP 归属的省、市匹配区划条目。</summary>
    /// <param name="city">IP 归属城市名，如「杭州」。</param>
    /// <param name="province">IP 归属省级行政区名，如「浙江」；未知时可为空或 <see langword="null"/>。</param>
    /// <returns>
    /// 匹配到的条目，按「市名 → 区县名 → 省名」的优先级分层匹配，同层按官方区划代码顺序取首项；
    /// 仅精确到地级市或直辖市时取该市下区县首项，命中不设区的地级市或省直辖县级行政区时返回其自身；
    /// 无匹配时为 <see langword="null"/>。
    /// </returns>
    AdministrativeRegion? MatchCity(string city, string? province);
}
