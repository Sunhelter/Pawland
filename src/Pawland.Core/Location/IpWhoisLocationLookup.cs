using System.Globalization;
using System.Text.Json;

namespace Pawland.Core.Location;

/// <summary>
/// 基于 <c>ipwho.is</c> 的出口 IP 归属查询（ADR-0007），是「其他地区」自动定位的主源。
/// </summary>
/// <remarks>
/// <para>请求形如 <c>https://ipwho.is/?lang=zh-CN&amp;fields=success,ip,country,country_code,region,city,latitude,longitude,timezone</c>，
/// 只做只读 GET，不携带任何凭据。接口免 Key，按客户端 IP 限每日请求次数。</para>
/// <para><c>timezone</c> 是对象，时区标识取其中的 <c>id</c>；接口也接受字符串形式的写法。</para>
/// <para>出口位于中国大陆时同样返回位置，仅用接口返回的地区代码判断归属，<c>RegionCode</c> 为空。</para>
/// </remarks>
public sealed class IpWhoisLocationLookup : IGlobalIpLocationLookup
{
    /// <summary>默认查询地址。</summary>
    public const string DefaultEndpoint = "https://ipwho.is/";

    /// <summary>请求的字段清单，只取定位所需的最小集合。</summary>
    private const string Fields = "success,ip,country,country_code,region,city,latitude,longitude,timezone";

    private readonly HttpClient _httpClient;
    private readonly ISystemLocaleProvider _locale;
    private readonly string _endpoint;

    /// <summary>初始化 <c>ipwho.is</c> 出口 IP 归属查询。</summary>
    /// <param name="httpClient">注入的 HTTP 客户端，本类不负责释放。</param>
    /// <param name="locale">系统区域与语言读取器，用于取 <c>lang</c> 参数。</param>
    /// <param name="endpoint">查询地址，默认 <see cref="DefaultEndpoint"/>。</param>
    /// <exception cref="ArgumentNullException"><paramref name="httpClient"/> 或 <paramref name="locale"/> 为 <see langword="null"/>。</exception>
    /// <exception cref="ArgumentException"><paramref name="endpoint"/> 为空或仅含空白。</exception>
    public IpWhoisLocationLookup(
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
    public async Task<LocationPlace?> LookupAsync(CancellationToken cancellationToken = default)
    {
        string url = string.Create(
            CultureInfo.InvariantCulture,
            $"{_endpoint}?lang={Uri.EscapeDataString(_locale.IpWhoisLanguage)}&fields={Fields}");

        string? body = await LocationHttp
            .GetAsync(_httpClient, new Uri(url), cancellationToken)
            .ConfigureAwait(false);

        return Parse(body);
    }

    /// <summary>解析 <c>ipwho.is</c> 的响应正文。</summary>
    /// <param name="body">响应正文。</param>
    /// <returns>位置；业务失败、字段缺失或内容不可解析时为 <see langword="null"/>。</returns>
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
            if (root.ValueKind != JsonValueKind.Object || !LocationJson.ReadBoolean(root, "success"))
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
            if (timeZone.Length == 0)
            {
                timeZone = LocationJson.ReadNestedString(root, "timezone", "id");
            }

            bool isMainland = string.Equals(
                LocationJson.ReadString(root, "country_code"),
                SystemLocaleProvider.MainlandRegionFormat,
                StringComparison.OrdinalIgnoreCase);

            string shortName = LocationNames.FirstNotEmpty(city, region, country);
            string fullName = isMainland
                ? LocationNames.Join(region, city)
                : LocationNames.Join(country, region, city);

            if (fullName.Length == 0)
            {
                return null;
            }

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
