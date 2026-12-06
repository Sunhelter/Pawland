using System.Net;
using Pawland.Core.Security;
using Pawland.Core.Weather;

namespace Pawland.Tests;

/// <summary>
/// 和风天气城市地理编码的离线测试：解析、<c>adm</c> 消歧、请求头携带 Key 与各类失败降级，
/// 全部由自定义 <see cref="HttpMessageHandler"/> 拦截，不发起真实外网请求。
/// </summary>
public sealed class QWeatherGeocodingServiceTests : IDisposable
{
    private const string Host = "abc123.qweatherapi.com";
    private const string ApiKey = "geo-key-123";

    private const string HangzhouPayload =
        """
        {
          "code": "200",
          "location": [
            {
              "name": "杭州",
              "id": "101210101",
              "lat": "30.27410",
              "lon": "120.15510",
              "adm2": "杭州",
              "adm1": "浙江省",
              "country": "中国",
              "tz": "Asia/Shanghai",
              "type": "city"
            }
          ]
        }
        """;

    private const string BeijingPayload =
        """
        {
          "code": "200",
          "location": [
            {
              "name": "北京",
              "lat": "39.90499",
              "lon": "116.40529",
              "adm2": "北京",
              "adm1": "北京市",
              "tz": "Asia/Shanghai"
            }
          ]
        }
        """;

    private readonly string _directory;
    private readonly string _quotaPath;
    private readonly FakeClock _clock = new();
    private readonly InMemorySecretStore _secrets = new();

    public QWeatherGeocodingServiceTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "PawlandTests", Guid.NewGuid().ToString("N"));
        _quotaPath = Path.Combine(_directory, "qweather-quota.json");
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 临时目录清理失败不影响测试结论。
        }
    }

    [Fact]
    public async Task Search_ParsesLocationAndSendsKeyInHeader()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(HangzhouPayload));
        using var client = new HttpClient(handler);
        QWeatherGeocodingService service = CreateService(client);

        IReadOnlyList<WeatherLocation> results = await service.SearchAsync("杭州", TestRuntime.Token);

        WeatherLocation location = Assert.Single(results);
        Assert.Equal("杭州, 浙江省", location.Name);
        Assert.Equal(30.27410, location.Latitude, 6);
        Assert.Equal(120.15510, location.Longitude, 6);
        Assert.Equal("Asia/Shanghai", location.TimeZone);

        RecordedRequest request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal($"https://{Host}{QWeatherGeocodingService.LookupPath}", request.Uri.GetLeftPart(UriPartial.Path));
        Assert.Contains("lang=zh", request.Uri.Query, StringComparison.Ordinal);
        Assert.Contains(
            $"number={QWeatherGeocodingService.MaxSearchResults}",
            request.Uri.Query,
            StringComparison.Ordinal);
        Assert.DoesNotContain("adm=", request.Uri.Query, StringComparison.Ordinal);

        // Key 只出现在请求头，不进入 URL，避免被日志或代理记录。
        Assert.Equal(ApiKey, request.Header(QWeatherGeocodingService.ApiKeyHeaderName));
        Assert.DoesNotContain(ApiKey, request.Uri.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Search_ForMunicipality_DoesNotRepeatRegionName()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(BeijingPayload));
        using var client = new HttpClient(handler);
        QWeatherGeocodingService service = CreateService(client);

        IReadOnlyList<WeatherLocation> results = await service.SearchAsync("北京", TestRuntime.Token);

        Assert.Equal("北京", Assert.Single(results).Name);
    }

    [Fact]
    public async Task ResolveCityAsync_SendsAdmRegion()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(HangzhouPayload));
        using var client = new HttpClient(handler);
        QWeatherGeocodingService service = CreateService(client);

        WeatherLocation? location = await service.ResolveCityAsync("杭州", "浙江", TestRuntime.Token);

        Assert.NotNull(location);
        Assert.Equal(30.27410, location.Latitude, 6);

        RecordedRequest request = Assert.Single(handler.Requests);
        string query = Uri.UnescapeDataString(request.Uri.Query);
        Assert.Contains("location=杭州", query, StringComparison.Ordinal);
        Assert.Contains("adm=浙江", query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ResolveCityAsync_WhenAdmMisses_RetriesWithoutAdm()
    {
        var handler = new RecordingHttpMessageHandler(request =>
            request.Uri.Query.Contains("adm=", StringComparison.Ordinal)
                ? HttpResponses.Json("""{ "code": "200", "location": [] }""")
                : HttpResponses.Json(HangzhouPayload));
        using var client = new HttpClient(handler);
        QWeatherGeocodingService service = CreateService(client);

        WeatherLocation? location = await service.ResolveCityAsync("杭州", "浙江", TestRuntime.Token);

        Assert.NotNull(location);
        Assert.Equal(2, handler.CallCount);
        Assert.Contains("adm=", handler.Requests[0].Uri.Query, StringComparison.Ordinal);
        Assert.DoesNotContain("adm=", handler.Requests[1].Uri.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ResolveCityAsync_WhenCityEqualsRegion_SkipsAdmQuery()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(BeijingPayload));
        using var client = new HttpClient(handler);
        QWeatherGeocodingService service = CreateService(client);

        WeatherLocation? location = await service.ResolveCityAsync("北京", "北京", TestRuntime.Token);

        Assert.NotNull(location);
        RecordedRequest request = Assert.Single(handler.Requests);
        Assert.DoesNotContain("adm=", request.Uri.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ResolveCityAsync_WhenCityAndRegionDifferBySuffix_SkipsAdmQuery()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(BeijingPayload));
        using var client = new HttpClient(handler);
        QWeatherGeocodingService service = CreateService(client);

        WeatherLocation? location = await service.ResolveCityAsync("北京市", "北京", TestRuntime.Token);

        Assert.NotNull(location);
        RecordedRequest request = Assert.Single(handler.Requests);
        Assert.DoesNotContain("adm=", request.Uri.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ResolveCityAsync_WhenBusinessCodeIs404_RetriesWithoutAdm()
    {
        var handler = new RecordingHttpMessageHandler(request =>
            request.Uri.Query.Contains("adm=", StringComparison.Ordinal)
                ? HttpResponses.Json("""{ "code": "404" }""")
                : HttpResponses.Json(HangzhouPayload));
        using var client = new HttpClient(handler);
        QWeatherGeocodingService service = CreateService(client);

        WeatherLocation? location = await service.ResolveCityAsync("杭州", "浙江", TestRuntime.Token);

        Assert.NotNull(location);
        Assert.Equal(2, handler.CallCount);
    }

    [Fact]
    public async Task ResolveCityAsync_WhenFirstQueryIsRejected_DoesNotRetryOrConsumeQuotaAgain()
    {
        var handler = new RecordingHttpMessageHandler(request =>
            request.Uri.Query.Contains("adm=", StringComparison.Ordinal)
                ? HttpResponses.Json("{}", HttpStatusCode.Unauthorized)
                : HttpResponses.Json(HangzhouPayload));
        using var client = new HttpClient(handler);
        MonthlyQuotaTracker tracker = CreateTracker();
        QWeatherGeocodingService service = new(client, _secrets, tracker, Host);
        _secrets.WriteString(SecretSlots.QWeatherKey, ApiKey);

        WeatherLocation? location = await service.ResolveCityAsync("杭州", "浙江", TestRuntime.Token);

        // 鉴权失败不是「没有匹配」，重查只会再消耗一次配额并拉长等待。
        Assert.Null(location);
        Assert.Equal(1, handler.CallCount);
        Assert.Equal(1, tracker.ReadState().Count);
    }

    [Fact]
    public async Task ResolveCityAsync_WhenFirstQueryTimesOut_DoesNotRetry()
    {
        var handler = new ThrowingHandler(new HttpRequestException("timeout"));
        using var client = new HttpClient(handler);
        QWeatherGeocodingService service = CreateService(client);

        Assert.Null(await service.ResolveCityAsync("杭州", "浙江", TestRuntime.Token));
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public void Constructor_RejectsNonOfficialHost()
    {
        using var client = new HttpClient(new RecordingHttpMessageHandler(_ => HttpResponses.Json(HangzhouPayload)));

        Assert.Throws<ArgumentException>(
            () => new QWeatherGeocodingService(client, _secrets, CreateTracker(), "abc.example.com"));
        Assert.Throws<ArgumentException>(
            () => new QWeatherGeocodingService(client, _secrets, CreateTracker(), "https://abc.qweatherapi.com/geo"));
    }

    [Fact]
    public async Task Search_WhenKeyMissing_ReturnsEmptyWithoutRequest()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(HangzhouPayload));
        using var client = new HttpClient(handler);
        var service = new QWeatherGeocodingService(client, _secrets, CreateTracker(), Host);

        Assert.Empty(await service.SearchAsync("杭州", TestRuntime.Token));
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task Search_WhenQuotaExhausted_ReturnsEmptyWithoutRequest()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(HangzhouPayload));
        using var client = new HttpClient(handler);
        MonthlyQuotaTracker tracker = CreateTracker(limit: 1);
        Assert.True(tracker.TryConsume());
        QWeatherGeocodingService service = new(client, _secrets, tracker, Host);
        _secrets.WriteString(SecretSlots.QWeatherKey, ApiKey);

        Assert.Empty(await service.SearchAsync("杭州", TestRuntime.Token));
        Assert.Equal(0, handler.CallCount);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Search_WhenRequestIsRejected_ReturnsEmpty(HttpStatusCode status)
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json("{}", status));
        using var client = new HttpClient(handler);
        QWeatherGeocodingService service = CreateService(client);

        Assert.Empty(await service.SearchAsync("杭州", TestRuntime.Token));
        Assert.Equal(1, handler.CallCount);
    }

    [Theory]
    [InlineData("401")]
    [InlineData("403")]
    [InlineData("429")]
    [InlineData("404")]
    public async Task Search_WhenBusinessCodeIsNotSuccess_ReturnsEmpty(string code)
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json($$"""{ "code": "{{code}}" }"""));
        using var client = new HttpClient(handler);
        QWeatherGeocodingService service = CreateService(client);

        Assert.Empty(await service.SearchAsync("杭州", TestRuntime.Token));
    }

    [Fact]
    public async Task Search_WhenBodyIsMalformed_ReturnsEmpty()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json("""{ "code": "200", "location": ["""));
        using var client = new HttpClient(handler);
        QWeatherGeocodingService service = CreateService(client);

        Assert.Empty(await service.SearchAsync("杭州", TestRuntime.Token));
    }

    [Fact]
    public async Task Search_SkipsCandidatesWithInvalidCoordinates()
    {
        const string body =
            """
            {
              "code": "200",
              "location": [
                { "name": "越界", "lat": "120.0", "lon": "200.0", "adm1": "浙江省" },
                { "name": "杭州", "lat": "30.27410", "lon": "120.15510", "adm1": "浙江省" }
              ]
            }
            """;
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(body));
        using var client = new HttpClient(handler);
        QWeatherGeocodingService service = CreateService(client);

        IReadOnlyList<WeatherLocation> results = await service.SearchAsync("杭州", TestRuntime.Token);

        Assert.Equal("杭州, 浙江省", Assert.Single(results).Name);
    }

    [Fact]
    public async Task Search_WhenNetworkThrows_ReturnsEmpty()
    {
        var handler = new ThrowingHandler(new HttpRequestException("dns"));
        using var client = new HttpClient(handler);
        QWeatherGeocodingService service = CreateService(client);

        Assert.Empty(await service.SearchAsync("杭州", TestRuntime.Token));
    }

    [Fact]
    public async Task Search_WhenQueryIsBlank_ReturnsEmptyWithoutRequest()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(HangzhouPayload));
        using var client = new HttpClient(handler);
        QWeatherGeocodingService service = CreateService(client);

        Assert.Empty(await service.SearchAsync("   ", TestRuntime.Token));
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task Search_CountsRequestsAgainstSharedMonthlyQuota()
    {
        // 带 adm 的查询无结果，触发去掉 adm 的第二次查询，两次都要计入配额。
        var handler = new RecordingHttpMessageHandler(request =>
            request.Uri.Query.Contains("adm=", StringComparison.Ordinal)
                ? HttpResponses.Json("""{ "code": "200", "location": [] }""")
                : HttpResponses.Json(HangzhouPayload));
        using var client = new HttpClient(handler);
        MonthlyQuotaTracker tracker = CreateTracker();
        QWeatherGeocodingService service = new(client, _secrets, tracker, Host);
        _secrets.WriteString(SecretSlots.QWeatherKey, ApiKey);

        await service.ResolveCityAsync("杭州", "浙江", TestRuntime.Token);

        Assert.Equal(2, handler.CallCount);
        Assert.Equal(2, tracker.ReadState().Count);
    }

    private MonthlyQuotaTracker CreateTracker(int limit = MonthlyQuotaTracker.DefaultMonthlyLimit)
        => new(_quotaPath, limit, _clock.Read);

    private QWeatherGeocodingService CreateService(HttpClient client)
    {
        _secrets.WriteString(SecretSlots.QWeatherKey, ApiKey);
        return new QWeatherGeocodingService(client, _secrets, CreateTracker(), Host);
    }

    /// <summary>直接抛异常的处理器，模拟 DNS 失败这类连接层错误，并记录调用次数。</summary>
    private sealed class ThrowingHandler(Exception toThrow) : HttpMessageHandler
    {
        /// <summary>已发生的请求次数。</summary>
        public int CallCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromException<HttpResponseMessage>(toThrow);
        }
    }
}
