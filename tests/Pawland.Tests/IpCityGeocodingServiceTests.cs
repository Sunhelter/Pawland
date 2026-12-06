using Pawland.Core.Capsules;
using Pawland.Core.Security;
using Pawland.Core.Weather;

namespace Pawland.Tests;

/// <summary>
/// 基于出口 IP 的组合定位测试：IP 城市到坐标的消歧、主备搜索器回退、缓存复用与失败回退，
/// 全部使用桩与自定义 <see cref="HttpMessageHandler"/>，不发起真实外网请求。
/// </summary>
public sealed class IpCityGeocodingServiceTests : IDisposable
{
    private const string QWeatherHost = "abc123.qweatherapi.com";
    private const string QWeatherKey = "geo-key-123";

    private const string DuplicateHangzhouPayload =
        """
        {
          "results": [
            { "name": "杭州", "latitude": 28.6, "longitude": 115.9, "admin1": "江西省", "timezone": "Asia/Shanghai" },
            { "name": "杭州", "latitude": 30.27410, "longitude": 120.15510, "admin1": "浙江省", "timezone": "Asia/Shanghai" }
          ]
        }
        """;

    private const string ShenzhenPayload =
        """
        {
          "results": [
            { "name": "深圳", "latitude": 22.54554, "longitude": 114.0683, "admin1": "广东省", "timezone": "Asia/Shanghai" }
          ]
        }
        """;

    private const string GuangxiNanningPayload =
        """
        {
          "results": [
            { "name": "南宁", "latitude": 26.6, "longitude": 106.6, "admin1": "贵州省", "timezone": "Asia/Shanghai" },
            { "name": "南宁", "latitude": 22.817, "longitude": 108.3665, "admin1": "广西壮族自治区", "timezone": "Asia/Shanghai" }
          ]
        }
        """;

    private const string QWeatherHangzhouPayload =
        """
        {
          "code": "200",
          "location": [
            { "name": "杭州", "lat": "30.27410", "lon": "120.15510", "adm2": "杭州", "adm1": "浙江省", "tz": "Asia/Shanghai" }
          ]
        }
        """;

    private readonly string _directory;
    private readonly string _cachePath;
    private readonly string _quotaPath;
    private readonly FakeClock _clock = new();

    public IpCityGeocodingServiceTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "PawlandTests", Guid.NewGuid().ToString("N"));
        _cachePath = Path.Combine(_directory, "autolocation.json");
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
    public async Task Locate_PrefersProvinceMatchForDuplicateCityNames()
    {
        using var client = new HttpClient(new RecordingHttpMessageHandler(_ => HttpResponses.Json(DuplicateHangzhouPayload)));
        var lookup = new StubIpCityLookup { Result = new IpCityResult("203.0.113.10", "杭州", "浙江") };
        IpCityGeocodingService service = CreateService(lookup, new OpenMeteoGeocodingService(client));

        WeatherLocation? location = await service.LocateAsync(TestRuntime.Token);

        Assert.NotNull(location);
        Assert.Equal(30.27410, location.Latitude, 6);
        Assert.Equal(120.15510, location.Longitude, 6);
        Assert.Equal("杭州", location.Name);
        Assert.Equal("Asia/Shanghai", location.TimeZone);
        Assert.False(service.LastLocateFailed);
        Assert.Equal("杭州", Assert.IsType<WeatherLocation>(service.AutoLocation).Name);
    }

    [Fact]
    public async Task Locate_NormalizesAdministrativeSuffixWhenMatchingRegion()
    {
        using var client = new HttpClient(new RecordingHttpMessageHandler(_ => HttpResponses.Json(GuangxiNanningPayload)));
        var lookup = new StubIpCityLookup { Result = new IpCityResult("198.51.100.1", "南宁", "广西") };
        IpCityGeocodingService service = CreateService(lookup, new OpenMeteoGeocodingService(client));

        WeatherLocation? location = await service.LocateAsync(TestRuntime.Token);

        // 「广西」与「广西壮族自治区」视为同一地区，命中第二条候选。
        Assert.NotNull(location);
        Assert.Equal(22.817, location.Latitude, 6);
    }

    [Fact]
    public async Task Locate_WhenCitySearchIsEmpty_FallsBackToRegionSearch()
    {
        var handler = new RecordingHttpMessageHandler(request =>
        {
            string query = Uri.UnescapeDataString(request.Uri.Query);
            return query.Contains("name=杭州", StringComparison.Ordinal)
                ? HttpResponses.Json("""{ "results": [] }""")
                : HttpResponses.Json(DuplicateHangzhouPayload);
        });
        using var client = new HttpClient(handler);
        var lookup = new StubIpCityLookup { Result = new IpCityResult("203.0.113.10", "杭州", "浙江") };
        IpCityGeocodingService service = CreateService(lookup, new OpenMeteoGeocodingService(client));

        WeatherLocation? location = await service.LocateAsync(TestRuntime.Token);

        Assert.NotNull(location);
        Assert.Equal(2, handler.CallCount);
        Assert.Contains("name=杭州", Uri.UnescapeDataString(handler.Requests[0].Uri.Query), StringComparison.Ordinal);
        Assert.Contains("name=浙江", Uri.UnescapeDataString(handler.Requests[1].Uri.Query), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Locate_WithQWeather_PrefersAdmAndRetriesWithoutIt()
    {
        var handler = new RecordingHttpMessageHandler(request =>
            request.Uri.Query.Contains("adm=", StringComparison.Ordinal)
                ? HttpResponses.Json("""{ "code": "200", "location": [] }""")
                : HttpResponses.Json(QWeatherHangzhouPayload));
        using var client = new HttpClient(handler);
        var lookup = new StubIpCityLookup { Result = new IpCityResult("203.0.113.10", "杭州", "浙江") };
        IpCityGeocodingService service = CreateService(lookup, CreateQWeather(client, CreateSecretsWithKey()));

        WeatherLocation? location = await service.LocateAsync(TestRuntime.Token);

        Assert.NotNull(location);
        Assert.Equal(30.27410, location.Latitude, 6);
        Assert.Equal(2, handler.CallCount);
        Assert.Contains("adm=", handler.Requests[0].Uri.Query, StringComparison.Ordinal);
        Assert.DoesNotContain("adm=", handler.Requests[1].Uri.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Locate_WhenPrimaryHasNoKey_FallsBackToOpenMeteo()
    {
        var qweatherSecrets = new InMemorySecretStore();
        var qweatherHandler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(QWeatherHangzhouPayload));
        using var qweatherClient = new HttpClient(qweatherHandler);

        var openMeteoHandler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(ShenzhenPayload));
        using var openMeteoClient = new HttpClient(openMeteoHandler);

        var lookup = new StubIpCityLookup { Result = new IpCityResult("198.51.100.1", "深圳", "广东") };
        IpCityGeocodingService service = CreateService(
            lookup,
            CreateQWeather(qweatherClient, qweatherSecrets),
            new OpenMeteoGeocodingService(openMeteoClient));

        WeatherLocation? location = await service.LocateAsync(TestRuntime.Token);

        Assert.NotNull(location);
        Assert.Equal(22.54554, location.Latitude, 6);
        Assert.Equal(0, qweatherHandler.CallCount);
        Assert.Equal(1, openMeteoHandler.CallCount);
    }

    [Fact]
    public async Task Search_WhenPrimaryReturnsEmpty_UsesFallback()
    {
        var qweatherHandler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(QWeatherHangzhouPayload));
        using var qweatherClient = new HttpClient(qweatherHandler);

        var openMeteoHandler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(ShenzhenPayload));
        using var openMeteoClient = new HttpClient(openMeteoHandler);

        IpCityGeocodingService service = CreateService(
            new StubIpCityLookup(),
            CreateQWeather(qweatherClient, new InMemorySecretStore()),
            new OpenMeteoGeocodingService(openMeteoClient));

        IReadOnlyList<WeatherLocation> results = await service.SearchAsync("深圳", TestRuntime.Token);

        Assert.Equal("深圳, 广东省", Assert.Single(results).Name);
        Assert.Equal(0, qweatherHandler.CallCount);
        Assert.Equal(1, openMeteoHandler.CallCount);
    }

    [Fact]
    public void AutoLocation_BeforeLocate_LoadsDiskCache()
    {
        CreateCache().Save(new AutoLocationCacheState
        {
            City = "杭州",
            Region = "浙江",
            LocationName = "杭州",
            Latitude = 30.27410,
            Longitude = 120.15510,
            TimeZone = "Asia/Shanghai",
            ResolvedAt = _clock.Now.AddHours(-1),
        });
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(DuplicateHangzhouPayload));
        using var client = new HttpClient(handler);
        IpCityGeocodingService service = CreateService(new StubIpCityLookup(), new OpenMeteoGeocodingService(client));

        WeatherLocation? location = service.AutoLocation;

        // 尚未定位时也应读到上次有效的磁盘缓存，且不触发任何网络请求。
        Assert.NotNull(location);
        Assert.Equal("杭州", location.Name);
        Assert.Equal(30.27410, location.Latitude, 6);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task Locate_WhenCachedCityHasAdministrativeSuffix_ReusesCache()
    {
        CreateCache().Save(new AutoLocationCacheState
        {
            City = "杭州",
            Region = "浙江",
            LocationName = "杭州",
            Latitude = 30.27410,
            Longitude = 120.15510,
            TimeZone = "Asia/Shanghai",
            ResolvedAt = _clock.Now.AddHours(-1),
        });
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(DuplicateHangzhouPayload));
        using var client = new HttpClient(handler);
        var lookup = new StubIpCityLookup { Result = new IpCityResult("203.0.113.10", "杭州市", "浙江省") };
        IpCityGeocodingService service = CreateService(lookup, new OpenMeteoGeocodingService(client));

        WeatherLocation? location = await service.LocateAsync(TestRuntime.Token);

        // 「杭州」与「杭州市」视为同一城市，直接复用缓存坐标。
        Assert.NotNull(location);
        Assert.Equal(30.27410, location.Latitude, 6);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task Locate_WhenResetDuringIpLookup_ReturnsNullWithoutGeocoding()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(DuplicateHangzhouPayload));
        using var client = new HttpClient(handler);
        var lookup = new StubIpCityLookup { Result = new IpCityResult("203.0.113.10", "杭州", "浙江") };
        IpCityGeocodingService service = CreateService(lookup, new OpenMeteoGeocodingService(client));
        lookup.OnLookup = service.Reset;

        WeatherLocation? location = await service.LocateAsync(TestRuntime.Token);

        // 定位途中被重置：本次结果已过期，不应继续消耗地理编码请求，也不应回写缓存。
        Assert.Null(location);
        Assert.Equal(0, handler.CallCount);
        Assert.Null(service.AutoLocation);
        Assert.False(File.Exists(_cachePath));
    }

    [Fact]
    public async Task Locate_WithinLifetime_ReusesCachedCoordinates()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(DuplicateHangzhouPayload));
        using var client = new HttpClient(handler);
        var lookup = new StubIpCityLookup { Result = new IpCityResult("203.0.113.10", "杭州", "浙江") };
        IpCityGeocodingService service = CreateService(lookup, new OpenMeteoGeocodingService(client));

        await service.LocateAsync(TestRuntime.Token);
        _clock.Advance(TimeSpan.FromHours(1));
        WeatherLocation? second = await service.LocateAsync(TestRuntime.Token);

        // 同一城市在有效期内直接复用坐标，不重复消耗地理编码请求；IP 查询仍会执行以确认城市未变。
        Assert.NotNull(second);
        Assert.Equal(30.27410, second.Latitude, 6);
        Assert.Equal(1, handler.CallCount);
        Assert.Equal(2, lookup.CallCount);

        _clock.Advance(WeatherCapsuleService.LocationLifetime);
        await service.LocateAsync(TestRuntime.Token);

        Assert.Equal(2, handler.CallCount);
    }

    [Fact]
    public async Task Locate_WhenIpCityChanges_RegeocodesAndUpdatesCache()
    {
        var handler = new RecordingHttpMessageHandler(request =>
            Uri.UnescapeDataString(request.Uri.Query).Contains("name=深圳", StringComparison.Ordinal)
                ? HttpResponses.Json(ShenzhenPayload)
                : HttpResponses.Json(DuplicateHangzhouPayload));
        using var client = new HttpClient(handler);
        var lookup = new StubIpCityLookup { Result = new IpCityResult("203.0.113.10", "杭州", "浙江") };
        IpCityGeocodingService service = CreateService(lookup, new OpenMeteoGeocodingService(client));

        await service.LocateAsync(TestRuntime.Token);
        Assert.Equal("杭州", Assert.IsType<AutoLocationCacheState>(CreateCache().Load()).City);

        lookup.Result = new IpCityResult("198.51.100.2", "深圳", "广东");
        WeatherLocation? moved = await service.LocateAsync(TestRuntime.Token);

        Assert.NotNull(moved);
        Assert.Equal(22.54554, moved.Latitude, 6);
        Assert.Equal(2, handler.CallCount);

        AutoLocationCacheState cached = Assert.IsType<AutoLocationCacheState>(CreateCache().Load());
        Assert.Equal("深圳", cached.City);
        Assert.Equal("198.51.100.2", cached.Ip);
        Assert.Equal(22.54554, cached.Latitude, 6);
    }

    [Fact]
    public async Task Locate_WhenIpLookupFails_FallsBackToLastKnownLocation()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(DuplicateHangzhouPayload));
        using var client = new HttpClient(handler);
        var lookup = new StubIpCityLookup { Result = new IpCityResult("203.0.113.10", "杭州", "浙江") };
        IpCityGeocodingService service = CreateService(lookup, new OpenMeteoGeocodingService(client));

        await service.LocateAsync(TestRuntime.Token);
        lookup.Result = null;
        _clock.Advance(TimeSpan.FromHours(1));

        WeatherLocation? fallback = await service.LocateAsync(TestRuntime.Token);

        Assert.NotNull(fallback);
        Assert.Equal(30.27410, fallback.Latitude, 6);
        Assert.Equal("杭州", fallback.Name);
        Assert.True(service.LastLocateFailed);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public async Task Locate_WhenAllGeocodingFailsWithoutCache_ReturnsNull()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json("""{ "results": [] }"""));
        using var client = new HttpClient(handler);
        var lookup = new StubIpCityLookup { Result = new IpCityResult("203.0.113.10", "杭州", "浙江") };
        IpCityGeocodingService service = CreateService(lookup, new OpenMeteoGeocodingService(client));

        WeatherLocation? location = await service.LocateAsync(TestRuntime.Token);

        Assert.Null(location);
        Assert.Null(service.AutoLocation);
        Assert.True(service.LastLocateFailed);
    }

    [Fact]
    public async Task Locate_WhenCacheFileIsCorrupt_StillResolvesNewCoordinates()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(_cachePath, "{ broken");
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(DuplicateHangzhouPayload));
        using var client = new HttpClient(handler);
        var lookup = new StubIpCityLookup { Result = new IpCityResult("203.0.113.10", "杭州", "浙江") };
        IpCityGeocodingService service = CreateService(lookup, new OpenMeteoGeocodingService(client));

        WeatherLocation? location = await service.LocateAsync(TestRuntime.Token);

        Assert.NotNull(location);
        Assert.Equal("杭州", Assert.IsType<AutoLocationCacheState>(CreateCache().Load()).City);
    }

    [Fact]
    public async Task Reset_ClearsCacheAndGeocodesAgain()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(DuplicateHangzhouPayload));
        using var client = new HttpClient(handler);
        var lookup = new StubIpCityLookup { Result = new IpCityResult("203.0.113.10", "杭州", "浙江") };
        IpCityGeocodingService service = CreateService(lookup, new OpenMeteoGeocodingService(client));

        await service.LocateAsync(TestRuntime.Token);
        Assert.True(File.Exists(_cachePath));

        service.Reset();

        Assert.Null(service.AutoLocation);
        Assert.False(service.LastLocateFailed);
        Assert.False(File.Exists(_cachePath));

        WeatherLocation? afterReset = await service.LocateAsync(TestRuntime.Token);

        Assert.NotNull(afterReset);
        Assert.Equal(2, handler.CallCount);
        Assert.True(File.Exists(_cachePath));
    }

    [Fact]
    public async Task Locate_WithoutDiskCache_KeepsCoordinatesInMemory()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(DuplicateHangzhouPayload));
        using var client = new HttpClient(handler);
        var lookup = new StubIpCityLookup { Result = new IpCityResult("203.0.113.10", "杭州", "浙江") };
        var service = new IpCityGeocodingService(
            lookup,
            new OpenMeteoGeocodingService(client),
            fallback: null,
            cache: null,
            clock: _clock.Read);

        await service.LocateAsync(TestRuntime.Token);
        await service.LocateAsync(TestRuntime.Token);

        Assert.Equal(1, handler.CallCount);
        Assert.NotNull(service.AutoLocation);
        Assert.False(File.Exists(_cachePath));
    }

    [Fact]
    public void Constructor_RejectsMissingDependencies()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(ShenzhenPayload));
        using var client = new HttpClient(handler);
        var primary = new OpenMeteoGeocodingService(client);

        Assert.Throws<ArgumentNullException>(() => new IpCityGeocodingService(null!, primary));
        Assert.Throws<ArgumentNullException>(() => new IpCityGeocodingService(new StubIpCityLookup(), null!));
    }

    private JsonFileCache<AutoLocationCacheState> CreateCache()
        => new(_cachePath, CapsulesJsonContext.Default.AutoLocationCacheState);

    private IpCityGeocodingService CreateService(
        IIpCityLookup lookup,
        ICityGeocodingService primary,
        ICityGeocodingService? fallback = null)
        => new(lookup, primary, fallback, CreateCache(), _clock.Read);

    /// <summary>按固定 Key 构造和风地理编码搜索器；传入空凭据存储即模拟未配置 Key。</summary>
    private QWeatherGeocodingService CreateQWeather(HttpClient client, ISecretStore secrets)
    {
        var tracker = new MonthlyQuotaTracker(_quotaPath, clock: _clock.Read);
        return new QWeatherGeocodingService(client, secrets, tracker, QWeatherHost);
    }

    /// <summary>构造已写入和风 Key 的凭据存储。</summary>
    private static InMemorySecretStore CreateSecretsWithKey()
    {
        var secrets = new InMemorySecretStore();
        secrets.WriteString(SecretSlots.QWeatherKey, QWeatherKey);
        return secrets;
    }
}
