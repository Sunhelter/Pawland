namespace Pawland.Core.Location;

/// <summary>
/// 中国大陆内置区划目录的只读契约（ADR-0007）：数据随程序集嵌入，检索全程离线。
/// </summary>
public interface IMainlandRegionCatalog
{
    /// <summary>检索结果的默认数量上限。</summary>
    const int DefaultSearchResults = 8;

    /// <summary>目录条目总数。</summary>
    int Count { get; }

    /// <summary>全部条目，按区划代码升序排列。</summary>
    IReadOnlyList<MainlandRegion> Regions { get; }

    /// <summary>按关键词检索区划条目。</summary>
    /// <param name="query">关键词，可用空格分隔多级名称，支持省市区县名、六位代码、全拼与简拼。</param>
    /// <param name="maxResults">结果数量上限。</param>
    /// <returns>按相关度排序的条目；同分时保持区划代码顺序，无匹配时返回空集合。</returns>
    IReadOnlyList<MainlandRegion> Search(string query, int maxResults = DefaultSearchResults);

    /// <summary>按六位区划代码查找条目。</summary>
    /// <param name="code">六位行政区划代码。</param>
    /// <returns>对应条目；代码不合法或不存在时为 <see langword="null"/>。</returns>
    MainlandRegion? FindByCode(string? code);

    /// <summary>按城市名匹配条目。</summary>
    /// <param name="city">城市名，可带或不带行政级别后缀。</param>
    /// <param name="province">限定的省级名称，可为 <see langword="null"/>。</param>
    /// <returns>匹配到的条目；仅精确到地级市时取该市区划代码序首项区县，无匹配时为 <see langword="null"/>。</returns>
    MainlandRegion? MatchCity(string city, string? province);
}
