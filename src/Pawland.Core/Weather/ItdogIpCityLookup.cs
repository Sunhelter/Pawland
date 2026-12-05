using System.Text.Json;

namespace Pawland.Core.Weather;

/// <summary>
/// 基于 <c>https://ipv4.itdog.cn/</c> 的出口 IP 归属地查询（ADR-0007）。
/// </summary>
/// <remarks>
/// 接口返回 <c>{"type":"success","version":"IPV4","ip":"221.11.102.9","address":"中国/陕西/西安/中国联通"}</c>，
/// 仅执行只读 GET，不携带任何凭据。城市取自 <c>address</c> 的分段，并自动跳过运营商名称。
/// </remarks>
public sealed class ItdogIpCityLookup : IIpCityLookup
{
    /// <summary>默认查询地址。可在构造时替换，便于测试。</summary>
    public const string DefaultEndpoint = "https://ipv4.itdog.cn/";

    /// <summary><c>address</c> 中可能出现的运营商名称：命中说明该段非行政区，需向前回退一段。</summary>
    private static readonly string[] CarrierNames =
    [
        "联通", "电信", "移动", "铁通", "广电", "教育网", "鹏博士", "长城宽带",
    ];

    private readonly HttpClient _httpClient;
    private readonly string _endpoint;

    /// <summary>初始化基于 <c>itdog.cn</c> 的出口 IP 归属地查询器。</summary>
    /// <param name="httpClient">注入的 HTTP 客户端，本类不负责释放。</param>
    /// <param name="endpoint">查询地址，默认 <see cref="DefaultEndpoint"/>。</param>
    public ItdogIpCityLookup(HttpClient httpClient, string endpoint = DefaultEndpoint)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentException.ThrowIfNullOrWhiteSpace(endpoint);

        _httpClient = httpClient;
        _endpoint = endpoint;
    }

    /// <inheritdoc />
    public async Task<IpCityResult?> LookupAsync(CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(_endpoint));
        HttpOutcome outcome = await WeatherHttp.SendAsync(_httpClient, request, cancellationToken).ConfigureAwait(false);

        return outcome.IsSuccess ? Parse(outcome.Body) : null;
    }

    /// <summary>解析 itdog 的归属地响应。</summary>
    /// <param name="body">响应正文。</param>
    /// <returns>IP 与城市；<c>type</c> 不是 success、地址为空或解析失败时为 <see langword="null"/>。</returns>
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

            // 接口异常时可能返回 {"type":"fail","msg":"..."}，不视为有效结果。
            string type = WeatherJson.ReadString(root, "type");
            if (type.Length > 0 && !string.Equals(type, "success", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            string address = WeatherJson.ReadString(root, "address");
            string[] segments = address.Split(
                '/',
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            // 形如「中国/陕西/西安/中国联通」：第 0 段为国家，第 1 段为省，第 2 段为城市，末段可能为运营商。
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

    /// <summary>从地址分段中提取城市：优先第 2 段，命中运营商名称时回退至前一段。</summary>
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

    /// <summary>判断分段文本是否包含常见运营商关键字。</summary>
    private static bool IsCarrier(string value)
    {
        foreach (string carrier in CarrierNames)
        {
            if (value.Contains(carrier, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
