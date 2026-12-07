using System.Net;
using Pawland.Core.Location;

namespace Pawland.Tests;

/// <summary>
/// 出口 IP 归属查询测试（ADR-0007）：ipwho.is 与 get.geojs.io 的正常解析、错误响应与缺字段容错，
/// 全部通过注入的 HTTP 桩离线运行。示例 IP 使用 RFC 5737 文档保留段。
/// </summary>
public sealed class IpLocationLookupTests
{
    private const string IpWhoisPayload =
        """
        {
          "ip": "203.0.113.10",
          "success": true,
          "type": "IPv4",
          "country": "美国",
          "country_code": "US",
          "region": "加利福尼亚州",
          "city": "旧金山",
          "latitude": 37.7749,
          "longitude": -122.4194,
          "timezone": { "id": "America/Los_Angeles", "abbr": "PST", "is_dst": false }
        }
        """;

    private const string IpWhoisMainlandPayload =
        """
        {
          "ip": "203.0.113.20",
          "success": true,
          "country": "中国",
          "country_code": "CN",
          "region": "浙江省",
          "city": "杭州市",
          "latitude": 30.29365,
          "longitude": 120.16142,
          "timezone": { "id": "Asia/Shanghai" }
        }
        """;

    private const string GeoJsPayload =
        """
        {
          "ip": "203.0.113.30",
          "country": "美国",
          "country_code": "US",
          "region": "俄勒冈州",
          "city": "波特兰",
          "latitude": "45.5231",
          "longitude": "-122.6765",
          "timezone": "America/Los_Angeles"
        }
        """;

    [Fact]
    public async Task IpWhois_ParsesPlaceWithTimeZoneObject()
    {
        using var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(IpWhoisPayload));
        using var client = new HttpClient(handler);
        var lookup = new IpWhoisLocationLookup(client, new StubLocaleProvider { IpWhoisLanguage = "zh-CN" });

        LocationPlace place = Assert.IsType<LocationPlace>(await lookup.LookupAsync(TestRuntime.Token));

        Assert.False(place.IsMainlandChina);
        Assert.Empty(place.RegionCode);
        Assert.Equal("美国 加利福尼亚州 旧金山", place.FullName);
        Assert.Equal("旧金山", place.ShortName);
        Assert.Equal(37.7749, place.Latitude);
        Assert.Equal(-122.4194, place.Longitude);
        Assert.Equal("America/Los_Angeles", place.TimeZone);
        Assert.Equal("coord:-122.42,37.77", place.LocationKey);

        RecordedRequest request = Assert.Single(handler.Requests);
        Assert.Contains("lang=zh-CN", request.Uri.Query, StringComparison.Ordinal);
        Assert.Contains("fields=success,ip,country,country_code,region,city,latitude,longitude,timezone", request.Uri.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task IpWhois_WhenExitIsMainland_MarksPlaceAsMainlandWithoutRegionCode()
    {
        using var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(IpWhoisMainlandPayload));
        using var client = new HttpClient(handler);
        var lookup = new IpWhoisLocationLookup(client, new StubLocaleProvider());

        LocationPlace place = Assert.IsType<LocationPlace>(await lookup.LookupAsync(TestRuntime.Token));

        Assert.True(place.IsMainlandChina);
        Assert.Empty(place.RegionCode);
        Assert.Equal("浙江省 杭州市", place.FullName);
        Assert.Equal("杭州市", place.ShortName);
        Assert.Equal(LocationPlace.MainlandTimeZone, place.TimeZone);
        Assert.Equal("coord:120.16,30.29", place.LocationKey);
    }

    [Theory]
    [InlineData("{\"success\":false,\"message\":\"reserved range\"}")]
    [InlineData("{}")]
    [InlineData("{\"success\":true,\"country_code\":\"US\",\"latitude\":37.7}")]
    [InlineData("{\"success\":true,\"latitude\":37.7,\"longitude\":-122.4,\"timezone\":{\"id\":\"\"}}")]
    [InlineData("{\"success\":true,\"latitude\":\"NaN\",\"longitude\":-122.4,\"timezone\":{\"id\":\"UTC\"}}")]
    [InlineData("not json")]
    [InlineData("")]
    public void IpWhois_WithInvalidPayload_ReturnsNull(string body)
    {
        Assert.Null(IpWhoisLocationLookup.Parse(body));
    }

    [Fact]
    public void IpWhois_AcceptsTimeZoneAsString()
    {
        const string payload =
            """
            {
              "success": true,
              "country": "德国",
              "country_code": "DE",
              "region": "柏林州",
              "city": "柏林",
              "latitude": 52.52,
              "longitude": 13.405,
              "timezone": "Europe/Berlin"
            }
            """;

        LocationPlace place = Assert.IsType<LocationPlace>(IpWhoisLocationLookup.Parse(payload));

        Assert.Equal("Europe/Berlin", place.TimeZone);
        Assert.Equal("德国 柏林州 柏林", place.FullName);
    }

    [Fact]
    public async Task IpWhois_WhenServerFails_ReturnsNull()
    {
        using var handler = new RecordingHttpMessageHandler(
            _ => HttpResponses.Json("{\"error\":true}", HttpStatusCode.ServiceUnavailable));
        using var client = new HttpClient(handler);
        var lookup = new IpWhoisLocationLookup(client, new StubLocaleProvider());

        Assert.Null(await lookup.LookupAsync(TestRuntime.Token));
    }

    [Fact]
    public async Task GeoJs_ParsesStringCoordinates()
    {
        using var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(GeoJsPayload));
        using var client = new HttpClient(handler);
        var lookup = new GeoJsLocationLookup(client);

        LocationPlace place = Assert.IsType<LocationPlace>(await lookup.LookupAsync(TestRuntime.Token));

        Assert.False(place.IsMainlandChina);
        Assert.Equal("美国 俄勒冈州 波特兰", place.FullName);
        Assert.Equal("波特兰", place.ShortName);
        Assert.Equal(45.5231, place.Latitude);
        Assert.Equal(-122.6765, place.Longitude);
        Assert.Equal("America/Los_Angeles", place.TimeZone);
        Assert.Equal("coord:-122.68,45.52", place.LocationKey);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task GeoJs_WhenExitIsMainland_ReturnsMainlandPlace()
    {
        const string payload =
            """
            {
              "country": "中国",
              "country_code": "CN",
              "region": "广东省",
              "city": "深圳市",
              "latitude": "22.5455",
              "longitude": "114.0683",
              "timezone": "Asia/Shanghai"
            }
            """;

        using var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(payload));
        using var client = new HttpClient(handler);
        var lookup = new GeoJsLocationLookup(client);

        LocationPlace place = Assert.IsType<LocationPlace>(await lookup.LookupAsync(TestRuntime.Token));

        Assert.True(place.IsMainlandChina);
        Assert.Empty(place.RegionCode);
        Assert.Equal("广东省 深圳市", place.FullName);
        Assert.Equal(LocationPlace.MainlandTimeZone, place.TimeZone);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"latitude\":\"45.5\",\"longitude\":\"-122.6\",\"region\":\"俄勒冈州\"}")]
    [InlineData("{\"latitude\":\"45.5\",\"longitude\":\"-122.6\",\"timezone\":\"America/Los_Angeles\"}")]
    [InlineData("{\"latitude\":\"abc\",\"longitude\":\"-122.6\",\"country\":\"美国\",\"timezone\":\"America/Los_Angeles\"}")]
    [InlineData("not json")]
    public void GeoJs_WithInvalidPayload_ReturnsNull(string body)
    {
        Assert.Null(GeoJsLocationLookup.Parse(body));
    }
}
