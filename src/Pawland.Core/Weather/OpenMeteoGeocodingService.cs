using System.Globalization;
using System.Text.Json;

namespace Pawland.Core.Weather;

/// <summary>
/// Open-Meteo 城市搜索与 IP 自动定位服务（ADR-0007）。两者仅执行只读查询，
/// 失败时统一降级为无结果，由上层提示用户手动选择城市。
/// </summary>
public sealed class OpenMeteoGeocodingService : IGeocodingService, ICityGeocodingService
{
    /// <summary>Open-Meteo 地理编码接口地址。</summary>
    public const string GeocodingEndpoint = "https://geocoding-api.open-meteo.com/v1/search";

    /// <summary>默认的 IP 定位接口地址。可在构造时替换，便于测试或改用自建服务。</summary>
    public const string DefaultIpLocationEndpoint = "https://ipapi.co/json/";

    /// <summary>城市搜索最多返回的候选数量。</summary>
    public const int MaxSearchResults = 5;

    private readonly HttpClient _httpClient;
    private readonly string _ipLocationEndpoint;

    /// <summary>初始化 Open-Meteo 地理编码与定位服务。</summary>
    /// <param name="httpClient">注入的 HTTP 客户端，本类不负责释放。</param>
    /// <param name="ipLocationEndpoint">IP 定位接口地址，默认 <see cref="DefaultIpLocationEndpoint"/>。</param>
    public OpenMeteoGeocodingService(HttpClient httpClient, string ipLocationEndpoint = DefaultIpLocationEndpoint)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentException.ThrowIfNullOrWhiteSpace(ipLocationEndpoint);

        _httpClient = httpClient;
        _ipLocationEndpoint = ipLocationEndpoint;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<WeatherLocation>> SearchAsync(
        string query,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return [];
        }

        List<CityCandidate> candidates = await SearchCandidatesAsync(query.Trim(), cancellationToken)
            .ConfigureAwait(false);

        var locations = new List<WeatherLocation>(candidates.Count);
        foreach (CityCandidate candidate in candidates)
        {
            locations.Add(candidate.Location);
        }

        return locations;
    }

    /// <inheritdoc />
    /// <remarks>
    /// 按城市名搜索后在候选里优先选中省级名与 <paramref name="region"/> 一致的条目，
    /// 未命中省级时取首项；城市名搜不到时再按省级名搜索一次。
    /// </remarks>
    public async Task<WeatherLocation?> ResolveCityAsync(
        string city,
        string? region,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(city))
        {
            return null;
        }

        string cityText = city.Trim();
        string regionText = region?.Trim() ?? string.Empty;

        List<CityCandidate> candidates = await SearchCandidatesAsync(cityText, cancellationToken)
            .ConfigureAwait(false);

        if (candidates.Count == 0
            && regionText.Length > 0
            && !RegionName.Matches(regionText, cityText))
        {
            candidates = await SearchCandidatesAsync(regionText, cancellationToken).ConfigureAwait(false);
        }

        if (candidates.Count == 0)
        {
            return null;
        }

        if (regionText.Length > 0)
        {
            foreach (CityCandidate candidate in candidates)
            {
                if (RegionName.Matches(candidate.Region, regionText))
                {
                    return candidate.Location;
                }
            }
        }

        return candidates[0].Location;
    }

    /// <inheritdoc />
    public async Task<WeatherLocation?> LocateAsync(CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(_ipLocationEndpoint));
        HttpOutcome outcome = await WeatherHttp.SendAsync(_httpClient, request, cancellationToken).ConfigureAwait(false);

        return outcome.IsSuccess ? ParseLocation(outcome.Body) : null;
    }

    /// <summary>按关键词请求 Open-Meteo 地理编码接口并解析候选。</summary>
    /// <param name="query">已去空白的城市关键词。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>候选列表；无结果或请求失败时返回空集合。</returns>
    private async Task<List<CityCandidate>> SearchCandidatesAsync(string query, CancellationToken cancellationToken)
    {
        string url = string.Create(
            CultureInfo.InvariantCulture,
            $"{GeocodingEndpoint}?name={Uri.EscapeDataString(query)}&count={MaxSearchResults}&language=zh&format=json");

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(url));
        HttpOutcome outcome = await WeatherHttp.SendAsync(_httpClient, request, cancellationToken).ConfigureAwait(false);

        return outcome.IsSuccess ? ParseSearch(outcome.Body) : [];
    }

    /// <summary>解析城市搜索响应正文。</summary>
    /// <param name="body">响应正文。</param>
    /// <returns>候选列表；无结果或内容不合法时返回空集合。</returns>
    private static List<CityCandidate> ParseSearch(string? body)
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

            var candidates = new List<CityCandidate>();
            foreach (JsonElement item in results.EnumerateArray())
            {
                if (!WeatherJson.TryReadNumber(item, "latitude", out double latitude)
                    || !WeatherJson.TryReadNumber(item, "longitude", out double longitude))
                {
                    continue;
                }

                WeatherLocation? location = WeatherLocation.TryCreate(
                    BuildDisplayName(item),
                    latitude,
                    longitude,
                    WeatherJson.ReadString(item, "timezone"));

                if (location is not null)
                {
                    candidates.Add(new CityCandidate(location, WeatherJson.ReadString(item, "admin1")));
                }
            }

            return candidates;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>解析 IP 自动定位响应正文。</summary>
    /// <param name="body">响应正文。</param>
    /// <returns>定位到的位置；缺少坐标或内容不合法时返回 <see langword="null"/>。</returns>
    private static WeatherLocation? ParseLocation(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !WeatherJson.TryReadNumber(root, "latitude", out double latitude)
                || !WeatherJson.TryReadNumber(root, "longitude", out double longitude))
            {
                return null;
            }

            return WeatherLocation.TryCreate(
                WeatherJson.ReadString(root, "city"),
                latitude,
                longitude,
                WeatherJson.ReadString(root, "timezone"));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>拼接「城市, 省/州」形式的展示名，避免同名城市无法区分。</summary>
    /// <param name="item">搜索结果的单项。</param>
    /// <returns>展示名；省级名与城市名指向同一地区（如「北京」与「北京市」）时只保留城市名。</returns>
    private static string BuildDisplayName(JsonElement item)
    {
        string name = WeatherJson.ReadString(item, "name");
        string region = WeatherJson.ReadString(item, "admin1");

        if (string.IsNullOrEmpty(region) || RegionName.Matches(region, name))
        {
            return name;
        }

        return name.Length == 0 ? region : string.Concat(name, ", ", region);
    }

    /// <summary>一条城市搜索候选：展示用位置与接口给出的省级行政区名。</summary>
    /// <param name="Location">候选位置，含展示名、坐标与时区。</param>
    /// <param name="Region">接口 <c>admin1</c> 字段，用于同名城市按省份消歧。</param>
    private sealed record CityCandidate(WeatherLocation Location, string Region);
}
