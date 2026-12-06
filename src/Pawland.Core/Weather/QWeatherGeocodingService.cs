using System.Globalization;
using System.Text.Json;
using Pawland.Core.Capsules;
using Pawland.Core.Security;

namespace Pawland.Core.Weather;

/// <summary>
/// 和风天气城市地理编码（ADR-0007，自备 Key）。通过专属 Host 调用 <c>/geo/v2/city/lookup</c>，
/// API Key 只从 <see cref="ISecretStore"/> 读取并经请求头传递，每次出站请求先过
/// <see cref="MonthlyQuotaTracker"/>。
/// </summary>
/// <remarks>
/// <para>本服务只做城市名称到坐标的检索，不含 IP 定位：自动定位由
/// <see cref="IpCityGeocodingService"/> 组合本服务与备用搜索器完成。</para>
/// <para>缺 Key、配额耗尽、鉴权被拒、限流、业务码非成功、网络失败或响应格式异常一律返回空集合，
/// 不抛异常，由上层决定是否回退到 Open-Meteo。</para>
/// </remarks>
public sealed class QWeatherGeocodingService : ICityGeocodingService
{
    /// <summary>API Key 的请求头名，与 <see cref="QWeatherProvider.ApiKeyHeaderName"/> 共用同一口径。</summary>
    public const string ApiKeyHeaderName = QWeatherProvider.ApiKeyHeaderName;

    /// <summary>城市搜索接口的路径片段。</summary>
    public const string LookupPath = "/geo/v2/city/lookup";

    /// <summary>城市搜索最多返回的候选数量。</summary>
    public const int MaxSearchResults = 5;

    /// <summary>和风地理编码表示「查询的地区不存在」的业务码，可据此去掉 <c>adm</c> 重查。</summary>
    private const string NotFoundCode = "404";

    private readonly HttpClient _httpClient;
    private readonly ISecretStore _secretStore;
    private readonly MonthlyQuotaTracker _quotaTracker;
    private readonly string _host;

    /// <summary>构造和风天气城市地理编码服务。</summary>
    /// <param name="httpClient">注入的 HTTP 客户端，本类不负责释放。</param>
    /// <param name="secretStore">凭据存储，API Key 取自 <see cref="SecretSlots.QWeatherKey"/>。</param>
    /// <param name="quotaTracker">月度请求计数保护器，与 <see cref="QWeatherProvider"/> 共用同一配额。</param>
    /// <param name="host">官方专属 Host，可带 <c>https://</c> 前缀，构造时会被标准化。</param>
    /// <exception cref="ArgumentException"><paramref name="host"/> 不是官方 <c>*.qweatherapi.com</c> 主机。</exception>
    public QWeatherGeocodingService(
        HttpClient httpClient,
        ISecretStore secretStore,
        MonthlyQuotaTracker quotaTracker,
        string host)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(secretStore);
        ArgumentNullException.ThrowIfNull(quotaTracker);

        if (!QWeatherHostValidator.TryNormalize(host, out string normalizedHost))
        {
            throw new ArgumentException(
                "和风天气专属 Host 必须为 *.qweatherapi.com 子域名，可带 https:// 前缀，不可包含路径、端口或查询参数。",
                nameof(host));
        }

        _httpClient = httpClient;
        _secretStore = secretStore;
        _quotaTracker = quotaTracker;
        _host = normalizedHost;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<WeatherLocation>> SearchAsync(
        string query,
        CancellationToken cancellationToken = default)
    {
        CityLookup lookup = await SearchCoreAsync(query, null, cancellationToken).ConfigureAwait(false);

        return lookup.Status == LookupStatus.Found ? lookup.Locations : [];
    }

    /// <inheritdoc />
    /// <remarks>
    /// 优先带 <c>adm</c> 查询同名城市较多的省份；只有接口明确表示没有匹配时才去掉该参数重查，
    /// 鉴权、限流、配额与网络失败直接返回 <see langword="null"/>，避免重复消耗配额并拉长等待。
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

        // 省名与城市名指向同一地区（如「北京」与「北京市」）时带 adm 不会改变结果，省掉这次请求。
        if (regionText.Length > 0 && !RegionName.Matches(regionText, cityText))
        {
            CityLookup scoped = await SearchCoreAsync(
                cityText,
                regionText,
                cancellationToken).ConfigureAwait(false);

            if (scoped.Status == LookupStatus.Found)
            {
                return scoped.Locations[0];
            }

            if (scoped.Status == LookupStatus.Failed)
            {
                return null;
            }
        }

        CityLookup candidates = await SearchCoreAsync(
            cityText,
            null,
            cancellationToken).ConfigureAwait(false);

        return candidates.Status == LookupStatus.Found ? candidates.Locations[0] : null;
    }

    /// <summary>按关键词查询城市，并在可用时附带上级行政区。</summary>
    /// <param name="query">城市关键词。</param>
    /// <param name="region">上级行政区名；为空时不带 <c>adm</c> 参数。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>查询分类与候选列表；请求失败时分类为 <see cref="LookupStatus.Failed"/>。</returns>
    private async Task<CityLookup> SearchCoreAsync(
        string query,
        string? region,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return CityLookup.NotFound;
        }

        string? apiKey;
        try
        {
            apiKey = _secretStore.ReadString(SecretSlots.QWeatherKey);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return CityLookup.Failed;
        }

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return CityLookup.Failed;
        }

        if (!_quotaTracker.TryConsume())
        {
            return CityLookup.Failed;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, BuildUri(query.Trim(), region));
        request.Headers.TryAddWithoutValidation(ApiKeyHeaderName, apiKey);

        HttpOutcome outcome = await WeatherHttp
            .SendAsync(_httpClient, request, cancellationToken)
            .ConfigureAwait(false);

        if (!outcome.IsSuccess)
        {
            return CityLookup.Failed;
        }

        string? code = QWeatherApi.ReadCode(outcome.Body);
        if (string.Equals(code, NotFoundCode, StringComparison.Ordinal))
        {
            return CityLookup.NotFound;
        }

        if (!string.Equals(code, QWeatherApi.SuccessCode, StringComparison.Ordinal))
        {
            return CityLookup.Failed;
        }

        List<WeatherLocation> locations = ParseLocations(outcome.Body);

        return locations.Count > 0 ? new CityLookup(LookupStatus.Found, locations) : CityLookup.NotFound;
    }

    /// <summary>拼装查询地址，API Key 只经请求头传递。</summary>
    /// <param name="query">已去空白的城市关键词。</param>
    /// <param name="region">上级行政区名；为空时不拼 <c>adm</c>。</param>
    /// <returns>完整的查询地址。</returns>
    private Uri BuildUri(string query, string? region)
    {
        string adm = string.IsNullOrWhiteSpace(region)
            ? string.Empty
            : string.Create(CultureInfo.InvariantCulture, $"&adm={Uri.EscapeDataString(region.Trim())}");

        string url = string.Create(
            CultureInfo.InvariantCulture,
            $"https://{_host}{LookupPath}?location={Uri.EscapeDataString(query)}&lang=zh&number={MaxSearchResults}{adm}");

        return new Uri(url);
    }

    /// <summary>解析城市搜索结果。</summary>
    /// <param name="body">响应正文。</param>
    /// <returns>坐标合法的候选位置；缺少 <c>location</c> 数组或内容不合法时返回空集合。</returns>
    private static List<WeatherLocation> ParseLocations(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return [];
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("location", out JsonElement locations)
                || locations.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var results = new List<WeatherLocation>();
            foreach (JsonElement item in locations.EnumerateArray())
            {
                if (!WeatherJson.TryReadNumber(item, "lat", out double latitude)
                    || !WeatherJson.TryReadNumber(item, "lon", out double longitude))
                {
                    continue;
                }

                WeatherLocation? location = WeatherLocation.TryCreate(
                    BuildDisplayName(item),
                    latitude,
                    longitude,
                    WeatherJson.ReadString(item, "tz"));

                if (location is not null)
                {
                    results.Add(location);
                }
            }

            return results;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>拼接「城市, 省/直辖市」形式的展示名，去掉与城市名重复的行政区名。</summary>
    /// <param name="item">搜索结果中的单项。</param>
    /// <returns>展示名；省级名与城市名指向同一地区（如「北京」与「北京市」）时只保留城市名。</returns>
    private static string BuildDisplayName(JsonElement item)
    {
        string name = WeatherJson.ReadString(item, "name");
        string region = WeatherJson.ReadString(item, "adm1");

        if (name.Length == 0)
        {
            return region;
        }

        if (region.Length == 0 || RegionName.Matches(region, name))
        {
            return name;
        }

        return string.Concat(name, ", ", region);
    }

    /// <summary>城市查询的分类，用于区分「没有候选」与「请求失败」。</summary>
    private enum LookupStatus
    {
        /// <summary>查到至少一个坐标合法的候选。</summary>
        Found,

        /// <summary>请求成功但接口没有返回可用候选，可以去掉 <c>adm</c> 重查。</summary>
        NotFound,

        /// <summary>请求失败，重查只会重复消耗配额。</summary>
        Failed,
    }

    /// <summary>一次城市查询的结果。</summary>
    /// <param name="Status">查询分类。</param>
    /// <param name="Locations">坐标合法的候选位置，仅在 <see cref="LookupStatus.Found"/> 时非空。</param>
    private readonly record struct CityLookup(LookupStatus Status, IReadOnlyList<WeatherLocation> Locations)
    {
        /// <summary>请求失败：缺 Key、配额耗尽、鉴权被拒、限流、网络异常或业务码异常。</summary>
        public static CityLookup Failed { get; } = new(LookupStatus.Failed, []);

        /// <summary>请求成功但没有可用候选。</summary>
        public static CityLookup NotFound { get; } = new(LookupStatus.NotFound, []);
    }
}
