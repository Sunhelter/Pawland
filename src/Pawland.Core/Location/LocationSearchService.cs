namespace Pawland.Core.Location;

/// <summary>
/// 手动地点检索的统一入口（ADR-0007）：内置中国大陆目录优先，本地命中数为 0 时才查询其他地区。
/// </summary>
/// <remarks>内置目录已覆盖中国大陆全部区县级条目，因此中国大陆关键词不会产生任何外部请求。</remarks>
public sealed class LocationSearchService : ILocationSearchService
{
    private readonly IMainlandRegionCatalog _catalog;
    private readonly IGlobalPlaceSearchService _globalSearch;

    /// <summary>初始化手动地点检索服务。</summary>
    /// <param name="catalog">内置中国大陆区划目录。</param>
    /// <param name="globalSearch">其他地区的地点检索。</param>
    /// <exception cref="ArgumentNullException">任一参数为 <see langword="null"/>。</exception>
    public LocationSearchService(IMainlandRegionCatalog catalog, IGlobalPlaceSearchService globalSearch)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(globalSearch);

        _catalog = catalog;
        _globalSearch = globalSearch;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<LocationPlace>> SearchAsync(
        string query,
        int maxResults = ILocationSearchService.DefaultSearchResults,
        CancellationToken cancellationToken = default)
    {
        if (maxResults <= 0 || string.IsNullOrWhiteSpace(query))
        {
            return [];
        }

        cancellationToken.ThrowIfCancellationRequested();

        List<LocationPlace> local = ToPlaces(_catalog.Search(query, maxResults));
        if (local.Count > 0)
        {
            return local;
        }

        return await _globalSearch.SearchAsync(query, maxResults, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>把区划条目转换为位置模型，跳过不可用的条目。</summary>
    /// <param name="regions">区划条目。</param>
    /// <returns>位置列表。</returns>
    private static List<LocationPlace> ToPlaces(IReadOnlyList<MainlandRegion> regions)
    {
        var places = new List<LocationPlace>(regions.Count);
        foreach (MainlandRegion region in regions)
        {
            LocationPlace? place = region.ToPlace();
            if (place is not null)
            {
                places.Add(place);
            }
        }

        return places;
    }
}
