using System.Globalization;
using System.Text.Json;
using Pawland.Core.Settings;

namespace Pawland.Core.Weather;

/// <summary>
/// Open-Meteo 的位置转换（ADR-0007 默认数据源，免 Key）：把第一层的区划条目换算成经纬度与时区。
/// 只做只读查询，失败时返回 <see langword="null"/>，由上层提示用户更换数据源或调整选择。
/// </summary>
/// <remarks>
/// <para>接口以 GeoNames 为基础，带行政级别后缀的全称（如「西安市」「陕西省」）查不到结果，
/// 查询前先剥离后缀。</para>
/// <para>查询顺序为区县 → 地级市 → 省；候选按 <c>admin1</c> 与省级名消歧，<c>admin2</c> 用于确认地级市。
/// 命中的 <c>admin1</c> 记入 <see cref="WeatherLocation.ProviderRemark"/> 作为补充元数据。</para>
/// </remarks>
public sealed class OpenMeteoGeocodingService : IWeatherLocationResolver
{
    /// <summary>Open-Meteo 地理编码接口地址。</summary>
    public const string GeocodingEndpoint = "https://geocoding-api.open-meteo.com/v1/search";

    /// <summary>候选数量上限。</summary>
    public const int MaxSearchResults = 5;

    private readonly HttpClient _httpClient;

    /// <summary>初始化 Open-Meteo 位置转换服务。</summary>
    /// <param name="httpClient">注入的 HTTP 客户端，本类不负责释放。</param>
    public OpenMeteoGeocodingService(HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(httpClient);

        _httpClient = httpClient;
    }

    /// <inheritdoc />
    public WeatherProviderKind Kind => WeatherProviderKind.OpenMeteo;

    /// <inheritdoc />
    public async Task<WeatherLocation?> ResolveAsync(
        AdministrativeRegion region,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(region);

        if (!region.IsValid)
        {
            return null;
        }

        foreach (string query in BuildQueries(region))
        {
            List<CityCandidate> candidates = await SearchCandidatesAsync(query, cancellationToken)
                .ConfigureAwait(false);

            WeatherLocation? matched = Match(candidates, region);
            if (matched is not null)
            {
                return matched;
            }
        }

        return null;
    }

    /// <summary>按「区县 → 地级市 → 省」生成查询关键词，剥离行政级别后缀并去重。</summary>
    /// <param name="region">第一层的区划条目。</param>
    /// <returns>依次尝试的查询关键词，已剔除空值与重复项。</returns>
    private static IEnumerable<string> BuildQueries(AdministrativeRegion region)
    {
        string district = RegionName.Normalize(region.District);
        string city = RegionName.Normalize(region.City);
        string province = RegionName.Normalize(region.Province);

        if (district.Length > 0)
        {
            yield return district;
        }

        if (city.Length > 0 && !string.Equals(city, district, StringComparison.Ordinal))
        {
            yield return city;
        }

        if (province.Length > 0
            && !string.Equals(province, district, StringComparison.Ordinal)
            && !string.Equals(province, city, StringComparison.Ordinal))
        {
            yield return province;
        }
    }

    /// <summary>按关键词请求 Open-Meteo 地理编码接口并解析候选。</summary>
    /// <param name="query">已去空白的地点关键词。</param>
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

    /// <summary>解析地点搜索响应正文。</summary>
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
                    || !WeatherJson.TryReadNumber(item, "longitude", out double longitude)
                    || !WeatherLocation.IsValidCoordinate(latitude, longitude))
                {
                    continue;
                }

                candidates.Add(new CityCandidate(
                    WeatherJson.ReadString(item, "name"),
                    WeatherJson.ReadString(item, "admin1"),
                    WeatherJson.ReadString(item, "admin2"),
                    latitude,
                    longitude,
                    WeatherJson.ReadString(item, "timezone")));
            }

            return candidates;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>从候选中挑选与区划条目最接近的一个。</summary>
    /// <param name="candidates">候选地点。</param>
    /// <param name="region">第一层的区划条目。</param>
    /// <returns>转换得到的位置；没有可用候选时为 <see langword="null"/>。</returns>
    private static WeatherLocation? Match(List<CityCandidate> candidates, AdministrativeRegion region)
    {
        CityCandidate? sameCity = null;
        CityCandidate? nameOnly = null;
        CityCandidate? sameProvince = null;
        CityCandidate? unknownRegion = null;

        foreach (CityCandidate candidate in candidates)
        {
            bool nameMatches = RegionName.Matches(candidate.Name, region.ShortName);
            bool regionKnown = candidate.Region.Length > 0;
            bool provinceMatches = regionKnown
                && (region.Province.Length == 0 || RegionName.Matches(candidate.Region, region.Province));
            bool cityMatches = provinceMatches
                && region.City.Length > 0
                && RegionName.Matches(candidate.City, region.City);

            if (nameMatches)
            {
                // 同名地区可能跨省，省名已知时只接受同省候选。
                if (provinceMatches)
                {
                    return candidate.ToLocation(region);
                }

                if (!regionKnown)
                {
                    nameOnly ??= candidate;
                }

                continue;
            }

            if (!regionKnown)
            {
                unknownRegion ??= candidate;
                continue;
            }

            if (!provinceMatches)
            {
                continue;
            }

            if (cityMatches)
            {
                sameCity ??= candidate;
            }
            else
            {
                sameProvince ??= candidate;
            }
        }

        // 区县名在接口里没有对应地点时，优先取同市条目，其次同名条目，最后同省条目。
        return sameCity?.ToLocation(region)
            ?? nameOnly?.ToLocation(region)
            ?? sameProvince?.ToLocation(region)
            ?? unknownRegion?.ToLocation(region);
    }

    /// <summary>Open-Meteo 地理编码返回的单个候选地点。</summary>
    /// <param name="Name">地点名称。</param>
    /// <param name="Region">接口 <c>admin1</c> 字段，用于同名地点按省份消歧。</param>
    /// <param name="City">接口 <c>admin2</c> 字段，用于确认地级市；缺失时为空串。</param>
    /// <param name="Latitude">纬度。</param>
    /// <param name="Longitude">经度。</param>
    /// <param name="TimeZone">时区标识。</param>
    private sealed record CityCandidate(
        string Name,
        string Region,
        string City,
        double Latitude,
        double Longitude,
        string TimeZone)
    {
        /// <summary>转换为目标位置，展示名取区划条目的简短展示名。</summary>
        /// <param name="region">第一层的区划条目。</param>
        /// <returns>带省份元数据的位置。</returns>
        public WeatherLocation ToLocation(AdministrativeRegion region)
            => new(region.ShortName, Latitude, Longitude, TimeZone, WeatherProviderKind.OpenMeteo, Region);
    }
}
