using System.Globalization;
using System.Text.Json;

namespace Pawland.Core.Location;

/// <summary>「其他地区」出口 IP 归属查询契约（ADR-0007）：只读查询，不携带任何凭据。</summary>
public interface IGlobalIpLocationLookup
{
    Task<LocationPlace?> LookupAsync(CancellationToken cancellationToken = default);
}

/// <summary>基于 <c>ipwho.is</c> 的出口 IP 归属查询（ADR-0007），作为「其他地区」自动定位主源。</summary>
public sealed class IpWhoisLocationLookup : IGlobalIpLocationLookup
{
    public const string DefaultEndpoint = "https://ipwho.is/";
    private const string Fields = "success,ip,country,country_code,region,city,latitude,longitude,timezone";

    private readonly HttpClient _httpClient;
    private readonly ISystemLocaleProvider _locale;
    private readonly string _endpoint;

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
                // ipwho.is 的 timezone 通常为对象，其中 id 字段为 IANA 时区。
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

            return IpPlaceFactory.Create(isMainland, fullName, shortName, latitude, longitude, timeZone);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>基于 <c>get.geojs.io</c> 的出口 IP 归属查询（ADR-0007），作为「其他地区」自动定位热备源。</summary>
public sealed class GeoJsLocationLookup : IGlobalIpLocationLookup
{
    public const string DefaultEndpoint = "https://get.geojs.io/v1/ip/geo.json";

    private readonly HttpClient _httpClient;
    private readonly string _endpoint;

    public GeoJsLocationLookup(HttpClient httpClient, string endpoint = DefaultEndpoint)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentException.ThrowIfNullOrWhiteSpace(endpoint);

        _httpClient = httpClient;
        _endpoint = endpoint;
    }

    public async Task<LocationPlace?> LookupAsync(CancellationToken cancellationToken = default)
    {
        string? body = await LocationHttp
            .GetAsync(_httpClient, new Uri(_endpoint), cancellationToken)
            .ConfigureAwait(false);

        return Parse(body);
    }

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

            return IpPlaceFactory.Create(isMainland, fullName, shortName, latitude, longitude, timeZone);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>
/// IP 归属解析结果的统一构造：中国大陆按坐标键落库并使用固定时区，
/// 其他地区保留接口给出的 IANA 时区。
/// </summary>
internal static class IpPlaceFactory
{
    internal static LocationPlace? Create(
        bool isMainland,
        string fullName,
        string shortName,
        double latitude,
        double longitude,
        string timeZone)
        => isMainland
            ? LocationPlace.TryCreateForUnresolvedMainland(fullName, shortName, latitude, longitude)
            : LocationPlace.TryCreateForOtherRegion(fullName, shortName, latitude, longitude, timeZone);
}

/// <summary>定位模块共用只读 HTTP 请求封装：非 2xx、网络失败与超时返回 <see langword="null"/>，主动取消正常上抛。</summary>
internal static class LocationHttp
{
    internal static async Task<string?> GetAsync(HttpClient client, Uri uri, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);

        try
        {
            using HttpResponseMessage response = await client
                .SendAsync(request, cancellationToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // 调用方未取消时抛出该异常仅可能源于 HttpClient.Timeout。
            return null;
        }
    }
}

/// <summary>定位响应 JSON 取值助手：兼容数字与数字字符串并拒绝非有限数。</summary>
internal static class LocationJson
{
    internal static string ReadString(JsonElement parent, string propertyName)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(propertyName, out JsonElement element))
        {
            return string.Empty;
        }

        return element.ValueKind switch
        {
            JsonValueKind.String => element.GetString() ?? string.Empty,
            JsonValueKind.Number => element.GetRawText(),
            _ => string.Empty,
        };
    }

    internal static bool TryReadNumber(JsonElement parent, string propertyName, out double value)
    {
        value = 0.0;

        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(propertyName, out JsonElement element))
        {
            return false;
        }

        string? raw = element.ValueKind switch
        {
            JsonValueKind.Number => element.GetRawText(),
            JsonValueKind.String => element.GetString(),
            _ => null,
        };

        return raw is not null
            && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && double.IsFinite(value);
    }

    internal static bool ReadBoolean(JsonElement parent, string propertyName)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(propertyName, out JsonElement element))
        {
            return false;
        }

        return element.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.String => bool.TryParse(element.GetString(), out bool parsed) && parsed,
            _ => false,
        };
    }

    internal static string ReadNestedString(JsonElement parent, string propertyName, string nestedPropertyName)
    {
        if (parent.ValueKind != JsonValueKind.Object
            || !parent.TryGetProperty(propertyName, out JsonElement nested)
            || nested.ValueKind != JsonValueKind.Object)
        {
            return string.Empty;
        }

        return ReadString(nested, nestedPropertyName);
    }
}
