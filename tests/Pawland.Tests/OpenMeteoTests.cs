using System.Net;
using Pawland.Core.Capsules;
using Pawland.Core.Settings;
using Pawland.Core.Weather;

namespace Pawland.Tests;

/// <summary>
/// Open-Meteo 实况/预报与地理编码的离线解析测试：自定义 <see cref="HttpMessageHandler"/>
/// 拦截所有请求，不发起真实外网访问。
/// </summary>
public sealed class OpenMeteoTests
{
    private static readonly WeatherLocation Shenzhen = new("深圳", 22.5455, 114.0683);

    [Theory]
    [InlineData(0, WeatherCondition.Clear, "晴")]
    [InlineData(2, WeatherCondition.PartlyCloudy, "多云")]
    [InlineData(3, WeatherCondition.Cloudy, "阴")]
    [InlineData(45, WeatherCondition.Fog, "雾")]
    [InlineData(51, WeatherCondition.Drizzle, "毛毛雨")]
    [InlineData(61, WeatherCondition.Rain, "雨")]
    [InlineData(71, WeatherCondition.Snow, "雪")]
    [InlineData(95, WeatherCondition.Thunderstorm, "雷雨")]
    [InlineData(999, WeatherCondition.Unknown, "未知")]
    public async Task Fetch_MapsWmoCodeToCondition(int code, WeatherCondition expectedCondition, string expectedText)
    {
        var clock = new FakeClock();
        RecordingHttpMessageHandler handler = JsonHandler(BuildPayload(code));
        using var client = new HttpClient(handler);
        var provider = new OpenMeteoWeatherProvider(client, clock.Read);

        WeatherFetchResult result = await provider.FetchAsync(Shenzhen, TestRuntime.Token);

        Assert.True(result.Succeeded);
        Assert.Equal(expectedCondition, result.Snapshot!.Condition);
        Assert.Equal(expectedText, result.Snapshot.ConditionText);
    }

    [Fact]
    public async Task Fetch_ParsesCurrentAndDailyFields()
    {
        var clock = new FakeClock();
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(BuildPayload(3)));
        using var client = new HttpClient(handler);
        var provider = new OpenMeteoWeatherProvider(client, clock.Read);

        WeatherFetchResult result = await provider.FetchAsync(Shenzhen, TestRuntime.Token);

        Assert.True(result.Succeeded);
        WeatherSnapshot snapshot = result.Snapshot!;
        Assert.Equal(WeatherProviderKind.OpenMeteo, snapshot.Provider);
        Assert.Equal("深圳", snapshot.CityName);
        Assert.Equal(19.4, snapshot.TemperatureCelsius!.Value, 6);
        Assert.Equal(23.1, snapshot.TodayHighCelsius!.Value, 6);
        Assert.Equal(16.2, snapshot.TodayLowCelsius!.Value, 6);
        Assert.Equal(35.0, snapshot.PrecipitationProbabilityPercent!.Value, 6);
        Assert.Equal(0.4, snapshot.PrecipitationMillimeters!.Value, 6);
        Assert.Equal(12.6, snapshot.WindSpeedKilometersPerHour!.Value, 6);
        Assert.Equal(45.0, snapshot.WindDirectionDegrees!.Value, 6);
        Assert.Equal("东北", snapshot.WindDirectionText);
        Assert.Equal(clock.Now, snapshot.FetchedAt);
        Assert.False(snapshot.IsStale);
        Assert.Null(snapshot.ErrorMessage);
        Assert.False(provider.IsPaused);

        RecordedRequest request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.StartsWith(OpenMeteoWeatherProvider.ForecastEndpoint, request.Uri.ToString(), StringComparison.Ordinal);
        Assert.Contains("latitude=22.5455", request.Uri.Query, StringComparison.Ordinal);
        Assert.Contains("longitude=114.0683", request.Uri.Query, StringComparison.Ordinal);
        Assert.Contains("timezone=auto", request.Uri.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Fetch_UsesLocationTimeZone()
    {
        RecordingHttpMessageHandler handler = JsonHandler(BuildPayload(0));
        using var client = new HttpClient(handler);
        var provider = new OpenMeteoWeatherProvider(client);
        var location = new WeatherLocation("上海", 31.2304, 121.4737, "Asia/Shanghai");

        await provider.FetchAsync(location, TestRuntime.Token);

        // 时区随位置透传，不再写死 auto。
        Assert.Contains("timezone=Asia%2FShanghai", handler.Requests[0].Uri.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Fetch_WhenServerReturnsServerError_ReturnsNetworkFailure()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json("{}", HttpStatusCode.ServiceUnavailable));
        using var client = new HttpClient(handler);
        var provider = new OpenMeteoWeatherProvider(client);

        WeatherFetchResult result = await provider.FetchAsync(Shenzhen, TestRuntime.Token);

        Assert.False(result.Succeeded);
        Assert.Equal(WeatherFailureKind.Network, result.FailureKind);
        Assert.Contains("503", result.ErrorMessage!, StringComparison.Ordinal);
        Assert.False(result.PausesAutoRetry);
    }

    [Fact]
    public async Task Fetch_WhenRateLimited_ReturnsRateLimitedFailure()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json("{}", HttpStatusCode.TooManyRequests));
        using var client = new HttpClient(handler);
        var provider = new OpenMeteoWeatherProvider(client);

        WeatherFetchResult result = await provider.FetchAsync(Shenzhen, TestRuntime.Token);

        Assert.Equal(WeatherFailureKind.RateLimited, result.FailureKind);
    }

    [Fact]
    public async Task Fetch_WhenBodyIsNotJson_ReturnsInvalidResponse()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json("<html>oops</html>"));
        using var client = new HttpClient(handler);
        var provider = new OpenMeteoWeatherProvider(client);

        WeatherFetchResult result = await provider.FetchAsync(Shenzhen, TestRuntime.Token);

        Assert.Equal(WeatherFailureKind.InvalidResponse, result.FailureKind);
    }

    [Fact]
    public async Task Fetch_WhenPayloadMissesTemperature_ReturnsInvalidResponse()
    {
        RecordingHttpMessageHandler handler = JsonHandler("""{ "current": { "weather_code": 0 }, "daily": {} }""");
        using var client = new HttpClient(handler);
        var provider = new OpenMeteoWeatherProvider(client);

        WeatherFetchResult result = await provider.FetchAsync(Shenzhen, TestRuntime.Token);

        Assert.Equal(WeatherFailureKind.InvalidResponse, result.FailureKind);
    }

    [Fact]
    public async Task Fetch_WhenNetworkThrows_ReturnsNetworkFailure()
    {
        var handler = new ThrowingHandler(new HttpRequestException("dns"));
        using var client = new HttpClient(handler);
        var provider = new OpenMeteoWeatherProvider(client);

        WeatherFetchResult result = await provider.FetchAsync(Shenzhen, TestRuntime.Token);

        Assert.Equal(WeatherFailureKind.Network, result.FailureKind);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task Fetch_WhenNonFiniteTemperature_ReturnsInvalidResponse()
    {
        RecordingHttpMessageHandler handler = JsonHandler(
            """{ "current": { "temperature_2m": "NaN", "weather_code": 0 } }""");
        using var client = new HttpClient(handler);
        var provider = new OpenMeteoWeatherProvider(client);

        WeatherFetchResult result = await provider.FetchAsync(Shenzhen, TestRuntime.Token);

        Assert.Equal(WeatherFailureKind.InvalidResponse, result.FailureKind);
    }

    [Fact]
    public async Task Search_ParsesCandidatesWithRegionAndTimeZone()
    {
        const string body =
            """
            {
              "results": [
                { "name": "深圳", "latitude": 22.54554, "longitude": 114.0683, "admin1": "广东省", "timezone": "Asia/Shanghai" },
                { "name": "深圳镇", "latitude": 24.1, "longitude": 115.2, "admin1": "江西省", "timezone": "Asia/Shanghai" }
              ]
            }
            """;
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(body));
        using var client = new HttpClient(handler);
        var service = new OpenMeteoGeocodingService(client);

        IReadOnlyList<WeatherLocation> results = await service.SearchAsync("深圳", TestRuntime.Token);

        Assert.Equal(2, results.Count);
        Assert.Equal("深圳, 广东省", results[0].Name);
        Assert.Equal(22.54554, results[0].Latitude, 6);
        Assert.Equal(114.0683, results[0].Longitude, 6);
        Assert.Equal("Asia/Shanghai", results[0].TimeZone);
        Assert.Contains("name=", handler.Requests[0].Uri.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Search_ForMunicipality_DoesNotRepeatRegionName()
    {
        const string body =
            """
            {
              "results": [
                { "name": "北京", "latitude": 39.9042, "longitude": 116.4074, "admin1": "北京市", "timezone": "Asia/Shanghai" }
              ]
            }
            """;
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(body));
        using var client = new HttpClient(handler);
        var service = new OpenMeteoGeocodingService(client);

        IReadOnlyList<WeatherLocation> results = await service.SearchAsync("北京", TestRuntime.Token);

        // 省级名与城市名指向同一地区时不再拼接，避免出现「北京, 北京市」。
        Assert.Equal("北京", Assert.Single(results).Name);
    }

    [Fact]
    public async Task Search_WhenQueryBlank_ReturnsEmptyWithoutRequest()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json("{}"));
        using var client = new HttpClient(handler);
        var service = new OpenMeteoGeocodingService(client);

        Assert.Empty(await service.SearchAsync("   ", TestRuntime.Token));
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task Search_WhenPayloadIsBroken_ReturnsEmpty()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json("{ not json"));
        using var client = new HttpClient(handler);
        var service = new OpenMeteoGeocodingService(client);

        Assert.Empty(await service.SearchAsync("深圳", TestRuntime.Token));
    }

    [Fact]
    public async Task Search_SkipsCandidatesWithInvalidCoordinates()
    {
        const string body =
            """
            {
              "results": [
                { "name": "越界", "latitude": 120.0, "longitude": 200.0, "timezone": "Asia/Shanghai" },
                { "name": "深圳", "latitude": 22.5, "longitude": 114.0, "timezone": "Asia/Shanghai" }
              ]
            }
            """;
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(body));
        using var client = new HttpClient(handler);
        var service = new OpenMeteoGeocodingService(client);

        IReadOnlyList<WeatherLocation> results = await service.SearchAsync("深圳", TestRuntime.Token);

        Assert.Single(results);
        Assert.Equal("深圳", results[0].Name);
    }

    [Fact]
    public async Task Locate_ParsesCityFromIpResponse()
    {
        const string body =
            """
            {
              "city": "深圳",
              "region": "广东省",
              "country_name": "中国",
              "latitude": 22.54554,
              "longitude": 114.0683,
              "timezone": "Asia/Shanghai"
            }
            """;
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(body));
        using var client = new HttpClient(handler);
        var service = new OpenMeteoGeocodingService(client, "https://ip.example.test/json/");

        WeatherLocation? location = await service.LocateAsync(TestRuntime.Token);

        Assert.NotNull(location);
        Assert.Equal("深圳", location.Name);
        Assert.Equal(22.54554, location.Latitude, 6);
        Assert.Equal("https://ip.example.test/json/", handler.Requests[0].Uri.ToString());
    }

    [Fact]
    public async Task Locate_WhenRequestFails_ReturnsNull()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json("{}", HttpStatusCode.InternalServerError));
        using var client = new HttpClient(handler);
        var service = new OpenMeteoGeocodingService(client, "https://ip.example.test/json/");

        Assert.Null(await service.LocateAsync(TestRuntime.Token));
    }

    [Fact]
    public async Task Locate_WhenCoordinatesMissing_ReturnsNull()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json("""{ "city": "深圳" }"""));
        using var client = new HttpClient(handler);
        var service = new OpenMeteoGeocodingService(client, "https://ip.example.test/json/");

        Assert.Null(await service.LocateAsync(TestRuntime.Token));
    }

    [Theory]
    [InlineData(double.NaN, 114.0)]
    [InlineData(91.0, 114.0)]
    [InlineData(22.0, 181.0)]
    [InlineData(double.PositiveInfinity, 114.0)]
    public void WeatherLocation_RejectsInvalidCoordinates(double latitude, double longitude)
    {
        Assert.False(WeatherLocation.IsValidCoordinate(latitude, longitude));
        Assert.Throws<ArgumentOutOfRangeException>(() => new WeatherLocation("测试", latitude, longitude));
        Assert.Null(WeatherLocation.TryCreate("测试", latitude, longitude));
    }

    [Fact]
    public void WeatherLocation_UsesFallbacksForBlankNameAndTimeZone()
    {
        var location = new WeatherLocation("   ", 22.5, 114.0, "  ");

        Assert.Equal(WeatherLocation.DefaultName, location.Name);
        Assert.Equal(WeatherLocation.AutomaticTimeZone, location.TimeZone);
    }

    [Theory]
    [InlineData(0.0, "北")]
    [InlineData(45.0, "东北")]
    [InlineData(90.0, "东")]
    [InlineData(180.0, "南")]
    [InlineData(270.0, "西")]
    [InlineData(350.0, "北")]
    [InlineData(double.NaN, "")]
    public void WindDirection_MapsDegreesToChineseCompass(double degrees, string expected)
    {
        Assert.Equal(expected, WindDirection.ToText(degrees));
    }

    /// <summary>构造一份包含实况与当日预报的最小响应。</summary>
    private static string BuildPayload(int code) => $$"""
        {
          "latitude": 22.5,
          "longitude": 114.05,
          "timezone": "Asia/Shanghai",
          "current": {
            "time": "2026-12-02T08:00",
            "temperature_2m": 19.4,
            "weather_code": {{code}},
            "precipitation": 0.0,
            "wind_speed_10m": 12.6,
            "wind_direction_10m": 45
          },
          "daily": {
            "time": ["2026-12-02"],
            "temperature_2m_max": [23.1],
            "temperature_2m_min": [16.2],
            "precipitation_probability_max": [35],
            "precipitation_sum": [0.4]
          }
        }
        """;

    private static RecordingHttpMessageHandler JsonHandler(string body)
        => new(_ => HttpResponses.Json(body));

    /// <summary>直接抛异常的处理器，模拟 DNS 失败这类连接层错误。</summary>
    private sealed class ThrowingHandler : HttpMessageHandler
    {
        private readonly Exception _exception;

        public ThrowingHandler(Exception exception) => _exception = exception;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) => Task.FromException<HttpResponseMessage>(_exception);
    }
}
