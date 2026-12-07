using System.Globalization;
using System.Text.Json;

namespace Pawland.Core.Location;

/// <summary>
/// 基于 Open-Meteo Geocoding 的「其他地区」地点检索（ADR-0007）：HTTPS、免 Key，
/// 按系统显示语言透传 <c>language</c>，过滤掉中国大陆条目，直接返回 <c>WGS-84</c> 坐标与 IANA 时区。
/// </summary>
/// <remarks>
/// <para>展示名由 <c>admin1</c>、<c>admin2</c> 与地点名依次拼接，相邻同名层级只保留一次，
/// 因此「东京都 东京」「香港」这类写法不会出现重复段。</para>
/// <para>请求失败、响应结构异常与字段缺失一律降级为空集合，不抛异常。</para>
/// </remarks>
public sealed class OpenMeteoPlaceSearchService : IGlobalPlaceSearchService
{
    /// <summary>Open-Meteo 地理编码接口地址。</summary>
    public const string DefaultEndpoint = "https://geocoding-api.open-meteo.com/v1/search";

    /// <summary>接口允许的最大候选数量。</summary>
    private const int MaxCount = 100;

    /// <summary>单次请求的最小候选数量，为过滤前的余量留出空间。</summary>
    private const int MinCount = 10;

    private readonly HttpClient _httpClient;
    private readonly ISystemLocaleProvider _locale;
    private readonly string _endpoint;

    /// <summary>初始化 Open-Meteo 地点检索服务。</summary>
    /// <param name="httpClient">注入的 HTTP 客户端，本类不负责释放。</param>
    /// <param name="locale">系统区域与语言读取器，用于取 <c>language</c> 参数。</param>
    /// <param name="endpoint">接口地址，默认 <see cref="DefaultEndpoint"/>。</param>
    /// <exception cref="ArgumentNullException"><paramref name="httpClient"/> 或 <paramref name="locale"/> 为 <see langword="null"/>。</exception>
    /// <exception cref="ArgumentException"><paramref name="endpoint"/> 为空或仅含空白。</exception>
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

    /// <inheritdoc />
    public async Task<IReadOnlyList<LocationPlace>> SearchAsync(
        string query,
        int maxResults = IGlobalPlaceSearchService.DefaultSearchResults,
        CancellationToken cancellationToken = default)
    {
        if (maxResults <= 0 || string.IsNullOrWhiteSpace(query))
        {
            return [];
        }

        // 请求端多取一批：响应中可能包含被过滤掉的中国大陆条目与缺字段条目，
        // 按目标条数请求会在过滤后不足数量，极端情况下返回空集。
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

    /// <summary>解析地点检索响应正文。</summary>
    /// <param name="body">响应正文。</param>
    /// <param name="maxResults">结果数量上限。</param>
    /// <returns>过滤中国大陆后的候选地点；无结果或内容不合法时返回空集合。</returns>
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

                // 中国大陆由内置对照表负责，其他地区检索不返回这些条目。
                if (string.Equals(
                    LocationJson.ReadString(item, "country_code"),
                    SystemLocaleProvider.MainlandRegionFormat,
                    StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                LocationPlace? place = ToPlace(item);
                if (place is not null)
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

    /// <summary>把一条检索结果转换为位置模型。</summary>
    /// <param name="item">结果数组中的一项。</param>
    /// <returns>位置；名称、坐标或时区缺失时为 <see langword="null"/>。</returns>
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
