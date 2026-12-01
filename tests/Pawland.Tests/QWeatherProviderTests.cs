using System.Net;
using Pawland.Core.Capsules;
using Pawland.Core.Security;
using Pawland.Core.Settings;
using Pawland.Core.Weather;

namespace Pawland.Tests;

/// <summary>
/// 和风天气提供者的离线测试：解析、鉴权头、熔断与月度配额熔断（ADR-0007）。
/// </summary>
public sealed class QWeatherProviderTests : IDisposable
{
    private const string Host = "abc123.qweatherapi.com";
    private const string ApiKey = "test-key-123";

    private const string NowPayload =
        """
        {
          "code": "200",
          "now": {
            "obsTime": "2026-12-02T08:00+08:00",
            "temp": "19",
            "feelsLike": "18",
            "icon": "104",
            "text": "阴",
            "wind360": "45",
            "windDir": "东北风",
            "windScale": "2",
            "windSpeed": "12",
            "humidity": "70",
            "precip": "0.0"
          }
        }
        """;

    private const string DailyPayload =
        """
        {
          "code": "200",
          "daily": [
            {
              "fxDate": "2026-12-02",
              "tempMax": "23",
              "tempMin": "16",
              "iconDay": "104",
              "textDay": "阴",
              "wind360Day": "45",
              "precip": "0.5"
            }
          ]
        }
        """;

    private readonly string _directory;
    private readonly string _quotaPath;
    private readonly FakeClock _clock = new();
    private readonly InMemorySecretStore _secrets = new();

    public QWeatherProviderTests()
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
    public async Task Fetch_ParsesLiveAndDailyForecast()
    {
        var handler = new RecordingHttpMessageHandler(RespondByPath);
        using var client = new HttpClient(handler);
        QWeatherProvider provider = CreateProvider(client);
        var location = new WeatherLocation("深圳", 22.5455, 114.0683);

        WeatherFetchResult result = await provider.FetchAsync(location, TestRuntime.Token);

        Assert.True(result.Succeeded);
        WeatherSnapshot snapshot = result.Snapshot!;
        Assert.Equal(WeatherProviderKind.QWeather, snapshot.Provider);
        Assert.Equal("深圳", snapshot.CityName);
        Assert.Equal(19.0, snapshot.TemperatureCelsius!.Value, 6);
        Assert.Equal(WeatherCondition.Cloudy, snapshot.Condition);
        Assert.Equal("阴", snapshot.ConditionText);
        Assert.Equal(23.0, snapshot.TodayHighCelsius!.Value, 6);
        Assert.Equal(16.0, snapshot.TodayLowCelsius!.Value, 6);
        Assert.Equal(0.5, snapshot.PrecipitationMillimeters!.Value, 6);
        Assert.Equal(12.0, snapshot.WindSpeedKilometersPerHour!.Value, 6);
        Assert.Equal("东北", snapshot.WindDirectionText);
        Assert.Equal(_clock.Now, snapshot.FetchedAt);

        Assert.Equal(2, handler.CallCount);
        Assert.All(handler.Requests, request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.StartsWith($"https://{Host}/v7/weather/", request.Uri.ToString(), StringComparison.Ordinal);
        });

        // Key 只出现在请求头里，不拼进 URL。
        Assert.All(handler.Requests, request => Assert.Equal(ApiKey, request.Header(QWeatherProvider.ApiKeyHeaderName)));
        Assert.All(handler.Requests, request => Assert.DoesNotContain("key", request.Uri.Query, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Fetch_CountsBothRequestsAgainstMonthlyQuota()
    {
        var handler = new RecordingHttpMessageHandler(RespondByPath);
        using var client = new HttpClient(handler);
        var tracker = new MonthlyQuotaTracker(_quotaPath, 10, _clock.Read);
        QWeatherProvider provider = CreateProvider(client, tracker);

        await provider.FetchAsync(new WeatherLocation("深圳", 22.5455, 114.0683), TestRuntime.Token);

        Assert.Equal(2, tracker.ReadState().Count);
    }

    [Fact]
    public async Task Fetch_WhenKeyMissing_ReturnsMissingCredentialWithoutRequest()
    {
        var handler = new RecordingHttpMessageHandler(RespondByPath);
        using var client = new HttpClient(handler);
        QWeatherProvider provider = new(client, _secrets, CreateTracker(), Host, _clock.Read);

        WeatherFetchResult result = await provider.FetchAsync(new WeatherLocation("深圳", 22.5, 114.0), TestRuntime.Token);

        Assert.Equal(WeatherFailureKind.MissingCredential, result.FailureKind);
        Assert.Contains("API Key", result.ErrorMessage!, StringComparison.Ordinal);
        Assert.Equal(0, handler.CallCount);
        Assert.False(provider.IsPaused);
        Assert.False(result.PausesAutoRetry);
    }

    [Fact]
    public async Task Fetch_WhenUnauthorized_PausesAndSkipsFurtherRequests()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json("{}", HttpStatusCode.Unauthorized));
        using var client = new HttpClient(handler);
        QWeatherProvider provider = CreateProvider(client);

        WeatherFetchResult first = await provider.FetchAsync(new WeatherLocation("深圳", 22.5, 114.0), TestRuntime.Token);

        Assert.Equal(WeatherFailureKind.Unauthorized, first.FailureKind);
        Assert.True(provider.IsPaused);
        Assert.Equal(_clock.Now + QWeatherProvider.UnauthorizedPause, provider.PausedUntil);

        WeatherFetchResult second = await provider.FetchAsync(new WeatherLocation("深圳", 22.5, 114.0), TestRuntime.Token);

        Assert.Equal(WeatherFailureKind.Paused, second.FailureKind);
        Assert.Equal(1, handler.CallCount);
        Assert.True(second.PausesAutoRetry);
    }

    [Fact]
    public async Task Fetch_WhenBusinessCodeIs401_Pauses()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json("""{ "code": "401" }"""));
        using var client = new HttpClient(handler);
        QWeatherProvider provider = CreateProvider(client);

        WeatherFetchResult result = await provider.FetchAsync(new WeatherLocation("深圳", 22.5, 114.0), TestRuntime.Token);

        Assert.Equal(WeatherFailureKind.Unauthorized, result.FailureKind);
        Assert.True(provider.IsPaused);
    }

    [Fact]
    public async Task Fetch_WhenRateLimited_RespectsRetryAfterAndRecovers()
    {
        int calls = 0;
        var handler = new RecordingHttpMessageHandler(request =>
            calls++ == 0
                ? HttpResponses.Json("{}", HttpStatusCode.TooManyRequests, retryAfter: 60)
                : RespondByPath(request));
        using var client = new HttpClient(handler);
        QWeatherProvider provider = CreateProvider(client);

        WeatherFetchResult limited = await provider.FetchAsync(new WeatherLocation("深圳", 22.5, 114.0), TestRuntime.Token);

        Assert.Equal(WeatherFailureKind.RateLimited, limited.FailureKind);
        Assert.Equal(_clock.Now.AddSeconds(60), provider.PausedUntil);

        _clock.Advance(TimeSpan.FromSeconds(59));
        Assert.True(provider.IsPaused);

        _clock.Advance(TimeSpan.FromSeconds(2));
        Assert.False(provider.IsPaused);

        WeatherFetchResult recovered = await provider.FetchAsync(new WeatherLocation("深圳", 22.5, 114.0), TestRuntime.Token);

        Assert.True(recovered.Succeeded);
    }

    [Fact]
    public async Task Fetch_WhenMonthlyQuotaExhausted_ReturnsQuotaExceededWithoutRequest()
    {
        var handler = new RecordingHttpMessageHandler(RespondByPath);
        using var client = new HttpClient(handler);
        var tracker = new MonthlyQuotaTracker(_quotaPath, 1, _clock.Read);
        Assert.True(tracker.TryConsume());
        QWeatherProvider provider = CreateProvider(client, tracker);

        WeatherFetchResult result = await provider.FetchAsync(new WeatherLocation("深圳", 22.5, 114.0), TestRuntime.Token);

        Assert.Equal(WeatherFailureKind.QuotaExceeded, result.FailureKind);
        Assert.Contains("上限", result.ErrorMessage!, StringComparison.Ordinal);
        Assert.Equal(0, handler.CallCount);
        Assert.Equal(new DateTimeOffset(2027, 1, 1, 0, 0, 0, _clock.Now.Offset), provider.PausedUntil);
    }

    [Fact]
    public async Task Fetch_WhenBusinessCodeIs402_PausesUntilNextMonth()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json("""{ "code": "402" }"""));
        using var client = new HttpClient(handler);
        QWeatherProvider provider = CreateProvider(client);

        WeatherFetchResult result = await provider.FetchAsync(new WeatherLocation("深圳", 22.5, 114.0), TestRuntime.Token);

        Assert.Equal(WeatherFailureKind.QuotaExceeded, result.FailureKind);
        Assert.Equal(new DateTimeOffset(2027, 1, 1, 0, 0, 0, _clock.Now.Offset), provider.PausedUntil);
    }

    [Fact]
    public async Task Fetch_WhenForecastRequestFails_ReturnsFailure()
    {
        var handler = new RecordingHttpMessageHandler(request =>
            request.Uri.AbsolutePath.EndsWith("/now", StringComparison.Ordinal)
                ? HttpResponses.Json(NowPayload)
                : HttpResponses.Json("{}", HttpStatusCode.InternalServerError));
        using var client = new HttpClient(handler);
        QWeatherProvider provider = CreateProvider(client);

        WeatherFetchResult result = await provider.FetchAsync(new WeatherLocation("深圳", 22.5, 114.0), TestRuntime.Token);

        Assert.False(result.Succeeded);
        Assert.Equal(WeatherFailureKind.Network, result.FailureKind);
        Assert.Null(result.Snapshot);
    }

    [Fact]
    public async Task Fetch_WhenBodyIsMalformed_ReturnsInvalidResponse()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json("{\"code\": \"200\", \"now\": "));
        using var client = new HttpClient(handler);
        QWeatherProvider provider = CreateProvider(client);

        WeatherFetchResult result = await provider.FetchAsync(new WeatherLocation("深圳", 22.5, 114.0), TestRuntime.Token);

        Assert.Equal(WeatherFailureKind.InvalidResponse, result.FailureKind);
    }

    [Fact]
    public async Task Fetch_WhenTemperatureMissing_ReturnsInvalidResponse()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json("""{ "code": "200", "now": { "text": "阴" } }"""));
        using var client = new HttpClient(handler);
        QWeatherProvider provider = CreateProvider(client);

        WeatherFetchResult result = await provider.FetchAsync(new WeatherLocation("深圳", 22.5, 114.0), TestRuntime.Token);

        Assert.Equal(WeatherFailureKind.InvalidResponse, result.FailureKind);
    }

    [Fact]
    public void Constructor_RejectsNonOfficialHost()
    {
        using var client = new HttpClient(new RecordingHttpMessageHandler(RespondByPath));

        Assert.Throws<ArgumentException>(
            () => new QWeatherProvider(client, _secrets, CreateTracker(), "abc.example.com", _clock.Read));
        Assert.Throws<ArgumentException>(
            () => new QWeatherProvider(client, _secrets, CreateTracker(), "https://abc.qweatherapi.com/v7", _clock.Read));
    }

    [Fact]
    public void Constructor_NormalizesHostWithHttpsPrefix()
    {
        using var client = new HttpClient(new RecordingHttpMessageHandler(RespondByPath));

        var provider = new QWeatherProvider(
            client,
            _secrets,
            CreateTracker(),
            "  HTTPS://ABC123.QWeatherAPI.com  ",
            _clock.Read);

        Assert.Equal(WeatherProviderKind.QWeather, provider.Kind);
        Assert.False(provider.IsPaused);
    }

    /// <summary>按路径返回实况或逐日预报。</summary>
    private static HttpResponseMessage RespondByPath(RecordedRequest request)
        => request.Uri.AbsolutePath.EndsWith("/v7/weather/now", StringComparison.Ordinal)
            ? HttpResponses.Json(NowPayload)
            : HttpResponses.Json(DailyPayload);

    private MonthlyQuotaTracker CreateTracker(int limit = MonthlyQuotaTracker.DefaultMonthlyLimit)
        => new(_quotaPath, limit, _clock.Read);

    private QWeatherProvider CreateProvider(HttpClient client, MonthlyQuotaTracker? tracker = null)
    {
        _secrets.WriteString(SecretSlots.QWeatherKey, ApiKey);
        return new QWeatherProvider(client, _secrets, tracker ?? CreateTracker(), Host, _clock.Read);
    }
}
