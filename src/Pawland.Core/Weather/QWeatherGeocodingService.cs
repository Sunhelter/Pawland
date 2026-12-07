using System.Globalization;
using System.Text.Json;
using Pawland.Core.Capsules;
using Pawland.Core.Location;
using Pawland.Core.Security;
using Pawland.Core.Settings;

namespace Pawland.Core.Weather;

/// <summary>
/// 和风天气的位置转换（ADR-0007，自备 Key）：把统一位置模型正反两种入口换算成和风官方
/// <c>LocationID</c> 与经纬度。通过专属 Host 调用 <c>/geo/v2/city/lookup</c>，
/// API Key 只从 <see cref="ISecretStore"/> 读取并经请求头传递，每次出站请求先过
/// <see cref="MonthlyQuotaTracker"/>。
/// </summary>
/// <remarks>
/// <para>旧行政层级入口以区县名为主关键词，带上级省级名作 <c>adm</c> 消歧；仅当接口明确表示没有匹配时
/// 才去掉 <c>adm</c> 重查，鉴权被拒、限流、配额耗尽与网络失败直接返回 <see langword="null"/>。</para>
/// <para>统一位置模型入口以精确 <c>WGS-84</c> 坐标反查一个候选：接口无匹配时回退为不带
/// <c>LocationID</c> 的经纬度，鉴权、限流、配额与网络类失败直接给出中文原因，不回退经纬度。</para>
/// <para>缺 Key、响应格式异常、状态码非成功一律不抛异常，由上层决定是否提示用户检查凭据或改用其他数据源。</para>
/// </remarks>
public sealed class QWeatherGeocodingService : IWeatherLocationResolver, IPlaceWeatherLocationResolver
{
    /// <summary>API Key 的请求头名，与 <see cref="QWeatherProvider.ApiKeyHeaderName"/> 共用同一口径。</summary>
    public const string ApiKeyHeaderName = QWeatherProvider.ApiKeyHeaderName;

    /// <summary>城市搜索接口的路径片段。</summary>
    public const string LookupPath = "/geo/v2/city/lookup";

    /// <summary>按名称搜索时最多返回的候选数量。</summary>
    public const int MaxSearchResults = 5;

    /// <summary>按坐标反查时请求的候选数量。</summary>
    public const int ReverseLookupResultCount = 1;

    /// <summary>和风地理编码表示「查询的地区不存在」的业务码，可据此去掉 <c>adm</c> 重查或回退经纬度。</summary>
    private const string NotFoundCode = "404";

    private readonly HttpClient _httpClient;
    private readonly ISecretStore _secretStore;
    private readonly MonthlyQuotaTracker _quotaTracker;
    private readonly string _host;
    private readonly string _language;

    /// <summary>构造和风天气位置转换服务。</summary>
    /// <param name="httpClient">注入的 HTTP 客户端，本类不负责释放。</param>
    /// <param name="secretStore">凭据存储，API Key 取自 <see cref="SecretSlots.QWeatherKey"/>。</param>
    /// <param name="quotaTracker">月度请求计数保护器，与 <see cref="QWeatherProvider"/> 共用同一配额。</param>
    /// <param name="host">官方专属 Host，可带 <c>https://</c> 前缀，构造时会被标准化。</param>
    /// <param name="locale">系统区域与语言读取器；不传时请求使用 <c>zh</c>。</param>
    /// <exception cref="ArgumentException"><paramref name="host"/> 不是官方 <c>*.qweatherapi.com</c> 主机。</exception>
    public QWeatherGeocodingService(
        HttpClient httpClient,
        ISecretStore secretStore,
        MonthlyQuotaTracker quotaTracker,
        string host,
        ISystemLocaleProvider? locale = null)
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
        _language = locale?.QWeatherLanguage is { Length: > 0 } language ? language : QWeatherApi.DefaultLanguage;
    }

    /// <inheritdoc />
    public WeatherProviderKind Kind => WeatherProviderKind.QWeather;

    /// <inheritdoc />
    /// <remarks>
    /// 候选优先按区县名与省名同时匹配挑选；带 <c>adm</c> 的查询没有结果时才去掉该参数重查一次。
    /// 官方 <c>LocationID</c> 记入 <see cref="WeatherLocation.ProviderRemark"/>。
    /// </remarks>
    public async Task<WeatherLocation?> ResolveAsync(
        AdministrativeRegion region,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(region);

        if (!region.IsValid)
        {
            return null;
        }

        string name = region.ShortName;
        string adm = RegionName.Matches(region.Province, name) ? string.Empty : region.Province;

        RegionLookup lookup = await LookupAsync(name, adm, cancellationToken).ConfigureAwait(false);
        if (lookup.Status == LookupStatus.Failed)
        {
            return null;
        }

        if (lookup.Status == LookupStatus.NotFound && adm.Length > 0)
        {
            lookup = await LookupAsync(name, string.Empty, cancellationToken).ConfigureAwait(false);
            if (lookup.Status == LookupStatus.Failed)
            {
                return null;
            }
        }

        WeatherLocation? resolved = lookup.Status == LookupStatus.Found ? Pick(lookup.Places, region) : null;
        if (resolved is not null || region.District.Length == 0 || region.City.Length == 0)
        {
            return resolved;
        }

        // 区县在和风侧没有同省条目时降级到上级地级市，坐标取市中心。
        string cityAdm = RegionName.Matches(region.Province, region.City) ? string.Empty : region.Province;
        RegionLookup cityLookup = await LookupAsync(region.City, cityAdm, cancellationToken).ConfigureAwait(false);

        return cityLookup.Status == LookupStatus.Found ? Pick(cityLookup.Places, region) : null;
    }

    /// <inheritdoc />
    /// <remarks>
    /// 以精确 <c>WGS-84</c> 坐标反查一个候选，官方 <c>LocationID</c> 记入
    /// <see cref="WeatherLocation.ProviderRemark"/>。只有业务码 <c>404</c>、空结果集或候选缺少合法
    /// <c>LocationID</c> 时才回退经纬度，其余失败直接给出中文原因，避免把鉴权或配额问题
    /// 误当成「这个地点没有官方 ID」。
    /// </remarks>
    public async Task<WeatherLocationResolution> ResolveAsync(
        LocationPlace place,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(place);

        if (!place.IsValid)
        {
            return WeatherLocationResolution.Failed("位置信息不完整，请重新选择所在地区。");
        }

        string? apiKey;
        try
        {
            apiKey = _secretStore.ReadString(SecretSlots.QWeatherKey);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return WeatherLocationResolution.Failed("读取和风天气 API Key 失败，请重新保存 API Key 后重试。");
        }

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return WeatherLocationResolution.Failed(
                "未配置和风天气 API Key，请在设置中填写后重试，或改用 Open-Meteo。");
        }

        if (!_quotaTracker.TryConsume())
        {
            return WeatherLocationResolution.Failed(
                "和风天气本月请求次数已达上限，已停止自动刷新；可下月恢复，或改用 Open-Meteo。");
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, BuildCoordinateUri(place));
        request.Headers.TryAddWithoutValidation(ApiKeyHeaderName, apiKey);

        HttpOutcome outcome = await WeatherHttp
            .SendAsync(_httpClient, request, cancellationToken)
            .ConfigureAwait(false);

        if (!outcome.IsSuccess)
        {
            return WeatherLocationResolution.Failed(DescribeHttpFailure(outcome));
        }

        string? code = QWeatherApi.ReadCode(outcome.Body);
        if (string.Equals(code, NotFoundCode, StringComparison.Ordinal))
        {
            return Fallback(place);
        }

        if (!string.Equals(code, QWeatherApi.SuccessCode, StringComparison.Ordinal))
        {
            return WeatherLocationResolution.Failed(DescribeApiCodeFailure(code));
        }

        WeatherLocation? resolved = ParsePlaces(outcome.Body) is [QWeatherPlace candidate, ..]
            && QWeatherApi.TryReadLocationId(candidate.Id, out string locationId)
            ? candidate.ToLocation(place, locationId)
            : null;

        return resolved is null ? Fallback(place) : WeatherLocationResolution.Resolved(resolved);
    }

    /// <summary>把「无匹配」转换为不带官方 <c>LocationID</c> 的经纬度结果。</summary>
    /// <param name="place">统一位置模型给出的位置。</param>
    /// <returns>回退结果；坐标不可用时为硬失败。</returns>
    private static WeatherLocationResolution Fallback(LocationPlace place)
    {
        WeatherLocation? location = WeatherLocation.TryCreate(
            place.ShortName,
            place.Latitude,
            place.Longitude,
            place.TimeZone,
            WeatherProviderKind.QWeather);

        return location is null
            ? WeatherLocationResolution.Failed("位置坐标不可用，请重新选择所在地区。")
            : WeatherLocationResolution.CoordinateFallback(location);
    }

    /// <summary>把 HTTP 层失败转换为可展示的中文原因。</summary>
    /// <param name="outcome">本次 HTTP 往返结果。</param>
    /// <returns>中文原因；鉴权与限流使用固定文案，其他状态码沿用响应归类给出的原因。</returns>
    private static string DescribeHttpFailure(HttpOutcome outcome)
        => outcome.FailureKind switch
        {
            WeatherFailureKind.Unauthorized => "和风天气访问被拒绝，请检查 API Key 是否有效且与专属 Host 匹配。",
            WeatherFailureKind.RateLimited => "和风天气请求过于频繁，请稍后重试。",
            _ => outcome.ErrorMessage ?? "和风天气位置查询失败，请稍后重试。",
        };

    /// <summary>把和风业务状态码转换为可展示的中文原因。</summary>
    /// <param name="code">响应中的 <c>code</c> 字段。</param>
    /// <returns>中文原因。</returns>
    private static string DescribeApiCodeFailure(string? code)
    {
        switch (code)
        {
            case "401":
            case "403":
                return "和风天气访问被拒绝，请检查 API Key 是否有效且与专属 Host 匹配。";

            case "402":
                return "和风天气账户调用次数或余额已用尽，请充值后重试，或改用 Open-Meteo。";

            case "429":
                return "和风天气触发频率限制，请稍后重试。";

            case null:
                return "和风天气位置查询返回的数据缺少状态码。";

            default:
                string safeCode = QWeatherApi.SanitizeCode(code);
                return safeCode.Length > 0
                    ? string.Create(
                        CultureInfo.InvariantCulture,
                        $"和风天气位置查询返回异常（状态码 {safeCode}），请稍后重试。")
                    : "和风天气位置查询返回异常，请稍后重试。";
        }
    }

    /// <summary>按关键词与上级行政区查询地点。</summary>
    /// <param name="query">已去空白的区划名称。</param>
    /// <param name="adm">上级行政区名；为空时不带 <c>adm</c> 参数。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>查询分类与候选地点；请求失败时分类为 <see cref="LookupStatus.Failed"/>。</returns>
    private async Task<RegionLookup> LookupAsync(
        string query,
        string adm,
        CancellationToken cancellationToken)
    {
        string? apiKey;
        try
        {
            apiKey = _secretStore.ReadString(SecretSlots.QWeatherKey);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return RegionLookup.Failed;
        }

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return RegionLookup.Failed;
        }

        if (!_quotaTracker.TryConsume())
        {
            return RegionLookup.Failed;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, BuildUri(query, adm));
        request.Headers.TryAddWithoutValidation(ApiKeyHeaderName, apiKey);

        HttpOutcome outcome = await WeatherHttp
            .SendAsync(_httpClient, request, cancellationToken)
            .ConfigureAwait(false);

        if (!outcome.IsSuccess)
        {
            return RegionLookup.Failed;
        }

        string? code = QWeatherApi.ReadCode(outcome.Body);
        if (string.Equals(code, NotFoundCode, StringComparison.Ordinal))
        {
            return RegionLookup.NotFound;
        }

        if (!string.Equals(code, QWeatherApi.SuccessCode, StringComparison.Ordinal))
        {
            return RegionLookup.Failed;
        }

        List<QWeatherPlace> places = ParsePlaces(outcome.Body);
        return places.Count > 0 ? new RegionLookup(LookupStatus.Found, places) : RegionLookup.NotFound;
    }

    /// <summary>拼装按名称查询的地址，API Key 只经请求头传递。</summary>
    /// <param name="query">已去空白的区划名称。</param>
    /// <param name="adm">上级行政区名；为空时不拼 <c>adm</c>。</param>
    /// <returns>完整的查询地址。</returns>
    private Uri BuildUri(string query, string adm)
    {
        string admParameter = adm.Length == 0
            ? string.Empty
            : string.Create(CultureInfo.InvariantCulture, $"&adm={Uri.EscapeDataString(adm)}");

        string url = string.Create(
            CultureInfo.InvariantCulture,
            $"https://{_host}{LookupPath}?location={Uri.EscapeDataString(query)}&lang={_language}&number={MaxSearchResults}{admParameter}");

        return new Uri(url);
    }

    /// <summary>拼装按坐标反查的地址，坐标保留两位小数并与地理位置字段顺序一致。</summary>
    /// <param name="place">统一位置模型给出的位置。</param>
    /// <returns>完整的查询地址。</returns>
    private Uri BuildCoordinateUri(LocationPlace place)
    {
        string url = string.Create(
            CultureInfo.InvariantCulture,
            $"https://{_host}{LookupPath}?location={place.Longitude:F2},{place.Latitude:F2}&lang={_language}&number={ReverseLookupResultCount}");

        return new Uri(url);
    }

    /// <summary>解析城市搜索结果。</summary>
    /// <param name="body">响应正文。</param>
    /// <returns>坐标合法的候选地点；缺少 <c>location</c> 数组或内容不合法时返回空集合。</returns>
    private static List<QWeatherPlace> ParsePlaces(string? body)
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

            var places = new List<QWeatherPlace>();
            foreach (JsonElement item in locations.EnumerateArray())
            {
                if (!WeatherJson.TryReadNumber(item, "lat", out double latitude)
                    || !WeatherJson.TryReadNumber(item, "lon", out double longitude)
                    || !WeatherLocation.IsValidCoordinate(latitude, longitude))
                {
                    continue;
                }

                places.Add(new QWeatherPlace(
                    WeatherJson.ReadString(item, "id"),
                    WeatherJson.ReadString(item, "name"),
                    WeatherJson.ReadString(item, "adm1"),
                    WeatherJson.ReadString(item, "adm2"),
                    latitude,
                    longitude,
                    WeatherJson.ReadString(item, "tz")));
            }

            return places;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>从候选地点中挑选与区划条目最接近的一个。</summary>
    /// <param name="places">候选地点。</param>
    /// <param name="region">第一层的区划条目。</param>
    /// <returns>转换得到的位置；没有同省候选时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// 去掉 <c>adm</c> 重查时接口可能返回其他省份的同名地点，因此省份均已知且不一致的候选一律拒绝，
    /// 只有接口未给出省份的候选才作为回退，避免把错误省份的 <c>LocationID</c> 长期写进缓存。
    /// </remarks>
    private static WeatherLocation? Pick(IReadOnlyList<QWeatherPlace> places, AdministrativeRegion region)
    {
        WeatherLocation? sameProvince = null;
        WeatherLocation? sameCity = null;

        foreach (QWeatherPlace place in places)
        {
            if (!IsSameProvince(place, region))
            {
                continue;
            }

            bool sameName = RegionName.Matches(place.Name, region.ShortName);
            bool sameCityName = region.City.Length > 0 && RegionName.Matches(place.City, region.City);

            if (sameName && (region.City.Length == 0 || sameCityName))
            {
                return place.ToLocation(region);
            }

            if (sameName)
            {
                sameProvince ??= place.ToLocation(region);
            }
            else if (sameCityName)
            {
                sameCity ??= place.ToLocation(region);
            }
        }

        return sameProvince ?? sameCity;
    }

    /// <summary>判断候选地点是否可能属于目标省份。</summary>
    /// <param name="place">候选地点。</param>
    /// <param name="region">第一层的区划条目。</param>
    /// <returns>省份一致，或任一方缺少省份信息时为 <see langword="true"/>。</returns>
    private static bool IsSameProvince(QWeatherPlace place, AdministrativeRegion region)
        => region.Province.Length == 0
            || place.Province.Length == 0
            || RegionName.Matches(place.Province, region.Province);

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

    /// <summary>一次地点查询的结果。</summary>
    /// <param name="Status">查询分类。</param>
    /// <param name="Places">坐标合法的候选地点，仅在 <see cref="LookupStatus.Found"/> 时非空。</param>
    private readonly record struct RegionLookup(LookupStatus Status, IReadOnlyList<QWeatherPlace> Places)
    {
        /// <summary>请求失败：缺 Key、配额耗尽、鉴权被拒、限流、网络异常或业务码异常。</summary>
        public static RegionLookup Failed { get; } = new(LookupStatus.Failed, []);

        /// <summary>请求成功但没有可用候选。</summary>
        public static RegionLookup NotFound { get; } = new(LookupStatus.NotFound, []);
    }

    /// <summary>和风地理编码返回的单个地点。</summary>
    /// <param name="Id">官方 <c>LocationID</c>；接口未返回时为空串。</param>
    /// <param name="Name">地点名称。</param>
    /// <param name="Province">所属省级行政区名（<c>adm1</c>）。</param>
    /// <param name="City">所属地级市名（<c>adm2</c>）；省级地点为空串。</param>
    /// <param name="Latitude">纬度。</param>
    /// <param name="Longitude">经度。</param>
    /// <param name="TimeZone">时区标识。</param>
    private sealed record QWeatherPlace(
        string Id,
        string Name,
        string Province,
        string City,
        double Latitude,
        double Longitude,
        string TimeZone)
    {
        /// <summary>转换为目标位置，展示名取区划条目的简短展示名。</summary>
        /// <param name="region">第一层的区划条目。</param>
        /// <returns>带官方 <c>LocationID</c> 的位置。</returns>
        public WeatherLocation ToLocation(AdministrativeRegion region)
            => new(region.ShortName, Latitude, Longitude, TimeZone, WeatherProviderKind.QWeather, Id);

        /// <summary>转换为目标位置，展示名取统一位置模型的简短展示名。</summary>
        /// <param name="place">统一位置模型给出的位置。</param>
        /// <param name="locationId">已校验的官方 <c>LocationID</c>。</param>
        /// <returns>带官方 <c>LocationID</c> 的位置。</returns>
        /// <remarks>接口未给出时区时沿用位置自身的时区，避免把已知时区替换为数据源自动判定。</remarks>
        public WeatherLocation ToLocation(LocationPlace place, string locationId)
            => new(
                place.ShortName,
                Latitude,
                Longitude,
                TimeZone.Length > 0 ? TimeZone : place.TimeZone,
                WeatherProviderKind.QWeather,
                locationId);
    }
}
