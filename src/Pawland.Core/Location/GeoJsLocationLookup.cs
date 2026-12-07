using System.Text.Json;

namespace Pawland.Core.Location;

/// <summary>
/// 基于 <c>get.geojs.io</c> 的出口 IP 归属查询（ADR-0007），是「其他地区」自动定位的热备源。
/// </summary>
/// <remarks>
/// <para>请求固定为 <c>https://get.geojs.io/v1/ip/geo.json</c>，只做只读 GET，不携带任何凭据，
/// 接口不提供语言参数，返回的名称为接口默认语言。</para>
/// <para>该接口把经纬度写成字符串，解析时按不变区域性转换并拒绝非有限值。</para>
/// </remarks>
public sealed class GeoJsLocationLookup : IGlobalIpLocationLookup
{
    /// <summary>默认查询地址。</summary>
    public const string DefaultEndpoint = "https://get.geojs.io/v1/ip/geo.json";

    private readonly HttpClient _httpClient;
    private readonly string _endpoint;

    /// <summary>初始化 <c>get.geojs.io</c> 出口 IP 归属查询。</summary>
    /// <param name="httpClient">注入的 HTTP 客户端，本类不负责释放。</param>
    /// <param name="endpoint">查询地址，默认 <see cref="DefaultEndpoint"/>。</param>
    /// <exception cref="ArgumentNullException"><paramref name="httpClient"/> 为 <see langword="null"/>。</exception>
    /// <exception cref="ArgumentException"><paramref name="endpoint"/> 为空或仅含空白。</exception>
    public GeoJsLocationLookup(HttpClient httpClient, string endpoint = DefaultEndpoint)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentException.ThrowIfNullOrWhiteSpace(endpoint);

        _httpClient = httpClient;
        _endpoint = endpoint;
    }

    /// <inheritdoc />
    public async Task<LocationPlace?> LookupAsync(CancellationToken cancellationToken = default)
    {
        string? body = await LocationHttp
            .GetAsync(_httpClient, new Uri(_endpoint), cancellationToken)
            .ConfigureAwait(false);

        return Parse(body);
    }

    /// <summary>解析 <c>get.geojs.io</c> 的响应正文。</summary>
    /// <param name="body">响应正文。</param>
    /// <returns>位置；字段缺失或内容不可解析时为 <see langword="null"/>。</returns>
    public static LocationPlace? Parse(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (!LocationJson.TryReadNumber(root, "latitude", out double latitude)
                || !LocationJson.TryReadNumber(root, "longitude", out double longitude))
            {
                return null;
            }

            string country = LocationJson.ReadString(root, "country");
            string region = LocationJson.ReadString(root, "region");
            string city = LocationJson.ReadString(root, "city");
            string timeZone = LocationJson.ReadString(root, "timezone");

            bool isMainland = string.Equals(
                LocationJson.ReadString(root, "country_code"),
                SystemLocaleProvider.MainlandRegionFormat,
                StringComparison.OrdinalIgnoreCase);

            List<string> levels = isMainland
                ? LocationNames.Distinct(region, city)
                : LocationNames.Distinct(country, region, city);
            if (levels.Count == 0)
            {
                return null;
            }

            string fullName = string.Join(' ', levels);
            string shortName = levels[^1];

            return isMainland
                ? LocationPlace.TryCreateForUnresolvedMainland(fullName, shortName, latitude, longitude)
                : LocationPlace.TryCreateForOtherRegion(fullName, shortName, latitude, longitude, timeZone);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
