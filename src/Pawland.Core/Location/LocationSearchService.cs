using System.Globalization;
using System.Text.Json;

namespace Pawland.Core.Location;

/// <summary>手动地点检索契约（ADR-0007）：优先查内置中国大陆目录，无命中时再查其他地区。</summary>
public interface ILocationSearchService
{
    const int DefaultSearchResults = 8;

    Task<IReadOnlyList<LocationPlace>> SearchAsync(
        string query,
        int maxResults = DefaultSearchResults,
        CancellationToken cancellationToken = default);
}

/// <summary>「其他地区」地点检索契约（ADR-0007）：直接返回 <c>WGS-84</c> 坐标与 IANA 时区。</summary>
public interface IGlobalPlaceSearchService
{
    const int DefaultSearchResults = 8;

    Task<IReadOnlyList<LocationPlace>> SearchAsync(
        string query,
        int maxResults = DefaultSearchResults,
        CancellationToken cancellationToken = default);
}

/// <summary>手动地点检索统一入口（ADR-0007）：中国大陆目录有命中时不发起任何外部请求。</summary>
public sealed class LocationSearchService : ILocationSearchService
{
    private readonly IMainlandRegionCatalog _catalog;
    private readonly IGlobalPlaceSearchService _globalSearch;

    public LocationSearchService(IMainlandRegionCatalog catalog, IGlobalPlaceSearchService globalSearch)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(globalSearch);

        _catalog = catalog;
        _globalSearch = globalSearch;
    }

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

    private static List<LocationPlace> ToPlaces(IReadOnlyList<MainlandRegion> regions)
    {
        var places = new List<LocationPlace>(regions.Count);
        foreach (MainlandRegion region in regions)
        {
            if (region.ToPlace() is LocationPlace place)
            {
                places.Add(place);
            }
        }

        return places;
    }
}

/// <summary>
/// 基于 Open-Meteo Geocoding 的「其他地区」地点检索（ADR-0007）：免 Key，
/// 过滤中国大陆条目；请求失败或内容异常一律降级为空集合。
/// </summary>
public sealed class OpenMeteoPlaceSearchService : IGlobalPlaceSearchService
{
    public const string DefaultEndpoint = "https://geocoding-api.open-meteo.com/v1/search";

    private const int MaxCount = 100;
    private const int MinCount = 10;

    private readonly HttpClient _httpClient;
    private readonly ISystemLocaleProvider _locale;
    private readonly string _endpoint;

    public OpenMeteoPlaceSearchService(
        HttpClient httpClient,
        ISystemLocaleProvider locale,
        string endpoint = DefaultEndpoint)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(locale);
        ArgumentException.ThrowIfNullOrWhiteSpace(endpoint);

        _httpClient = httpClient;
        _locale = locale;
        _endpoint = endpoint;
    }

    public async Task<IReadOnlyList<LocationPlace>> SearchAsync(
        string query,
        int maxResults = IGlobalPlaceSearchService.DefaultSearchResults,
        CancellationToken cancellationToken = default)
    {
        if (maxResults <= 0 || string.IsNullOrWhiteSpace(query))
        {
            return [];
        }

        // 多取一倍候选，为过滤中国大陆及缺字段条目留出余量。
        int count = Math.Clamp(maxResults * 2, MinCount, MaxCount);
        string url = string.Create(
            CultureInfo.InvariantCulture,
            $"{_endpoint}?name={Uri.EscapeDataString(query.Trim())}&count={count}"
            + $"&language={Uri.EscapeDataString(_locale.OpenMeteoLanguage)}&format=json");

        string? body = await LocationHttp
            .GetAsync(_httpClient, new Uri(url), cancellationToken)
            .ConfigureAwait(false);

        return ParseResults(body, maxResults);
    }

    private static List<LocationPlace> ParseResults(string? body, int maxResults)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return [];
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("results", out JsonElement results)
                || results.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var places = new List<LocationPlace>();
            foreach (JsonElement item in results.EnumerateArray())
            {
                if (places.Count >= maxResults)
                {
                    break;
                }

                // 中国大陆由内置对照表负责，其他地区检索跳过这些条目。
                if (string.Equals(
                    LocationJson.ReadString(item, "country_code"),
                    SystemLocaleProvider.MainlandRegionFormat,
                    StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (ToPlace(item) is LocationPlace place)
                {
                    places.Add(place);
                }
            }

            return places;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static LocationPlace? ToPlace(JsonElement item)
    {
        string name = LocationJson.ReadString(item, "name");
        string timeZone = LocationJson.ReadString(item, "timezone");

        if (name.Length == 0
            || timeZone.Length == 0
            || !LocationJson.TryReadNumber(item, "latitude", out double latitude)
            || !LocationJson.TryReadNumber(item, "longitude", out double longitude))
        {
            return null;
        }

        string fullName = LocationNames.Join(
            LocationJson.ReadString(item, "admin1"),
            LocationJson.ReadString(item, "admin2"),
            name);

        return LocationPlace.TryCreateForOtherRegion(fullName, name, latitude, longitude, timeZone);
    }
}
