using Pawland.Core.Capsules;
using Pawland.Core.Location;
using Pawland.Core.Settings;
using Pawland.Core.Weather;

namespace Pawland.Tests;

/// <summary>
/// 第二层位置转换与缓存测试（ADR-0007）：<c>(区划代码, 数据源)</c> 命中、双源槽位隔离、
/// 失败不落盘与跨实例持久化，全部使用桩实现，不发起网络请求。
/// </summary>
public sealed class WeatherLocationResolverTests : IDisposable
{
    private static readonly AdministrativeRegion WestLake = CreateRegion("330106", "浙江省", "杭州市", "西湖区");

    private readonly string _directory;
    private readonly string _cachePath;
    private readonly FakeClock _clock = new();

    public WeatherLocationResolverTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "PawlandTests", Guid.NewGuid().ToString("N"));
        _cachePath = Path.Combine(_directory, "weather-location-map.json");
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
            // 临时目录清理不影响测试结论。
        }
    }

    [Fact]
    public async Task ResolveAsync_ReusesCachePerProvider()
    {
        var qweather = new StubWeatherLocationResolver
        {
            Kind = WeatherProviderKind.QWeather,
            Location = CreateLocation("西湖区", "101210101", WeatherProviderKind.QWeather),
        };
        WeatherLocationResolver resolver = CreateResolver(qweather);

        WeatherLocation? first = await resolver.ResolveAsync(WestLake, WeatherProviderKind.QWeather, TestRuntime.Token);
        WeatherLocation? second = await resolver.ResolveAsync(WestLake, WeatherProviderKind.QWeather, TestRuntime.Token);

        Assert.Equal("101210101", Assert.IsType<WeatherLocation>(first).ProviderRemark);
        Assert.Equal("西湖区", Assert.IsType<WeatherLocation>(second).Name);
        Assert.Equal(1, qweather.CallCount);
    }

    [Fact]
    public async Task ResolveAsync_IsolatesProviderSlots()
    {
        var qweather = new StubWeatherLocationResolver
        {
            Kind = WeatherProviderKind.QWeather,
            Location = CreateLocation("西湖区", "101210101", WeatherProviderKind.QWeather),
        };
        var openMeteo = new StubWeatherLocationResolver
        {
            Kind = WeatherProviderKind.OpenMeteo,
            Location = CreateLocation("西湖区", "浙江省", WeatherProviderKind.OpenMeteo),
        };
        WeatherLocationResolver resolver = CreateResolver(qweather, openMeteo);

        WeatherLocation? byQWeather = await resolver.ResolveAsync(WestLake, WeatherProviderKind.QWeather, TestRuntime.Token);
        WeatherLocation? byOpenMeteo = await resolver.ResolveAsync(WestLake, WeatherProviderKind.OpenMeteo, TestRuntime.Token);

        Assert.Equal(WeatherProviderKind.QWeather, Assert.IsType<WeatherLocation>(byQWeather).Provider);
        Assert.Equal(WeatherProviderKind.OpenMeteo, Assert.IsType<WeatherLocation>(byOpenMeteo).Provider);
        Assert.Equal("浙江省", byOpenMeteo.ProviderRemark);

        WeatherLocationMapping[] mappings = ReadState().Mappings.ToArray();
        Assert.Equal(2, mappings.Length);
        Assert.Contains(mappings, mapping => mapping.Provider == WeatherProviderKind.QWeather);
        Assert.Contains(mappings, mapping => mapping.Provider == WeatherProviderKind.OpenMeteo);
    }

    [Fact]
    public async Task ResolveAsync_PersistsProviderAndRemarkAcrossInstances()
    {
        var qweather = new StubWeatherLocationResolver
        {
            Kind = WeatherProviderKind.QWeather,
            Location = CreateLocation("西湖区", "101210101", WeatherProviderKind.QWeather),
        };
        await CreateResolver(qweather).ResolveAsync(WestLake, WeatherProviderKind.QWeather, TestRuntime.Token);

        var retryStub = new StubWeatherLocationResolver { Kind = WeatherProviderKind.QWeather };
        WeatherLocation? reloaded = await CreateResolver(retryStub)
            .ResolveAsync(WestLake, WeatherProviderKind.QWeather, TestRuntime.Token);

        // 命中磁盘缓存：不再调用转换实现，数据源与位置参数原样回读。
        Assert.Equal(0, retryStub.CallCount);
        WeatherLocation location = Assert.IsType<WeatherLocation>(reloaded);
        Assert.Equal(WeatherProviderKind.QWeather, location.Provider);
        Assert.Equal("101210101", location.ProviderRemark);
        Assert.Equal("西湖区", location.Name);
        Assert.Equal("Asia/Shanghai", location.TimeZone);
    }

    [Fact]
    public async Task ResolveAsync_WhenConversionFails_DoesNotCache()
    {
        var stub = new StubWeatherLocationResolver
        {
            Kind = WeatherProviderKind.OpenMeteo,
            Location = null,
        };
        WeatherLocationResolver resolver = CreateResolver(stub);

        Assert.Null(await resolver.ResolveAsync(WestLake, WeatherProviderKind.OpenMeteo, TestRuntime.Token));
        Assert.Null(await resolver.ResolveAsync(WestLake, WeatherProviderKind.OpenMeteo, TestRuntime.Token));

        Assert.Equal(2, stub.CallCount);
        Assert.Empty(ReadState().Mappings);
    }

    [Fact]
    public async Task ResolveAsync_WhenOtherProviderFails_KeepsSuccessfulSlot()
    {
        var qweather = new StubWeatherLocationResolver
        {
            Kind = WeatherProviderKind.QWeather,
            Location = CreateLocation("西湖区", "101210101", WeatherProviderKind.QWeather),
        };
        var openMeteo = new StubWeatherLocationResolver
        {
            Kind = WeatherProviderKind.OpenMeteo,
            Location = null,
        };
        WeatherLocationResolver resolver = CreateResolver(qweather, openMeteo);

        await resolver.ResolveAsync(WestLake, WeatherProviderKind.QWeather, TestRuntime.Token);
        Assert.Null(await resolver.ResolveAsync(WestLake, WeatherProviderKind.OpenMeteo, TestRuntime.Token));

        // 和风的成功结果不能被 Open-Meteo 的失败改写或复用。
        WeatherLocationMapping mapping = Assert.Single(ReadState().Mappings);
        Assert.Equal(WeatherProviderKind.QWeather, mapping.Provider);
        Assert.Equal("101210101", mapping.ProviderRemark);
        Assert.Equal(1, qweather.CallCount);
        Assert.Equal(1, openMeteo.CallCount);
    }

    [Fact]
    public async Task ResolveAsync_WhenProviderIsNotRegistered_ReturnsNull()
    {
        var openMeteo = new StubWeatherLocationResolver { Kind = WeatherProviderKind.OpenMeteo };
        WeatherLocationResolver resolver = CreateResolver(openMeteo);

        Assert.Null(await resolver.ResolveAsync(WestLake, WeatherProviderKind.QWeather, TestRuntime.Token));
        Assert.Equal(0, openMeteo.CallCount);
    }

    [Fact]
    public async Task ResolveAsync_WhenRegionIsInvalid_ReturnsNull()
    {
        var stub = new StubWeatherLocationResolver { Kind = WeatherProviderKind.OpenMeteo };
        WeatherLocationResolver resolver = CreateResolver(stub);

        Assert.Null(await resolver.ResolveAsync(
            new AdministrativeRegion("bad", "浙江省", "杭州市", "西湖区"),
            WeatherProviderKind.OpenMeteo,
            TestRuntime.Token));

        Assert.Equal(0, stub.CallCount);
    }

    [Fact]
    public async Task ClearCache_ForcesConversionAgain()
    {
        var stub = new StubWeatherLocationResolver
        {
            Kind = WeatherProviderKind.OpenMeteo,
            Location = CreateLocation("西湖区", "浙江省", WeatherProviderKind.OpenMeteo),
        };
        WeatherLocationResolver resolver = CreateResolver(stub);
        await resolver.ResolveAsync(WestLake, WeatherProviderKind.OpenMeteo, TestRuntime.Token);

        resolver.ClearCache();

        Assert.False(File.Exists(_cachePath));
        Assert.NotNull(await resolver.ResolveAsync(WestLake, WeatherProviderKind.OpenMeteo, TestRuntime.Token));
        Assert.Equal(2, stub.CallCount);
    }

    [Fact]
    public async Task ClearCache_DuringConversion_DoesNotWriteBack()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stub = new StubWeatherLocationResolver
        {
            Kind = WeatherProviderKind.OpenMeteo,
            Location = CreateLocation("西湖区", "浙江省", WeatherProviderKind.OpenMeteo),
            Gate = gate,
        };
        WeatherLocationResolver resolver = CreateResolver(stub);

        Task<WeatherLocation?> pending = resolver.ResolveAsync(WestLake, WeatherProviderKind.OpenMeteo, TestRuntime.Token);
        resolver.ClearCache();
        gate.SetResult();

        Assert.NotNull(await pending);

        // 转换还在途时缓存被清除：旧结果返回后不得重新写回。
        Assert.False(File.Exists(_cachePath));
        Assert.Empty(ReadState().Mappings);
    }

    [Fact]
    public async Task ResolveAsync_Place_ForOpenMeteoUsesPlaceCoordinatesWithoutResolver()
    {
        var qweather = new StubWeatherLocationResolver { Kind = WeatherProviderKind.QWeather };
        WeatherLocationResolver resolver = CreateResolver(qweather);
        LocationPlace place = WestLakePlace();

        WeatherLocationResolution result = await resolver.ResolveAsync(
            place,
            WeatherProviderKind.OpenMeteo,
            TestRuntime.Token);

        // Open-Meteo 直接复用统一位置模型的经纬度与时区，不查缓存也不发请求。
        Assert.True(result.Succeeded);
        Assert.False(result.IsFallback);
        Assert.Equal(place.Latitude, Assert.IsType<WeatherLocation>(result.Location).Latitude, 6);
        Assert.Equal(place.Longitude, result.Location.Longitude, 6);
        Assert.Equal(place.TimeZone, result.Location.TimeZone);
        Assert.Equal("西湖区", result.Location.Name);
        Assert.Equal(0, qweather.CallCount);
        Assert.False(File.Exists(_cachePath));
    }

    [Fact]
    public async Task ResolveAsync_Place_ReusesQWeatherCacheByLocationKey()
    {
        var stub = new StubWeatherLocationResolver
        {
            Kind = WeatherProviderKind.QWeather,
            PlaceResult = WeatherLocationResolution.Resolved(
                CreateLocation("西湖区", "101210106", WeatherProviderKind.QWeather)),
        };
        WeatherLocationResolver resolver = CreateResolver(stub);
        LocationPlace place = WestLakePlace();

        WeatherLocationResolution first = await resolver.ResolveAsync(place, WeatherProviderKind.QWeather, TestRuntime.Token);
        WeatherLocationResolution second = await resolver.ResolveAsync(place, WeatherProviderKind.QWeather, TestRuntime.Token);

        Assert.Equal("101210106", Assert.IsType<WeatherLocation>(first.Location).ProviderRemark);
        Assert.Equal("101210106", Assert.IsType<WeatherLocation>(second.Location).ProviderRemark);
        Assert.Equal(1, stub.CallCount);

        WeatherLocationMapping mapping = Assert.Single(ReadState().Mappings);
        Assert.Equal(place.LocationKey, mapping.LocationKey);
        Assert.Equal(WeatherProviderKind.QWeather, mapping.Provider);
        Assert.Equal("101210106", mapping.ProviderRemark);
    }

    [Fact]
    public async Task ResolveAsync_Place_ReusesLegacyRegionCache()
    {
        var legacyStub = new StubWeatherLocationResolver
        {
            Kind = WeatherProviderKind.QWeather,
            Location = CreateLocation("西湖区", "101210106", WeatherProviderKind.QWeather),
        };
        await CreateResolver(legacyStub).ResolveAsync(WestLake, WeatherProviderKind.QWeather, TestRuntime.Token);

        var placeStub = new StubWeatherLocationResolver { Kind = WeatherProviderKind.QWeather };
        WeatherLocationResolution result = await CreateResolver(placeStub)
            .ResolveAsync(WestLakePlace(), WeatherProviderKind.QWeather, TestRuntime.Token);

        // 只写区划代码的旧缓存条目按同一位置键命中，不必为同一区划重新反查。
        Assert.Equal(0, placeStub.CallCount);
        Assert.Equal("101210106", Assert.IsType<WeatherLocation>(result.Location).ProviderRemark);
    }

    [Fact]
    public async Task ResolveAsync_Place_IgnoresCachedQWeatherEntryWithoutLocationId()
    {
        var legacyStub = new StubWeatherLocationResolver
        {
            Kind = WeatherProviderKind.QWeather,
            Location = CreateLocation("西湖区", string.Empty, WeatherProviderKind.QWeather),
        };
        await CreateResolver(legacyStub).ResolveAsync(WestLake, WeatherProviderKind.QWeather, TestRuntime.Token);

        var placeStub = new StubWeatherLocationResolver
        {
            Kind = WeatherProviderKind.QWeather,
            PlaceResult = WeatherLocationResolution.Resolved(
                CreateLocation("西湖区", "101210106", WeatherProviderKind.QWeather)),
        };
        WeatherLocationResolution result = await CreateResolver(placeStub)
            .ResolveAsync(WestLakePlace(), WeatherProviderKind.QWeather, TestRuntime.Token);

        // 旧入口缓存里没有 LocationID 的条目在新路径上等同未命中，必须重新反查并覆盖该槽位。
        Assert.Equal(1, placeStub.CallCount);
        Assert.Equal("101210106", Assert.IsType<WeatherLocation>(result.Location).ProviderRemark);
        Assert.Equal("101210106", Assert.Single(ReadState().Mappings).ProviderRemark);
    }

    [Fact]
    public async Task ResolveAsync_Place_WhenFallback_DoesNotPersist()
    {
        var stub = new StubWeatherLocationResolver
        {
            Kind = WeatherProviderKind.QWeather,
            PlaceResult = WeatherLocationResolution.CoordinateFallback(
                new WeatherLocation("西湖区", 30.25961, 120.13031, "Asia/Shanghai", WeatherProviderKind.QWeather)),
        };
        WeatherLocationResolver resolver = CreateResolver(stub);
        LocationPlace place = WestLakePlace();

        WeatherLocationResolution first = await resolver.ResolveAsync(place, WeatherProviderKind.QWeather, TestRuntime.Token);
        WeatherLocationResolution second = await resolver.ResolveAsync(place, WeatherProviderKind.QWeather, TestRuntime.Token);

        // 回退经纬度不落盘，下一次刷新仍会尝试反查官方位置参数。
        Assert.True(first.IsFallback);
        Assert.True(second.IsFallback);
        Assert.Equal(2, stub.CallCount);
        Assert.False(File.Exists(_cachePath));
        Assert.Empty(ReadState().Mappings);
    }

    [Fact]
    public async Task ResolveAsync_Place_WhenConversionFails_ReturnsReasonWithoutCache()
    {
        var stub = new StubWeatherLocationResolver
        {
            Kind = WeatherProviderKind.QWeather,
            PlaceResult = WeatherLocationResolution.Failed(
                "和风天气访问被拒绝，请检查 API Key 是否有效且与专属 Host 匹配。"),
        };
        WeatherLocationResolver resolver = CreateResolver(stub);

        WeatherLocationResolution result = await resolver.ResolveAsync(
            WestLakePlace(),
            WeatherProviderKind.QWeather,
            TestRuntime.Token);

        Assert.False(result.Succeeded);
        Assert.Null(result.Location);
        Assert.Contains("访问被拒绝", result.ErrorMessage!, StringComparison.Ordinal);
        Assert.False(File.Exists(_cachePath));
    }

    [Fact]
    public async Task ResolveAsync_Place_WhenProviderIsNotRegistered_FailsWithReason()
    {
        var openMeteo = new StubWeatherLocationResolver { Kind = WeatherProviderKind.OpenMeteo };
        WeatherLocationResolver resolver = CreateResolver(openMeteo);

        WeatherLocationResolution result = await resolver.ResolveAsync(
            WestLakePlace(),
            WeatherProviderKind.QWeather,
            TestRuntime.Token);

        Assert.False(result.Succeeded);
        Assert.Contains("数据来源", result.ErrorMessage!, StringComparison.Ordinal);
        Assert.Equal(0, openMeteo.CallCount);
    }

    [Fact]
    public async Task ResolveAsync_Place_WhenPlaceIsInvalid_FailsWithoutCallingResolver()
    {
        var stub = new StubWeatherLocationResolver { Kind = WeatherProviderKind.QWeather };
        WeatherLocationResolver resolver = CreateResolver(stub);
        var invalid = new LocationPlace(string.Empty, true, null, string.Empty, string.Empty, 30.0, 120.0, string.Empty);

        WeatherLocationResolution result = await resolver.ResolveAsync(
            invalid,
            WeatherProviderKind.QWeather,
            TestRuntime.Token);

        Assert.False(result.Succeeded);
        Assert.Contains("位置", result.ErrorMessage!, StringComparison.Ordinal);
        Assert.Equal(0, stub.CallCount);
    }

    [Fact]
    public async Task ClearCache_DuringPlaceConversion_DoesNotWriteBack()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stub = new StubWeatherLocationResolver
        {
            Kind = WeatherProviderKind.QWeather,
            PlaceResult = WeatherLocationResolution.Resolved(
                CreateLocation("西湖区", "101210106", WeatherProviderKind.QWeather)),
            Gate = gate,
        };
        WeatherLocationResolver resolver = CreateResolver(stub);

        Task<WeatherLocationResolution> pending = resolver.ResolveAsync(
            WestLakePlace(),
            WeatherProviderKind.QWeather,
            TestRuntime.Token);
        resolver.ClearCache();
        gate.SetResult();

        Assert.True((await pending).Succeeded);

        Assert.False(File.Exists(_cachePath));
        Assert.Empty(ReadState().Mappings);
    }

    /// <summary>构造西湖区的统一位置。</summary>
    private static LocationPlace WestLakePlace()
        => Assert.IsType<LocationPlace>(
            LocationPlace.TryCreateForMainland("330106", "浙江省 杭州市 西湖区", "西湖区", 30.25961, 120.13031));

    /// <summary>构造一个可复用的成功转换结果。</summary>
    private static WeatherLocation CreateLocation(string name, string remark, WeatherProviderKind provider)
        => new(name, 30.27410, 120.15510, "Asia/Shanghai", provider, remark);

    /// <summary>构造一个区划条目。</summary>
    private static AdministrativeRegion CreateRegion(string code, string province, string city, string district)
        => Assert.IsType<AdministrativeRegion>(AdministrativeRegion.TryCreate(code, province, city, district));

    /// <summary>按给定转换实现创建调度器。</summary>
    private WeatherLocationResolver CreateResolver(params IWeatherLocationResolver[] resolvers)
        => new(resolvers, CreateCache(), _clock.Read);

    private JsonFileCache<WeatherLocationMapState> CreateCache()
        => new(_cachePath, CapsulesJsonContext.Default.WeatherLocationMapState);

    private WeatherLocationMapState ReadState()
        => new JsonFileCache<WeatherLocationMapState>(
            _cachePath,
            CapsulesJsonContext.Default.WeatherLocationMapState).Load() ?? new WeatherLocationMapState();
}
