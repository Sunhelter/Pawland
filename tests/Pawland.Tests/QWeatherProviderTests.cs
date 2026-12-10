using System.Net;
using Pawland.Core.Capsules;
using Pawland.Core.Security;
using Pawland.Core.Settings;
using Pawland.Core.Weather;

namespace Pawland.Tests;

/// <summary>
/// 和风天气提供者的离线测试：解析、鉴权头、熔断与错误码（ADR-0007）。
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
    private readonly FakeClock _clock = new();
    private readonly InMemorySecretStore _secrets = new();

    public QWeatherProviderTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "PawlandTests", Guid.NewGuid().ToString("N"));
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
        Assert.Equal(70.0, snapshot.RelativeHumidityPercent!.Value, 6);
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
    public async Task Fetch_PassesLocaleLanguageToLiveAndForecastRequests()
    {
        var handler = new RecordingHttpMessageHandler(RespondByPath);
        using var client = new HttpClient(handler);
        _secrets.WriteString(SecretSlots.QWeatherKey, ApiKey);
        var provider = new QWeatherProvider(
            client,
            _secrets,
            Host,
            _clock.Read,
            new StubLocaleProvider { QWeatherLanguage = "en" });

        await provider.FetchAsync(new WeatherLocation("深圳", 22.5455, 114.0683), TestRuntime.Token);

        // 实况与逐日预报都要带上系统显示语言映射后的 lang 参数。
        Assert.Equal(2, handler.CallCount);
        Assert.All(
            handler.Requests,
            request => Assert.Contains("lang=en", request.Uri.Query, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Fetch_WithoutLocale_UsesChineseLanguage()
    {
        var handler = new RecordingHttpMessageHandler(RespondByPath);
        using var client = new HttpClient(handler);
        QWeatherProvider provider = CreateProvider(client);

        await provider.FetchAsync(new WeatherLocation("深圳", 22.5455, 114.0683), TestRuntime.Token);

        Assert.All(
            handler.Requests,
            request => Assert.Contains("lang=zh", request.Uri.Query, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Fetch_UsesOfficialLocationIdWhenAvailable()
    {
        var handler = new RecordingHttpMessageHandler(RespondByPath);
        using var client = new HttpClient(handler);
        QWeatherProvider provider = CreateProvider(client);
        var location = new WeatherLocation(
            "西湖区",
            30.25961,
            120.13031,
            "Asia/Shanghai",
            WeatherProviderKind.QWeather,
            "101210106");

        WeatherFetchResult result = await provider.FetchAsync(location, TestRuntime.Token);

        Assert.True(result.Succeeded);
        Assert.Equal(2, handler.CallCount);
        Assert.All(
            handler.Requests,
            request => Assert.Contains("location=101210106", request.Uri.Query, StringComparison.Ordinal));
        Assert.All(
            handler.Requests,
            request => Assert.DoesNotContain("30.26", request.Uri.Query, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Fetch_FallsBackToCoordinatesWhenLocationIdIsMissing()
    {
        var handler = new RecordingHttpMessageHandler(RespondByPath);
        using var client = new HttpClient(handler);
        QWeatherProvider provider = CreateProvider(client);
        var location = new WeatherLocation(
            "西湖区",
            30.25961,
            120.13031,
            "Asia/Shanghai",
            WeatherProviderKind.QWeather,
            "   ");

        await provider.FetchAsync(location, TestRuntime.Token);

        Assert.All(
            handler.Requests,
            request => Assert.Contains("location=120.13,30.26", request.Uri.Query, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Fetch_UsesAlphanumericLocationIdForOverseasPlace()
    {
        var handler = new RecordingHttpMessageHandler(RespondByPath);
        using var client = new HttpClient(handler);
        QWeatherProvider provider = CreateProvider(client);
        var location = new WeatherLocation(
            "东京",
            35.6895,
            139.6917,
            "Asia/Tokyo",
            WeatherProviderKind.QWeather,
            "1012AB34");

        await provider.FetchAsync(location, TestRuntime.Token);

        // 海外城市与 POI 的官方 LocationID 允许含字母，不能按纯数字拦截。
        Assert.All(
            handler.Requests,
            request => Assert.Contains("location=1012AB34", request.Uri.Query, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("浙江省")]
    [InlineData("ABCDEFG")]
    [InlineData("1012AB34-1")]
    [InlineData("12")]
    public async Task Fetch_WhenLocationIdIsMalformed_UsesCoordinates(string remark)
    {
        var handler = new RecordingHttpMessageHandler(RespondByPath);
        using var client = new HttpClient(handler);
        QWeatherProvider provider = CreateProvider(client);
        var location = new WeatherLocation(
            "西湖区",
            30.25961,
            120.13031,
            "Asia/Shanghai",
            WeatherProviderKind.QWeather,
            remark);

        await provider.FetchAsync(location, TestRuntime.Token);

        // 中文地名、纯字母、含符号与过短的备注都不当作官方 ID，退回经纬度。
        Assert.All(
            handler.Requests,
            request => Assert.Contains("location=120.13,30.26", request.Uri.Query, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Fetch_DailyForecastCacheKeyDistinguishesLocationId()
    {
        var handler = new RecordingHttpMessageHandler(RespondByPath);
        using var client = new HttpClient(handler);
        QWeatherProvider provider = CreateProvider(client);
        var first = new WeatherLocation("西湖区", 30.26, 120.13, "Asia/Shanghai", WeatherProviderKind.QWeather, "101210106");
        var second = new WeatherLocation("上城区", 30.24, 120.17, "Asia/Shanghai", WeatherProviderKind.QWeather, "101210102");

        await provider.FetchAsync(first, TestRuntime.Token);
        Assert.Equal(2, handler.CallCount);

        // 换到另一个地点时缓存键不同，逐日预报必须重新请求，不能复用上一个地点的结果。
        await provider.FetchAsync(second, TestRuntime.Token);
        Assert.Equal(4, handler.CallCount);

        // 再回到第一个地点时同样已不是当前缓存键，仍需一次逐日预报请求。
        await provider.FetchAsync(first, TestRuntime.Token);
        Assert.Equal(6, handler.CallCount);
    }

    [Fact]
    public async Task Fetch_ReusesDailyForecastWithinSameDay()
    {
        var handler = new RecordingHttpMessageHandler(RespondByPath);
        using var client = new HttpClient(handler);
        QWeatherProvider provider = CreateProvider(client);
        var location = new WeatherLocation("深圳", 22.5455, 114.0683);

        await provider.FetchAsync(location, TestRuntime.Token);
        Assert.Equal(2, handler.CallCount);

        // 同一天同一地点再刷新时，逐日预报直接复用，只发实况一次请求。
        await provider.FetchAsync(location, TestRuntime.Token);

        Assert.Equal(3, handler.CallCount);
    }

    [Fact]
    public async Task Fetch_WhenKeyMissing_ReturnsMissingCredentialWithoutRequest()
    {
        var handler = new RecordingHttpMessageHandler(RespondByPath);
        using var client = new HttpClient(handler);
        QWeatherProvider provider = new(client, _secrets, Host, _clock.Read);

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
    public async Task Fetch_WhenForbiddenWithNoCredit_PausesUntilNextMonth()
    {
        const string body =
            """{ "error": { "status": 403, "type": "https://dev.qweather.com/docs/resource/error-code/#no-credit" } }""";
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(body, HttpStatusCode.Forbidden));
        using var client = new HttpClient(handler);
        QWeatherProvider provider = CreateProvider(client);

        WeatherFetchResult result = await provider.FetchAsync(new WeatherLocation("深圳", 22.5, 114.0), TestRuntime.Token);

        Assert.Equal(WeatherFailureKind.QuotaExceeded, result.FailureKind);
        Assert.Equal(new DateTimeOffset(2027, 1, 1, 0, 0, 0, _clock.Now.Offset), provider.PausedUntil);
    }

    [Fact]
    public async Task Fetch_WhenForecastRequestFails_KeepsLiveData()
    {
        var handler = new RecordingHttpMessageHandler(request =>
            request.Uri.AbsolutePath.EndsWith("/now", StringComparison.Ordinal)
                ? HttpResponses.Json(NowPayload)
                : HttpResponses.Json("{}", HttpStatusCode.InternalServerError));
        using var client = new HttpClient(handler);
        QWeatherProvider provider = CreateProvider(client);

        WeatherFetchResult result = await provider.FetchAsync(new WeatherLocation("深圳", 22.5, 114.0), TestRuntime.Token);

        // 预报偶发失败不该把已拿到的实况一起丢掉，缺的高低温留空即可。
        Assert.True(result.Succeeded);
        Assert.Equal(19.0, result.Snapshot!.TemperatureCelsius!.Value, 6);
        Assert.Null(result.Snapshot.TodayHighCelsius);
        Assert.Null(result.Snapshot.TodayLowCelsius);
    }

    [Fact]
    public async Task Fetch_WhenForecastRequestIsRejected_ReturnsFailureAndPauses()
    {
        var handler = new RecordingHttpMessageHandler(request =>
            request.Uri.AbsolutePath.EndsWith("/now", StringComparison.Ordinal)
                ? HttpResponses.Json(NowPayload)
                : HttpResponses.Json("{}", HttpStatusCode.Unauthorized));
        using var client = new HttpClient(handler);
        QWeatherProvider provider = CreateProvider(client);

        WeatherFetchResult result = await provider.FetchAsync(new WeatherLocation("深圳", 22.5, 114.0), TestRuntime.Token);

        // 鉴权失败不是「少个高低温」的问题，必须按失败上报并熔断。
        Assert.Equal(WeatherFailureKind.Unauthorized, result.FailureKind);
        Assert.True(provider.IsPaused);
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

    [Theory]
    [InlineData(100, WeatherCondition.Clear)]
    [InlineData(104, WeatherCondition.Cloudy)]
    [InlineData(306, WeatherCondition.Rain)]
    [InlineData(302, WeatherCondition.Thunderstorm)]
    [InlineData(309, WeatherCondition.Drizzle)]
    [InlineData(400, WeatherCondition.Snow)]
    [InlineData(501, WeatherCondition.Fog)]
    [InlineData(507, WeatherCondition.Windy)]
    [InlineData(999, WeatherCondition.Unknown)]
    public async Task Fetch_MapsQWeatherIconToCondition(int icon, WeatherCondition expected)
    {
        var handler = new RecordingHttpMessageHandler(request =>
            request.Uri.AbsolutePath.EndsWith("/now", StringComparison.Ordinal)
                ? HttpResponses.Json(NowPayloadWithIcon(icon))
                : HttpResponses.Json(DailyPayload));
        using var client = new HttpClient(handler);
        QWeatherProvider provider = CreateProvider(client);

        WeatherFetchResult result = await provider.FetchAsync(new WeatherLocation("深圳", 22.5, 114.0), TestRuntime.Token);

        Assert.True(result.Succeeded);
        Assert.Equal(expected, result.Snapshot!.Condition);
        Assert.Equal(WeatherConditionText.ToDisplayText(expected), result.Snapshot.ConditionText);
    }

    [Fact]
    public async Task Fetch_WhenRetryAfterIsZero_UsesDefaultPause()
    {
        // Retry-After: 0 会让熔断立刻失效，必须退回默认冷却时长。
        var handler = new RecordingHttpMessageHandler(
            _ => HttpResponses.Json("{}", HttpStatusCode.TooManyRequests, retryAfter: 0));
        using var client = new HttpClient(handler);
        QWeatherProvider provider = CreateProvider(client);

        await provider.FetchAsync(new WeatherLocation("深圳", 22.5, 114.0), TestRuntime.Token);

        Assert.Equal(_clock.Now + QWeatherProvider.DefaultRateLimitPause, provider.PausedUntil);
    }

    [Fact]
    public async Task Fetch_WhenRetryAfterIsHttpDate_UsesThatMoment()
    {
        DateTimeOffset resume = _clock.Now.AddMinutes(5);
        var handler = new RecordingHttpMessageHandler(
            _ => HttpResponses.Json("{}", HttpStatusCode.TooManyRequests, retryAfterDate: resume));
        using var client = new HttpClient(handler);
        QWeatherProvider provider = CreateProvider(client);

        await provider.FetchAsync(new WeatherLocation("深圳", 22.5, 114.0), TestRuntime.Token);

        Assert.Equal(resume, provider.PausedUntil);
    }

    [Fact]
    public void Constructor_RejectsNonOfficialHost()
    {
        using var client = new HttpClient(new RecordingHttpMessageHandler(RespondByPath));

        Assert.Throws<ArgumentException>(
            () => new QWeatherProvider(client, _secrets, "abc.example.com", _clock.Read));
        Assert.Throws<ArgumentException>(
            () => new QWeatherProvider(client, _secrets, "https://abc.qweatherapi.com/v7", _clock.Read));
    }

    [Fact]
    public void Constructor_NormalizesHostWithHttpsPrefix()
    {
        using var client = new HttpClient(new RecordingHttpMessageHandler(RespondByPath));

        var provider = new QWeatherProvider(
            client,
            _secrets,
            "  HTTPS://ABC123.QWeatherAPI.com  ",
            _clock.Read);

        Assert.Equal(WeatherProviderKind.QWeather, provider.Kind);
        Assert.False(provider.IsPaused);
    }

    [Fact]
    public async Task FetchAsync_WhenSecretReadThrows_ReturnsMissingCredentialWithoutThrowing()
    {
        using var client = new HttpClient(new RecordingHttpMessageHandler(_ => HttpResponses.Json(NowPayload)));
        var location = new WeatherLocation("北京", 39.9042, 116.4074);

        foreach (Exception ex in new Exception[]
        {
            new IOException("凭据文件不可读。"),
            new InvalidOperationException("凭据解密失败。"),
        })
        {
            var provider = new QWeatherProvider(
                client,
                new ThrowingReadSecretStore(ex),
                Host,
                _clock.Read);

            WeatherFetchResult result = await provider.FetchAsync(location, TestRuntime.Token);

            Assert.False(result.Succeeded);
            Assert.Equal(WeatherFailureKind.MissingCredential, result.FailureKind);
            Assert.Contains("读取和风天气 API Key 失败", result.ErrorMessage!, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task FetchAsync_WhenPausedUntilUsesOtherOffset_FormatsMessageInLocalTime()
    {
        DateTimeOffset resumeAt = new(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);
        _clock.Now = resumeAt.AddHours(-1);

        using var client = new HttpClient(new RecordingHttpMessageHandler(_ =>
            HttpResponses.Json("{}", HttpStatusCode.TooManyRequests, retryAfterDate: resumeAt)));
        QWeatherProvider provider = CreateProvider(client);
        var location = new WeatherLocation("北京", 39.9042, 116.4074);

        WeatherFetchResult rateLimited = await provider.FetchAsync(location, TestRuntime.Token);
        Assert.False(rateLimited.Succeeded);
        Assert.Equal(WeatherFailureKind.RateLimited, rateLimited.FailureKind);

        WeatherFetchResult paused = await provider.FetchAsync(location, TestRuntime.Token);
        Assert.False(paused.Succeeded);
        Assert.Equal(WeatherFailureKind.Paused, paused.FailureKind);
        Assert.Contains(
            resumeAt.ToLocalTime().ToString("MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture),
            paused.ErrorMessage!,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task FetchAsync_WhenApiCodeContainsControlCharsOrIsTooLong_SanitizesMessage()
    {
        using var client = new HttpClient(new RecordingHttpMessageHandler(_ =>
            HttpResponses.Json("""{ "code": "500\r\n12345678901234567890" }""")));
        QWeatherProvider provider = CreateProvider(client);
        var location = new WeatherLocation("北京", 39.9042, 116.4074);

        WeatherFetchResult result = await provider.FetchAsync(location, TestRuntime.Token);

        Assert.False(result.Succeeded);
        Assert.Equal(WeatherFailureKind.InvalidResponse, result.FailureKind);
        Assert.DoesNotContain("\r", result.ErrorMessage!, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", result.ErrorMessage!, StringComparison.Ordinal);
        Assert.Contains("5001234567890123", result.ErrorMessage!, StringComparison.Ordinal);
        Assert.DoesNotContain("50012345678901234", result.ErrorMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Fetch_WhenHumidityIsMissing_LeavesNull()
    {
        const string payload = """{ "code": "200", "now": { "temp": "19", "icon": "100", "text": "晴" } }""";
        using var client = new HttpClient(new RecordingHttpMessageHandler(_ => HttpResponses.Json(payload)));
        QWeatherProvider provider = CreateProvider(client);

        WeatherFetchResult result = await provider.FetchAsync(
            new WeatherLocation("北京", 39.9042, 116.4074),
            TestRuntime.Token);

        Assert.True(result.Succeeded);
        Assert.Null(result.Snapshot!.RelativeHumidityPercent);
    }

    [Theory]
    [InlineData("120", 100.0)]
    [InlineData("-5", 0.0)]
    public async Task Fetch_ClampsHumidityIntoPercentRange(string humidity, double expected)
    {
        string payload = $$"""
            { "code": "200", "now": { "temp": "19", "icon": "100", "text": "晴", "humidity": "{{humidity}}" } }
            """;
        using var client = new HttpClient(new RecordingHttpMessageHandler(_ => HttpResponses.Json(payload)));
        QWeatherProvider provider = CreateProvider(client);

        WeatherFetchResult result = await provider.FetchAsync(
            new WeatherLocation("北京", 39.9042, 116.4074),
            TestRuntime.Token);

        Assert.True(result.Succeeded);
        Assert.Equal(expected, result.Snapshot!.RelativeHumidityPercent!.Value, 6);
    }

    [Fact]
    public async Task Fetch_WhenHumidityIsNotFinite_LeavesNull()
    {
        const string payload =
            """{ "code": "200", "now": { "temp": "19", "icon": "100", "text": "晴", "humidity": "NaN" } }""";
        using var client = new HttpClient(new RecordingHttpMessageHandler(_ => HttpResponses.Json(payload)));
        QWeatherProvider provider = CreateProvider(client);

        WeatherFetchResult result = await provider.FetchAsync(
            new WeatherLocation("北京", 39.9042, 116.4074),
            TestRuntime.Token);

        Assert.True(result.Succeeded);
        Assert.Null(result.Snapshot!.RelativeHumidityPercent);
    }

    /// <summary>按路径返回实况或逐日预报。</summary>
    private static HttpResponseMessage RespondByPath(RecordedRequest request)
        => request.Uri.AbsolutePath.EndsWith("/v7/weather/now", StringComparison.Ordinal)
            ? HttpResponses.Json(NowPayload)
            : HttpResponses.Json(DailyPayload);

    /// <summary>构造只关心图标码的实况响应。</summary>
    private static string NowPayloadWithIcon(int icon) => $$"""
        { "code": "200", "now": { "temp": "19", "icon": "{{icon}}", "text": "" } }
        """;

    private QWeatherProvider CreateProvider(HttpClient client)
    {
        _secrets.WriteString(SecretSlots.QWeatherKey, ApiKey);
        return new QWeatherProvider(client, _secrets, Host, _clock.Read);
    }

    /// <summary>读取凭据时固定抛出指定异常的存储桩。</summary>
    private sealed class ThrowingReadSecretStore(Exception toThrow) : ISecretStore
    {
        public byte[]? Read(string slot) => throw toThrow;

        public void Write(string slot, byte[] value) { }

        public bool Delete(string slot) => false;
    }
}
