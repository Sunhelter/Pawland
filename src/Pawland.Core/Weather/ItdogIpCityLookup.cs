using System.Text.Json;

namespace Pawland.Core.Weather;

/// <summary>按出口 IP 查询归属城市的只读契约（ADR-0007）。</summary>
public interface IIpCityLookup
{
    Task<IpCityResult?> LookupAsync(CancellationToken cancellationToken = default);
}

/// <summary>出口 IP 归属地查询结果。</summary>
public sealed record IpCityResult(string Ip, string City, string Region);

/// <summary>
/// 基于 <c>https://ipv4.itdog.cn/</c> 的出口 IP 归属地查询（ADR-0007），
/// 只做只读 GET 并自动跳过末段运营商名称。
/// </summary>
public sealed class ItdogIpCityLookup : IIpCityLookup
{
    public const string DefaultEndpoint = "https://ipv4.itdog.cn/";

    private static readonly string[] CarrierNames =
    [
        "联通", "电信", "移动", "铁通", "广电", "教育网", "鹏博士", "长城宽带",
    ];

    private readonly HttpClient _httpClient;
    private readonly string _endpoint;

    public ItdogIpCityLookup(HttpClient httpClient, string endpoint = DefaultEndpoint)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentException.ThrowIfNullOrWhiteSpace(endpoint);

        _httpClient = httpClient;
        _endpoint = endpoint;
    }

    public async Task<IpCityResult?> LookupAsync(CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(_endpoint));
        HttpOutcome outcome = await WeatherHttp.SendAsync(_httpClient, request, cancellationToken).ConfigureAwait(false);

        return outcome.IsSuccess ? Parse(outcome.Body) : null;
    }

    public static IpCityResult? Parse(string? body)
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

            string type = WeatherJson.ReadString(root, "type");
            if (type.Length > 0 && !string.Equals(type, "success", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            string address = WeatherJson.ReadString(root, "address");
            string[] segments = address.Split(
                '/',
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            // 分段格式为「国家/省/市[/运营商]」，至少需要包含国家与省两段。
            if (segments.Length < 2)
            {
                return null;
            }

            string city = PickCity(segments);
            if (city.Length == 0)
            {
                return null;
            }

            string region = segments.Length >= 3 ? segments[1] : string.Empty;
            return new IpCityResult(WeatherJson.ReadString(root, "ip"), city, region);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string PickCity(string[] segments)
    {
        for (int index = Math.Min(2, segments.Length - 1); index >= 1; index--)
        {
            if (!IsCarrier(segments[index]))
            {
                return segments[index];
            }
        }

        return string.Empty;
    }

    private static bool IsCarrier(string value)
        => CarrierNames.Any(carrier => value.Contains(carrier, StringComparison.Ordinal));
}

/// <summary>行政区名后缀归一化与比较（ADR-0007）。</summary>
internal static class RegionName
{
    // 按长度降序排列，避免短后缀先于复合后缀命中。
    private static readonly string[] AdministrativeSuffixes =
    [
        "特别行政区",
        "维吾尔自治区",
        "壮族自治区",
        "回族自治区",
        "自治区",
        "自治州",
        "自治县",
        "自治旗",
        "地区",
        "省",
        "市",
        "区",
        "县",
        "旗",
    ];

    internal static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        string text = value.Trim();

        foreach (string suffix in AdministrativeSuffixes)
        {
            // 只剥离一次且至少保留两个字符，保护「沙市」「芒市」等完整地名。
            if (text.Length > suffix.Length + 1 && text.EndsWith(suffix, StringComparison.Ordinal))
            {
                return text[..^suffix.Length];
            }
        }

        return text;
    }

    internal static bool Matches(string? left, string? right)
    {
        string normalizedLeft = Normalize(left);
        string normalizedRight = Normalize(right);

        return normalizedLeft.Length > 0
            && normalizedRight.Length > 0
            && string.Equals(normalizedLeft, normalizedRight, StringComparison.Ordinal);
    }
}
