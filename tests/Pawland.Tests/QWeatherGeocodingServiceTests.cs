using System.Net;
using Pawland.Core.Location;
using Pawland.Core.Security;
using Pawland.Core.Settings;
using Pawland.Core.Weather;

namespace Pawland.Tests;

/// <summary>
/// 和风天气位置转换的离线测试：<c>/geo/v2/city/lookup</c> 请求特征、<c>adm</c> 消歧、
/// 官方 <c>LocationID</c> 提取与各类失败降级，全部由自定义 <see cref="HttpMessageHandler"/> 拦截。
/// </summary>
public sealed class QWeatherGeocodingServiceTests : IDisposable
{
    private const string Host = "abc123.qweatherapi.com";
    private const string ApiKey = "geo-key-123";

    private const string WestLakePayload =
        """
        {
          "code": "200",
          "location": [
            {
              "name": "西湖区",
              "id": "101210106",
              "lat": "30.25961",
              "lon": "120.13031",
              "adm2": "杭州市",
              "adm1": "浙江省",
              "country": "中国",
              "tz": "Asia/Shanghai",
              "type": "district"
            }
          ]
        }
        """;

    private const string ChaoyangPayload =
        """
        {
          "code": "200",
          "location": [
            { "name": "朝阳区", "id": "101060401", "lat": "43.833", "lon": "125.288", "adm2": "长春市", "adm1": "吉林省", "tz": "Asia/Shanghai" },
            { "name": "朝阳区", "id": "101010300", "lat": "39.921", "lon": "116.443", "adm2": "北京市", "adm1": "北京市", "tz": "Asia/Shanghai" }
          ]
        }
        """;

    private const string HangzhouCityPayload =
        """
        {
          "code": "200",
          "location": [
            { "name": "杭州", "id": "101210101", "lat": "30.27410", "lon": "120.15510", "adm2": "杭州", "adm1": "浙江省", "tz": "Asia/Shanghai" }
          ]
        }
        """;

    private const string HongKongPayload =
        """
        {
          "code": "200",
          "location": [
            { "name": "香港特别行政区", "id": "101320101", "lat": "22.3193", "lon": "114.1694", "adm2": "香港特别行政区", "adm1": "香港特别行政区", "tz": "Asia/Hong_Kong" }
          ]
        }
        """;

    private static readonly AdministrativeRegion WestLake = CreateRegion("330106", "浙江省", "杭州市", "西湖区");

    private static readonly AdministrativeRegion Chaoyang = CreateRegion("110105", "北京市", string.Empty, "朝阳区");

    private readonly string _directory;
    private readonly string _quotaPath;
    private readonly FakeClock _clock = new();
    private readonly InMemorySecretStore _secrets = new();
    private readonly List<HttpClient> _clients = [];

    public QWeatherGeocodingServiceTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "PawlandTests", Guid.NewGuid().ToString("N"));
        _quotaPath = Path.Combine(_directory, "qweather-quota.json");
    }

    public void Dispose()
    {
        foreach (HttpClient client in _clients)
        {
            client.Dispose();
        }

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
    public void Kind_IsQWeather()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(WestLakePayload));

        Assert.Equal(WeatherProviderKind.QWeather, CreateService(handler).Kind);
    }

    [Fact]
    public async Task ResolveAsync_SendsDistrictNameAndAdmWithKeyInHeader()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(WestLakePayload));
        QWeatherGeocodingService service = CreateService(handler);

        WeatherLocation? location = await service.ResolveAsync(WestLake, TestRuntime.Token);

        WeatherLocation resolved = Assert.IsType<WeatherLocation>(location);
        Assert.Equal("西湖区", resolved.Name);
        Assert.Equal(30.25961, resolved.Latitude, 6);
        Assert.Equal(120.13031, resolved.Longitude, 6);
        Assert.Equal("Asia/Shanghai", resolved.TimeZone);
        Assert.Equal(WeatherProviderKind.QWeather, resolved.Provider);
        Assert.Equal("101210106", resolved.ProviderRemark);

        RecordedRequest request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal($"https://{Host}{QWeatherGeocodingService.LookupPath}", request.Uri.GetLeftPart(UriPartial.Path));

        string query = Uri.UnescapeDataString(request.Uri.Query);
        Assert.Contains("location=西湖区", query, StringComparison.Ordinal);
        Assert.Contains("adm=浙江省", query, StringComparison.Ordinal);
        Assert.Contains("lang=zh", query, StringComparison.Ordinal);

        // Key 只出现在请求头，不进入 URL，避免被日志或代理记录。
        Assert.Equal(ApiKey, request.Header(QWeatherGeocodingService.ApiKeyHeaderName));
        Assert.DoesNotContain(ApiKey, request.Uri.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ResolveAsync_PrefersCandidateMatchingProvince()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(ChaoyangPayload));
        QWeatherGeocodingService service = CreateService(handler);

        WeatherLocation? location = await service.ResolveAsync(Chaoyang, TestRuntime.Token);

        WeatherLocation resolved = Assert.IsType<WeatherLocation>(location);
        Assert.Equal("101010300", resolved.ProviderRemark);
        Assert.Equal(39.921, resolved.Latitude, 6);
    }

    [Fact]
    public async Task ResolveAsync_WhenOnlyOtherProvinceCandidatesRemain_ReturnsNull()
    {
        // 去掉 adm 重查后只剩其他省份的同名区县：不能把它的 LocationID 写进当前区划的缓存槽。
        const string body =
            """
            {
              "code": "200",
              "location": [
                { "name": "西湖区", "id": "101240101", "lat": "28.68", "lon": "115.85", "adm2": "南昌市", "adm1": "江西省", "tz": "Asia/Shanghai" }
              ]
            }
            """;
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(body));
        QWeatherGeocodingService service = CreateService(handler);

        Assert.Null(await service.ResolveAsync(WestLake, TestRuntime.Token));
    }

    [Fact]
    public async Task ResolveAsync_WhenDistrictHasNoSameProvinceEntry_FallsBackToCity()
    {
        var handler = new RecordingHttpMessageHandler(request =>
            Uri.UnescapeDataString(request.Uri.Query).Contains("location=西湖区", StringComparison.Ordinal)
                ? HttpResponses.Json("""{ "code": "200", "location": [] }""")
                : HttpResponses.Json(HangzhouCityPayload));
        QWeatherGeocodingService service = CreateService(handler);

        WeatherLocation? location = await service.ResolveAsync(WestLake, TestRuntime.Token);

        WeatherLocation resolved = Assert.IsType<WeatherLocation>(location);
        Assert.Equal("西湖区", resolved.Name);
        Assert.Equal("101210101", resolved.ProviderRemark);
        Assert.Equal(3, handler.CallCount);

        string lastQuery = Uri.UnescapeDataString(handler.Requests[2].Uri.Query);
        Assert.Contains("location=杭州市", lastQuery, StringComparison.Ordinal);
        Assert.Contains("adm=浙江省", lastQuery, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ResolveAsync_WhenProvinceEqualsName_SkipsAdm()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(HongKongPayload));
        QWeatherGeocodingService service = CreateService(handler);
        var region = Assert.IsType<AdministrativeRegion>(
            AdministrativeRegion.TryCreate("810000", "香港特别行政区", string.Empty, string.Empty));

        WeatherLocation? location = await service.ResolveAsync(region, TestRuntime.Token);

        Assert.NotNull(location);
        RecordedRequest request = Assert.Single(handler.Requests);
        Assert.DoesNotContain("adm=", request.Uri.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ResolveAsync_WhenAdmMisses_RetriesWithoutAdm()
    {
        var handler = new RecordingHttpMessageHandler(request =>
            request.Uri.Query.Contains("adm=", StringComparison.Ordinal)
                ? HttpResponses.Json("""{ "code": "200", "location": [] }""")
                : HttpResponses.Json(WestLakePayload));
        QWeatherGeocodingService service = CreateService(handler);

        WeatherLocation? location = await service.ResolveAsync(WestLake, TestRuntime.Token);

        Assert.NotNull(location);
        Assert.Equal(2, handler.CallCount);
        Assert.Contains("adm=", handler.Requests[0].Uri.Query, StringComparison.Ordinal);
        Assert.DoesNotContain("adm=", handler.Requests[1].Uri.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ResolveAsync_WhenBusinessCodeIs404_RetriesWithoutAdm()
    {
        var handler = new RecordingHttpMessageHandler(request =>
            request.Uri.Query.Contains("adm=", StringComparison.Ordinal)
                ? HttpResponses.Json("""{ "code": "404" }""")
                : HttpResponses.Json(WestLakePayload));
        QWeatherGeocodingService service = CreateService(handler);

        Assert.NotNull(await service.ResolveAsync(WestLake, TestRuntime.Token));
        Assert.Equal(2, handler.CallCount);
    }

    [Fact]
    public async Task ResolveAsync_WhenFirstQueryIsRejected_DoesNotRetryOrConsumeQuotaAgain()
    {
        var handler = new RecordingHttpMessageHandler(request =>
            request.Uri.Query.Contains("adm=", StringComparison.Ordinal)
                ? HttpResponses.Json("{}", HttpStatusCode.Unauthorized)
                : HttpResponses.Json(WestLakePayload));
        MonthlyQuotaTracker tracker = CreateTracker();
        var service = new QWeatherGeocodingService(CreateClient(handler), _secrets, tracker, Host);
        _secrets.WriteString(SecretSlots.QWeatherKey, ApiKey);

        WeatherLocation? location = await service.ResolveAsync(WestLake, TestRuntime.Token);

        // 鉴权失败不是「没有匹配」，重查只会再消耗一次配额并拉长等待。
        Assert.Null(location);
        Assert.Equal(1, handler.CallCount);
        Assert.Equal(1, tracker.ReadState().Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task ResolveAsync_WhenRequestIsRejected_ReturnsNull(HttpStatusCode status)
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json("{}", status));
        QWeatherGeocodingService service = CreateService(handler);

        Assert.Null(await service.ResolveAsync(WestLake, TestRuntime.Token));
        Assert.Equal(1, handler.CallCount);
    }

    [Theory]
    [InlineData("401")]
    [InlineData("403")]
    [InlineData("429")]
    public async Task ResolveAsync_WhenBusinessCodeIsNotSuccess_ReturnsNull(string code)
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json($$"""{ "code": "{{code}}" }"""));
        QWeatherGeocodingService service = CreateService(handler);

        Assert.Null(await service.ResolveAsync(WestLake, TestRuntime.Token));
    }

    [Fact]
    public async Task ResolveAsync_WhenKeyMissing_ReturnsNullWithoutRequest()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(WestLakePayload));
        var service = new QWeatherGeocodingService(CreateClient(handler), _secrets, CreateTracker(), Host);

        Assert.Null(await service.ResolveAsync(WestLake, TestRuntime.Token));
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task ResolveAsync_WhenQuotaExhausted_ReturnsNullWithoutRequest()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(WestLakePayload));
        MonthlyQuotaTracker tracker = CreateTracker(limit: 1);
        Assert.True(tracker.TryConsume());
        var service = new QWeatherGeocodingService(CreateClient(handler), _secrets, tracker, Host);
        _secrets.WriteString(SecretSlots.QWeatherKey, ApiKey);

        Assert.Null(await service.ResolveAsync(WestLake, TestRuntime.Token));
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task ResolveAsync_WhenBodyIsMalformed_ReturnsNull()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json("""{ "code": "200", "location": ["""));
        QWeatherGeocodingService service = CreateService(handler);

        Assert.Null(await service.ResolveAsync(WestLake, TestRuntime.Token));
    }

    [Fact]
    public async Task ResolveAsync_SkipsCandidatesWithInvalidCoordinates()
    {
        const string body =
            """
            {
              "code": "200",
              "location": [
                { "name": "越界", "id": "1", "lat": "120.0", "lon": "200.0", "adm1": "浙江省" },
                { "name": "西湖区", "id": "101210106", "lat": "30.25961", "lon": "120.13031", "adm1": "浙江省" }
              ]
            }
            """;
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(body));
        QWeatherGeocodingService service = CreateService(handler);

        WeatherLocation? location = await service.ResolveAsync(WestLake, TestRuntime.Token);

        Assert.Equal("101210106", Assert.IsType<WeatherLocation>(location).ProviderRemark);
    }

    [Fact]
    public async Task ResolveAsync_WhenLocationIdIsMissing_StillReturnsCoordinates()
    {
        const string body =
            """
            {
              "code": "200",
              "location": [
                { "name": "西湖区", "lat": "30.25961", "lon": "120.13031", "adm1": "浙江省", "tz": "Asia/Shanghai" }
              ]
            }
            """;
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(body));
        QWeatherGeocodingService service = CreateService(handler);

        WeatherLocation? location = await service.ResolveAsync(WestLake, TestRuntime.Token);

        WeatherLocation resolved = Assert.IsType<WeatherLocation>(location);
        Assert.Equal(string.Empty, resolved.ProviderRemark);
        Assert.Equal("西湖区", resolved.Name);
    }

    [Fact]
    public async Task ResolveAsync_WhenRegionIsInvalid_ReturnsNullWithoutRequest()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(WestLakePayload));
        QWeatherGeocodingService service = CreateService(handler);

        Assert.Null(await service.ResolveAsync(new AdministrativeRegion("bad", "浙江省", "杭州市", "西湖区"), TestRuntime.Token));
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task ResolveAsync_WhenNetworkThrows_ReturnsNull()
    {
        var handler = new ThrowingHandler(new HttpRequestException("dns"));
        QWeatherGeocodingService service = CreateService(handler);

        Assert.Null(await service.ResolveAsync(WestLake, TestRuntime.Token));
    }

    [Fact]
    public async Task ResolveAsync_Place_RequestsCoordinatesWithLanguageAndCountsQuota()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(WestLakePayload));
        MonthlyQuotaTracker tracker = CreateTracker();
        var locale = new StubLocaleProvider { QWeatherLanguage = "en" };
        var service = new QWeatherGeocodingService(CreateClient(handler), _secrets, tracker, Host, locale);
        _secrets.WriteString(SecretSlots.QWeatherKey, ApiKey);

        WeatherLocationResolution result = await service.ResolveAsync(WestLakePlace(), TestRuntime.Token);

        WeatherLocation location = Assert.IsType<WeatherLocation>(result.Location);
        Assert.False(result.IsFallback);
        Assert.Equal("西湖区", location.Name);
        Assert.Equal(WeatherProviderKind.QWeather, location.Provider);
        Assert.Equal("101210106", location.ProviderRemark);
        Assert.Equal("Asia/Shanghai", location.TimeZone);
        Assert.Equal(30.25961, location.Latitude, 6);

        RecordedRequest request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal($"https://{Host}{QWeatherGeocodingService.LookupPath}", request.Uri.GetLeftPart(UriPartial.Path));

        string query = Uri.UnescapeDataString(request.Uri.Query);
        Assert.Contains("location=120.13,30.26", query, StringComparison.Ordinal);
        Assert.Contains("lang=en", query, StringComparison.Ordinal);
        Assert.Contains("number=1", query, StringComparison.Ordinal);
        Assert.DoesNotContain("number=5", query, StringComparison.Ordinal);

        // Key 只出现在请求头，反查同样计入月度配额。
        Assert.Equal(ApiKey, request.Header(QWeatherGeocodingService.ApiKeyHeaderName));
        Assert.DoesNotContain(ApiKey, request.Uri.ToString(), StringComparison.Ordinal);
        Assert.Equal(1, tracker.ReadState().Count);
    }

    [Fact]
    public async Task ResolveAsync_Place_WithoutLocale_UsesChineseLanguage()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(WestLakePayload));
        QWeatherGeocodingService service = CreateService(handler);

        await service.ResolveAsync(WestLakePlace(), TestRuntime.Token);

        string query = Uri.UnescapeDataString(Assert.Single(handler.Requests).Uri.Query);
        Assert.Contains("lang=zh", query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ResolveAsync_Place_WhenBusinessCodeIs404_FallsBackToCoordinates()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json("""{ "code": "404" }"""));
        QWeatherGeocodingService service = CreateService(handler);
        LocationPlace place = WestLakePlace();

        WeatherLocationResolution result = await service.ResolveAsync(place, TestRuntime.Token);

        WeatherLocation location = Assert.IsType<WeatherLocation>(result.Location);
        Assert.True(result.IsFallback);
        Assert.Equal(string.Empty, location.ProviderRemark);
        Assert.Equal(place.Latitude, location.Latitude, 6);
        Assert.Equal(place.Longitude, location.Longitude, 6);
        Assert.Equal(place.TimeZone, location.TimeZone);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public async Task ResolveAsync_Place_WhenLocationArrayIsEmpty_FallsBackToCoordinates()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json("""{ "code": "200", "location": [] }"""));
        QWeatherGeocodingService service = CreateService(handler);

        WeatherLocationResolution result = await service.ResolveAsync(WestLakePlace(), TestRuntime.Token);

        Assert.True(result.IsFallback);
        Assert.Equal(string.Empty, Assert.IsType<WeatherLocation>(result.Location).ProviderRemark);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public async Task ResolveAsync_Place_KeepsAlphanumericLocationId()
    {
        const string body =
            """
            {
              "code": "200",
              "location": [
                { "name": "东京", "id": "1012AB34", "lat": "35.6895", "lon": "139.6917", "adm1": "东京都", "tz": "Asia/Tokyo" }
              ]
            }
            """;
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(body));
        QWeatherGeocodingService service = CreateService(handler);
        LocationPlace place = Assert.IsType<LocationPlace>(
            LocationPlace.TryCreateForOtherRegion("日本 东京都 东京", "东京", 35.6895, 139.6917, "Asia/Tokyo"));

        WeatherLocationResolution result = await service.ResolveAsync(place, TestRuntime.Token);

        // 海外城市的官方 LocationID 允许含字母，必须原样写入可被请求链路采纳的备注。
        WeatherLocation location = Assert.IsType<WeatherLocation>(result.Location);
        Assert.False(result.IsFallback);
        Assert.Equal("1012AB34", location.ProviderRemark);
    }

    [Theory]
    [InlineData("")]
    [InlineData("浙江省")]
    [InlineData("12")]
    public async Task ResolveAsync_Place_WhenLocationIdIsMalformed_FallsBackToCoordinates(string id)
    {
        string body = $$"""
            {
              "code": "200",
              "location": [
                { "name": "西湖区", "id": "{{id}}", "lat": "30.25961", "lon": "120.13031", "adm1": "浙江省", "tz": "Asia/Shanghai" }
              ]
            }
            """;
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(body));
        QWeatherGeocodingService service = CreateService(handler);

        WeatherLocationResolution result = await service.ResolveAsync(WestLakePlace(), TestRuntime.Token);

        // 不合法的 ID 等同于没有匹配，结果不缓存，下一次刷新仍会反查。
        Assert.True(result.IsFallback);
        Assert.Equal(string.Empty, Assert.IsType<WeatherLocation>(result.Location).ProviderRemark);
    }

    [Fact]
    public async Task ResolveAsync_Place_WhenLocationIdIsMissing_FallsBackToCoordinates()
    {
        const string body =
            """
            {
              "code": "200",
              "location": [
                { "name": "西湖区", "lat": "30.25961", "lon": "120.13031", "adm1": "浙江省", "tz": "Asia/Shanghai" }
              ]
            }
            """;
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(body));
        QWeatherGeocodingService service = CreateService(handler);

        WeatherLocationResolution result = await service.ResolveAsync(WestLakePlace(), TestRuntime.Token);

        // 没有官方 ID 等同于没有匹配：结果不缓存，下一次刷新仍会反查。
        Assert.True(result.IsFallback);
        Assert.Equal(string.Empty, Assert.IsType<WeatherLocation>(result.Location).ProviderRemark);
    }

    [Fact]
    public async Task ResolveAsync_Place_WhenKeyMissing_FailsWithoutRequest()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(WestLakePayload));
        MonthlyQuotaTracker tracker = CreateTracker();
        var service = new QWeatherGeocodingService(CreateClient(handler), _secrets, tracker, Host);

        WeatherLocationResolution result = await service.ResolveAsync(WestLakePlace(), TestRuntime.Token);

        Assert.False(result.Succeeded);
        Assert.Null(result.Location);
        Assert.Contains("API Key", result.ErrorMessage!, StringComparison.Ordinal);
        Assert.Equal(0, handler.CallCount);
        Assert.Equal(0, tracker.ReadState().Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task ResolveAsync_Place_WhenHttpRequestIsRejected_FailsWithoutFallback(HttpStatusCode status)
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json("{}", status));
        QWeatherGeocodingService service = CreateService(handler);

        WeatherLocationResolution result = await service.ResolveAsync(WestLakePlace(), TestRuntime.Token);

        // 鉴权被拒与限流不是「没有匹配」，不得回退经纬度。
        Assert.False(result.Succeeded);
        Assert.Null(result.Location);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        Assert.False(result.IsFallback);
        Assert.Equal(1, handler.CallCount);
    }

    [Theory]
    [InlineData("401")]
    [InlineData("402")]
    [InlineData("403")]
    [InlineData("429")]
    public async Task ResolveAsync_Place_WhenBusinessCodeIsRejected_FailsWithoutFallback(string code)
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json($$"""{ "code": "{{code}}" }"""));
        QWeatherGeocodingService service = CreateService(handler);

        WeatherLocationResolution result = await service.ResolveAsync(WestLakePlace(), TestRuntime.Token);

        Assert.False(result.Succeeded);
        Assert.Null(result.Location);
        Assert.False(result.IsFallback);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
    }

    [Fact]
    public async Task ResolveAsync_Place_WhenQuotaExhausted_FailsWithoutRequest()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(WestLakePayload));
        MonthlyQuotaTracker tracker = CreateTracker(limit: 1);
        Assert.True(tracker.TryConsume());
        var service = new QWeatherGeocodingService(CreateClient(handler), _secrets, tracker, Host);
        _secrets.WriteString(SecretSlots.QWeatherKey, ApiKey);

        WeatherLocationResolution result = await service.ResolveAsync(WestLakePlace(), TestRuntime.Token);

        Assert.False(result.Succeeded);
        Assert.Contains("上限", result.ErrorMessage!, StringComparison.Ordinal);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task ResolveAsync_Place_WhenNetworkThrows_Fails()
    {
        var handler = new ThrowingHandler(new HttpRequestException("dns"));
        QWeatherGeocodingService service = CreateService(handler);

        WeatherLocationResolution result = await service.ResolveAsync(WestLakePlace(), TestRuntime.Token);

        Assert.False(result.Succeeded);
        Assert.Null(result.Location);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
    }

    [Fact]
    public async Task ResolveAsync_Place_WhenPlaceIsInvalid_FailsWithoutRequest()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(WestLakePayload));
        QWeatherGeocodingService service = CreateService(handler);
        var invalid = new LocationPlace(string.Empty, true, null, string.Empty, string.Empty, 30.0, 120.0, string.Empty);

        WeatherLocationResolution result = await service.ResolveAsync(invalid, TestRuntime.Token);

        Assert.False(result.Succeeded);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public void Constructor_RejectsNonOfficialHost()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(WestLakePayload));

        Assert.Throws<ArgumentException>(
            () => new QWeatherGeocodingService(CreateClient(handler), _secrets, CreateTracker(), "abc.example.com"));
        Assert.Throws<ArgumentException>(
            () => new QWeatherGeocodingService(CreateClient(handler), _secrets, CreateTracker(), "https://abc.qweatherapi.com/geo"));
    }

    /// <summary>构造已写入 Key 的服务实例。</summary>
    private QWeatherGeocodingService CreateService(HttpMessageHandler handler)
    {
        _secrets.WriteString(SecretSlots.QWeatherKey, ApiKey);
        return new QWeatherGeocodingService(CreateClient(handler), _secrets, CreateTracker(), Host);
    }

    /// <summary>创建 HTTP 客户端并登记释放。</summary>
    private HttpClient CreateClient(HttpMessageHandler handler)
    {
        var client = new HttpClient(handler);
        _clients.Add(client);
        return client;
    }

    private MonthlyQuotaTracker CreateTracker(int limit = MonthlyQuotaTracker.DefaultMonthlyLimit)
        => new(_quotaPath, limit, _clock.Read);

    private static AdministrativeRegion CreateRegion(string code, string province, string city, string district)
        => Assert.IsType<AdministrativeRegion>(AdministrativeRegion.TryCreate(code, province, city, district));

    /// <summary>构造西湖区的统一位置。</summary>
    private static LocationPlace WestLakePlace()
        => Assert.IsType<LocationPlace>(
            LocationPlace.TryCreateForMainland("330106", "浙江省 杭州市 西湖区", "西湖区", 30.25961, 120.13031));

    /// <summary>直接抛异常的处理器，模拟 DNS 失败这类连接层错误。</summary>
    private sealed class ThrowingHandler(Exception toThrow) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) => Task.FromException<HttpResponseMessage>(toThrow);
    }
}
