using System.Net;
using Pawland.Core.Weather;

namespace Pawland.Tests;

/// <summary>
/// itdog 出口 IP 归属地解析的离线测试：只验证「取 IP 与城市」，
/// 不涉及经纬度匹配与天气请求。
/// </summary>
public sealed class ItdogIpCityTests
{
    private const string Endpoint = "https://ip.example.test/";

    private const string HangzhouBody =
        """{"type":"success","version":"IPV4","ip":"203.0.113.10","address":"中国\/浙江\/杭州\/中国电信"}""";

    [Theory]
    [InlineData("中国/浙江/杭州/中国电信", "杭州", "浙江")]
    [InlineData("中国/北京/北京/中国电信", "北京", "北京")]
    [InlineData("中国/上海/上海", "上海", "上海")]
    [InlineData("中国/广东/深圳/中国移动/5G", "深圳", "广东")]
    [InlineData("中国/浙江", "浙江", "")]
    public void Parse_ReadsCityFromAddress(string address, string expectedCity, string expectedRegion)
    {
        string body = $$"""{"type":"success","version":"IPV4","ip":"203.0.113.10","address":"{{address}}"}""";

        IpCityResult? result = ItdogIpCityLookup.Parse(body);

        Assert.NotNull(result);
        Assert.Equal(expectedCity, result.City);
        Assert.Equal(expectedRegion, result.Region);
        Assert.Equal("203.0.113.10", result.Ip);
    }

    [Fact]
    public void Parse_WhenTypeIsNotSuccess_ReturnsNull()
    {
        Assert.Null(ItdogIpCityLookup.Parse("""{"type":"fail","msg":"查询失败"}"""));
    }

    [Fact]
    public void Parse_WhenAddressMissing_ReturnsNull()
    {
        Assert.Null(ItdogIpCityLookup.Parse("""{"type":"success","ip":"203.0.113.10"}"""));
    }

    [Fact]
    public void Parse_WhenBodyIsNotJson_ReturnsNull()
    {
        Assert.Null(ItdogIpCityLookup.Parse("<html>error</html>"));
    }

    [Fact]
    public async Task Lookup_ParsesCityFromResponse()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(HangzhouBody));
        using var client = new HttpClient(handler);
        var lookup = new ItdogIpCityLookup(client, Endpoint);

        IpCityResult? result = await lookup.LookupAsync(TestRuntime.Token);

        Assert.NotNull(result);
        Assert.Equal("杭州", result.City);
        Assert.Equal("203.0.113.10", result.Ip);
        Assert.Equal(Endpoint, handler.Requests[0].Uri.ToString());
    }

    [Fact]
    public async Task Lookup_WhenRequestFails_ReturnsNull()
    {
        var handler = new RecordingHttpMessageHandler(
            _ => HttpResponses.Json("{}", HttpStatusCode.InternalServerError));
        using var client = new HttpClient(handler);
        var lookup = new ItdogIpCityLookup(client, Endpoint);

        Assert.Null(await lookup.LookupAsync(TestRuntime.Token));
    }
}
