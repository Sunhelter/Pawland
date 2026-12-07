using Pawland.Core.Capsules;
using Pawland.Core.Location;
using Pawland.Core.Settings;
using Pawland.Core.Weather;

namespace Pawland.Tests;

/// <summary>
/// 第二层位置转换与缓存测试（ADR-0007）：<c>(位置键, 数据源)</c> 命中、跨实例持久化、
/// 失败与回退不落盘，全部使用桩实现，不发起网络请求。
/// </summary>
public sealed class WeatherLocationResolverTests : IDisposable
{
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
    public async Task ResolveAsync_ForOpenMeteoUsesPlaceCoordinatesWithoutResolver()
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
    public async Task ResolveAsync_ReusesQWeatherCacheByLocationKey()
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
    public async Task ResolveAsync_PersistsLocationKeyAndRemarkAcrossInstances()
    {
        var stub = new StubWeatherLocationResolver
        {
            Kind = WeatherProviderKind.QWeather,
            PlaceResult = WeatherLocationResolution.Resolved(
                CreateLocation("西湖区", "101210106", WeatherProviderKind.QWeather)),
        };
        LocationPlace place = WestLakePlace();
        await CreateResolver(stub).ResolveAsync(place, WeatherProviderKind.QWeather, TestRuntime.Token);

        var retryStub = new StubWeatherLocationResolver { Kind = WeatherProviderKind.QWeather };
        WeatherLocationResolution reloaded = await CreateResolver(retryStub)
            .ResolveAsync(place, WeatherProviderKind.QWeather, TestRuntime.Token);

        // 命中磁盘缓存：不再调用转换实现，数据源与位置参数原样回读。
        Assert.Equal(0, retryStub.CallCount);
        WeatherLocation location = Assert.IsType<WeatherLocation>(reloaded.Location);
        Assert.Equal(WeatherProviderKind.QWeather, location.Provider);
        Assert.Equal("101210106", location.ProviderRemark);
        Assert.Equal("西湖区", location.Name);
        Assert.Equal("Asia/Shanghai", location.TimeZone);
    }

    [Fact]
    public async Task ResolveAsync_WhenCachedEntryHasNoLocationId_ResolvesAgain()
    {
        LocationPlace place = WestLakePlace();
        var stale = new WeatherLocationMapState
        {
            Mappings =
            [
                new WeatherLocationMapping
                {
                    LocationKey = place.LocationKey,
                    Provider = WeatherProviderKind.QWeather,
                    ProviderRemark = string.Empty,
                    Name = "西湖区",
                    Latitude = 30.25961,
                    Longitude = 120.13031,
                    TimeZone = "Asia/Shanghai",
                    ResolvedAt = _clock.Now,
                },
            ],
        };
        CreateCache().Save(stale);

        var stub = new StubWeatherLocationResolver
        {
            Kind = WeatherProviderKind.QWeather,
            PlaceResult = WeatherLocationResolution.Resolved(
                CreateLocation("西湖区", "101210106", WeatherProviderKind.QWeather)),
        };

        WeatherLocationResolution result = await CreateResolver(stub)
            .ResolveAsync(place, WeatherProviderKind.QWeather, TestRuntime.Token);

        // 没有 LocationID 的条目等同未命中，必须重新反查并覆盖该槽位。
        Assert.Equal(1, stub.CallCount);
        Assert.Equal("101210106", Assert.IsType<WeatherLocation>(result.Location).ProviderRemark);
        Assert.Equal("101210106", Assert.Single(ReadState().Mappings).ProviderRemark);
    }

    [Fact]
    public async Task ResolveAsync_WhenFallback_DoesNotPersist()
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
    public async Task ResolveAsync_WhenConversionFails_ReturnsReasonWithoutCache()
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
    public async Task ResolveAsync_WhenProviderIsNotRegistered_FailsWithReason()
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
    public async Task ResolveAsync_WhenPlaceIsInvalid_FailsWithoutCallingResolver()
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
    public async Task ClearCache_ForcesConversionAgain()
    {
        var stub = new StubWeatherLocationResolver
        {
            Kind = WeatherProviderKind.QWeather,
            PlaceResult = WeatherLocationResolution.Resolved(
                CreateLocation("西湖区", "101210106", WeatherProviderKind.QWeather)),
        };
        WeatherLocationResolver resolver = CreateResolver(stub);
        LocationPlace place = WestLakePlace();
        await resolver.ResolveAsync(place, WeatherProviderKind.QWeather, TestRuntime.Token);

        resolver.ClearCache();

        Assert.False(File.Exists(_cachePath));
        Assert.True((await resolver.ResolveAsync(place, WeatherProviderKind.QWeather, TestRuntime.Token)).Succeeded);
        Assert.Equal(2, stub.CallCount);
    }

    [Fact]
    public async Task ClearCache_DuringConversion_DoesNotWriteBack()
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

        // 转换还在途时缓存被清除：旧结果返回后不得重新写回。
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

    /// <summary>按给定转换实现创建调度器。</summary>
    private WeatherLocationResolver CreateResolver(params IPlaceWeatherLocationResolver[] resolvers)
        => new(resolvers, CreateCache(), _clock.Read);

    private JsonFileCache<WeatherLocationMapState> CreateCache()
        => new(_cachePath, CapsulesJsonContext.Default.WeatherLocationMapState);

    private WeatherLocationMapState ReadState()
        => CreateCache().Load() ?? new WeatherLocationMapState();
}
