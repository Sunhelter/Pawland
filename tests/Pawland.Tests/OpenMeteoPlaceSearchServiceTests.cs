using System.Net;
using Pawland.Core.Location;

namespace Pawland.Tests;

/// <summary>
/// Open-Meteo 地点检索测试（ADR-0007）：过滤中国大陆条目、展示名去重、语言透传与失败降级，
/// 全部通过注入的 HTTP 桩离线运行。
/// </summary>
public sealed class OpenMeteoPlaceSearchServiceTests
{
    private const string ResultsPayload =
        """
        {
          "results": [
            {
              "id": 1850147, "name": "东京", "latitude": 35.6895, "longitude": 139.69171,
              "country_code": "JP", "timezone": "Asia/Tokyo", "country": "日本",
              "admin1": "东京都", "admin2": "东京"
            },
            {
              "id": 1800000, "name": "杭州", "latitude": 30.29365, "longitude": 120.16142,
              "country_code": "CN", "timezone": "Asia/Shanghai", "country": "中国",
              "admin1": "浙江省", "admin2": "杭州市"
            },
            {
              "id": 1819729, "name": "香港", "latitude": 22.27832, "longitude": 114.17469,
              "country_code": "HK", "timezone": "Asia/Hong_Kong", "country": "中国香港",
              "admin1": "香港", "admin2": ""
            }
          ]
        }
        """;

    [Fact]
    public async Task Search_FiltersMainlandEntriesAndKeepsOtherRegions()
    {
        using var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(ResultsPayload));
        using var client = new HttpClient(handler);
        var service = new OpenMeteoPlaceSearchService(client, new StubLocaleProvider());

        IReadOnlyList<LocationPlace> places = await service.SearchAsync("东京", 8, TestRuntime.Token);

        Assert.Equal(2, places.Count);
        Assert.DoesNotContain(places, place => place.IsMainlandChina);
        Assert.DoesNotContain(places, place => place.ShortName == "杭州");
    }

    [Fact]
    public async Task Search_BuildsDeduplicatedDisplayNames()
    {
        using var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(ResultsPayload));
        using var client = new HttpClient(handler);
        var service = new OpenMeteoPlaceSearchService(client, new StubLocaleProvider());

        IReadOnlyList<LocationPlace> places = await service.SearchAsync("东京", 8, TestRuntime.Token);

        // 「东京都」「东京」相邻同名只保留一次。
        Assert.Equal("东京都 东京", places[0].FullName);
        Assert.Equal("东京", places[0].ShortName);
        Assert.Equal("香港", places[1].FullName);
        Assert.Equal("香港", places[1].ShortName);
    }

    [Fact]
    public async Task Search_ReturnsWgs84CoordinateAndTimeZoneWithoutConversion()
    {
        using var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(ResultsPayload));
        using var client = new HttpClient(handler);
        var service = new OpenMeteoPlaceSearchService(client, new StubLocaleProvider());

        LocationPlace place = (await service.SearchAsync("东京", 8, TestRuntime.Token))[0];

        Assert.Equal(35.6895, place.Latitude);
        Assert.Equal(139.69171, place.Longitude);
        Assert.Equal("Asia/Tokyo", place.TimeZone);
        Assert.False(place.IsMainlandChina);
        Assert.Empty(place.RegionCode);
        Assert.Equal(LocationPlace.CreateCoordinateKey(139.69171, 35.6895), place.LocationKey);
        Assert.True(place.IsValid);
    }

    [Fact]
    public async Task Search_PassesLanguageAndCountToEndpoint()
    {
        using var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(ResultsPayload));
        using var client = new HttpClient(handler);
        var service = new OpenMeteoPlaceSearchService(client, new StubLocaleProvider { OpenMeteoLanguage = "ja" });

        await service.SearchAsync("東京", 20, TestRuntime.Token);

        RecordedRequest request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Contains("name=%E6%9D%B1%E4%BA%AC", request.Uri.Query, StringComparison.Ordinal);
        Assert.Contains("language=ja", request.Uri.Query, StringComparison.Ordinal);

        // 过滤发生在拿到响应之后，请求端按余量多取一批。
        Assert.Contains("count=40", request.Uri.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Search_WithSmallResultLimit_StillRequestsFilteringMargin()
    {
        using var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(ResultsPayload));
        using var client = new HttpClient(handler);
        var service = new OpenMeteoPlaceSearchService(client, new StubLocaleProvider());

        await service.SearchAsync("东京", 1, TestRuntime.Token);

        RecordedRequest request = Assert.Single(handler.Requests);
        Assert.Contains("count=10", request.Uri.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Search_WhenMainlandEntriesRankFirst_StillFillsRequestedCount()
    {
        const string payload =
            """
            {
              "results": [
                { "name": "杭州", "latitude": 30.29, "longitude": 120.16, "country_code": "CN", "timezone": "Asia/Shanghai", "admin1": "浙江省" },
                { "name": "上海", "latitude": 31.23, "longitude": 121.47, "country_code": "CN", "timezone": "Asia/Shanghai", "admin1": "上海市" },
                { "name": "东京", "latitude": 35.6895, "longitude": 139.69171, "country_code": "JP", "timezone": "Asia/Tokyo", "admin1": "东京都" },
                { "name": "大阪", "latitude": 34.6937, "longitude": 135.5023, "country_code": "JP", "timezone": "Asia/Tokyo", "admin1": "大阪府" }
              ]
            }
            """;

        using var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(payload));
        using var client = new HttpClient(handler);
        var service = new OpenMeteoPlaceSearchService(client, new StubLocaleProvider());

        IReadOnlyList<LocationPlace> places = await service.SearchAsync("东京", 2, TestRuntime.Token);

        Assert.Equal(2, places.Count);
        Assert.All(places, place => Assert.False(place.IsMainlandChina));
    }

    [Fact]
    public async Task Search_RespectsResultLimit()
    {
        using var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(ResultsPayload));
        using var client = new HttpClient(handler);
        var service = new OpenMeteoPlaceSearchService(client, new StubLocaleProvider());

        IReadOnlyList<LocationPlace> places = await service.SearchAsync("东京", 1, TestRuntime.Token);

        Assert.Single(places);
        Assert.Equal("东京", places[0].ShortName);
    }

    [Theory]
    [InlineData("{\"results\":[]}")]
    [InlineData("{}")]
    [InlineData("{\"results\":\"none\"}")]
    [InlineData("not json")]
    [InlineData("")]
    public async Task Search_WithEmptyOrInvalidResponse_ReturnsEmpty(string body)
    {
        using var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(body));
        using var client = new HttpClient(handler);
        var service = new OpenMeteoPlaceSearchService(client, new StubLocaleProvider());

        Assert.Empty(await service.SearchAsync("东京", 8, TestRuntime.Token));
    }

    [Fact]
    public async Task Search_WhenServerFails_ReturnsEmpty()
    {
        using var handler = new RecordingHttpMessageHandler(
            _ => HttpResponses.Json("{\"error\":true}", HttpStatusCode.InternalServerError));
        using var client = new HttpClient(handler);
        var service = new OpenMeteoPlaceSearchService(client, new StubLocaleProvider());

        Assert.Empty(await service.SearchAsync("东京", 8, TestRuntime.Token));
    }

    [Fact]
    public async Task Search_SkipsEntriesWithMissingFields()
    {
        const string payload =
            """
            {
              "results": [
                { "name": "缺少坐标", "country_code": "JP", "timezone": "Asia/Tokyo" },
                { "name": "缺少时区", "latitude": 35.0, "longitude": 139.0, "country_code": "JP" },
                { "name": "大阪", "latitude": 34.6937, "longitude": 135.5023, "country_code": "JP", "timezone": "Asia/Tokyo" }
              ]
            }
            """;

        using var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(payload));
        using var client = new HttpClient(handler);
        var service = new OpenMeteoPlaceSearchService(client, new StubLocaleProvider());

        IReadOnlyList<LocationPlace> places = await service.SearchAsync("大阪", 8, TestRuntime.Token);

        LocationPlace place = Assert.Single(places);
        Assert.Equal("大阪", place.ShortName);
    }

    [Fact]
    public async Task Search_WithBlankQuery_DoesNotSendRequest()
    {
        using var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(ResultsPayload));
        using var client = new HttpClient(handler);
        var service = new OpenMeteoPlaceSearchService(client, new StubLocaleProvider());

        Assert.Empty(await service.SearchAsync("   ", 8, TestRuntime.Token));
        Assert.Equal(0, handler.CallCount);
    }
}
