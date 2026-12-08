using Pawland.Core.Location;
using Pawland.Core.Settings;

namespace Pawland.Tests;

/// <summary>
/// 天气配置统一位置字段的测试（ADR-0007）：JSON 往返、空白与坐标清洗、位置模型转换
/// 与手动模式在位置缺失时回退自动定位。
/// </summary>
public sealed class WeatherSettingsTests : IDisposable
{
    private readonly string _directory;
    private readonly string _settingsPath;

    public WeatherSettingsTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "PawlandTests", Guid.NewGuid().ToString("N"));
        _settingsPath = Path.Combine(_directory, "settings.json");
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
    public void PlaceFields_RoundTripThroughSettingsStore()
    {
        LocationPlace place = WestLakePlace();
        var store = new JsonSettingsStore(_settingsPath);
        var expected = new PawlandSettings
        {
            Island = new IslandSettings
            {
                Weather = new WeatherSettings
                {
                    Provider = WeatherProviderKind.QWeather,
                    LocationMode = WeatherLocationMode.Manual,
                },
            },
        };
        expected.Island.Weather.ApplyPlace(place, PlaceOrigin.Manual, DateTimeOffset.UnixEpoch);

        store.Save(expected);
        PawlandSettings actual = store.Load();

        WeatherSettings weather = actual.Island.Weather;
        Assert.Equal(WeatherLocationMode.Manual, weather.LocationMode);
        Assert.Equal(place.LocationKey, weather.LocationKey);
        Assert.True(weather.IsMainlandChina);
        Assert.Equal(place.FullName, weather.FullName);
        Assert.Equal(place.ShortName, weather.ShortName);
        Assert.Equal(place.Latitude, weather.Latitude, 6);
        Assert.Equal(place.Longitude, weather.Longitude, 6);
        Assert.Equal(place.TimeZone, weather.TimeZone);
        Assert.True(weather.HasPlace);

        LocationPlace reloaded = Assert.IsType<LocationPlace>(weather.ToPlace());
        Assert.Equal(place.LocationKey, reloaded.LocationKey);
        Assert.Equal(place.RegionCode, reloaded.RegionCode);
        Assert.Equal(place.ShortName, reloaded.ShortName);
    }

    [Fact]
    public void ApplyPlace_CopiesEveryPlaceField()
    {
        LocationPlace place = OtherRegionPlace();
        var weather = new WeatherSettings();

        weather.ApplyPlace(place, PlaceOrigin.Manual, DateTimeOffset.UnixEpoch);

        Assert.Equal(place.LocationKey, weather.LocationKey);
        Assert.False(weather.IsMainlandChina);
        Assert.Equal(place.FullName, weather.FullName);
        Assert.Equal(place.ShortName, weather.ShortName);
        Assert.Equal(place.Latitude, weather.Latitude, 6);
        Assert.Equal(place.Longitude, weather.Longitude, 6);
        Assert.Equal(place.TimeZone, weather.TimeZone);
        Assert.True(weather.HasPlace);
        Assert.Equal(WeatherLocationMode.Auto, weather.LocationMode);
    }

    [Fact]
    public void ToPlace_WithoutLocationKey_ReturnsNull()
    {
        var weather = new WeatherSettings
        {
            IsMainlandChina = true,
            FullName = "浙江省 杭州市 西湖区",
            ShortName = "西湖区",
            Latitude = 30.25961,
            Longitude = 120.13031,
            TimeZone = "Asia/Shanghai",
        };

        Assert.Null(weather.ToPlace());
        Assert.False(weather.HasPlace);
    }

    [Fact]
    public void ToPlace_ForUnresolvedMainlandUsesCoordinateKey()
    {
        // 出口属于中国大陆但未匹配到区划代码：位置保留为坐标键，区划代码为空。
        LocationPlace place = Assert.IsType<LocationPlace>(
            LocationPlace.TryCreateForUnresolvedMainland("中国大陆 未知地区", "未知地区", 30.5, 120.5));
        var weather = new WeatherSettings();
        weather.ApplyPlace(place, PlaceOrigin.Manual, DateTimeOffset.UnixEpoch);

        LocationPlace reloaded = Assert.IsType<LocationPlace>(weather.ToPlace());

        Assert.True(reloaded.IsMainlandChina);
        Assert.Equal(string.Empty, reloaded.RegionCode);
        Assert.Equal(place.LocationKey, reloaded.LocationKey);
    }

    [Fact]
    public void Load_TrimsPlaceFieldWhitespace()
    {
        WriteJson(
            """
            {
              "island": {
                "weather": {
                  "locationMode": "manual",
                  "locationKey": "  330106  ",
                  "isMainlandChina": true,
                  "fullName": "  浙江省 杭州市 西湖区  ",
                  "shortName": "  西湖区 ",
                  "latitude": 30.25961,
                  "longitude": 120.13031,
                  "timeZone": "  Asia/Shanghai  ",
                  "qWeatherHost": "   "
                }
              }
            }
            """);

        WeatherSettings weather = LoadWeather();

        Assert.Equal("330106", weather.LocationKey);
        Assert.Equal("浙江省 杭州市 西湖区", weather.FullName);
        Assert.Equal("西湖区", weather.ShortName);
        Assert.Equal("Asia/Shanghai", weather.TimeZone);
        Assert.Equal(string.Empty, weather.QWeatherHost);
        Assert.Equal(WeatherLocationMode.Manual, weather.LocationMode);
    }

    [Fact]
    public void Load_WhenManualHasNoPlace_FallsBackToAuto()
    {
        WriteJson(
            """
            {
              "island": {
                "weather": {
                  "locationMode": "manual",
                  "latitude": 30.25961,
                  "longitude": 120.13031
                }
              }
            }
            """);

        WeatherSettings weather = LoadWeather();

        Assert.Equal(WeatherLocationMode.Auto, weather.LocationMode);
        Assert.False(weather.HasPlace);
    }

    [Fact]
    public void Load_WhenPlaceCoordinateIsOutOfRange_ClearsPlaceAndFallsBackToAuto()
    {
        WriteJson(
            """
            {
              "island": {
                "weather": {
                  "locationMode": "manual",
                  "locationKey": "330106",
                  "isMainlandChina": true,
                  "fullName": "浙江省 杭州市 西湖区",
                  "shortName": "西湖区",
                  "latitude": 120.0,
                  "longitude": 200.0,
                  "timeZone": "Asia/Shanghai"
                }
              }
            }
            """);

        WeatherSettings weather = LoadWeather();

        Assert.Equal(WeatherLocationMode.Auto, weather.LocationMode);
        Assert.False(weather.IsMainlandChina);
        Assert.Equal(string.Empty, weather.LocationKey);
        Assert.Equal(string.Empty, weather.ShortName);
        Assert.Equal(0, weather.Latitude);
        Assert.Equal(0, weather.Longitude);
    }

    [Fact]
    public void ToPlace_TrimsLocationKeyBeforeValidation()
    {
        // 未经 Normalize 的对象也可能带首尾空白，位置键要先清洗再参与校验。
        var weather = new WeatherSettings
        {
            IsMainlandChina = true,
            LocationKey = "  330106  ",
            FullName = "浙江省 杭州市 西湖区",
            ShortName = "西湖区",
            Latitude = 30.25961,
            Longitude = 120.13031,
            TimeZone = "Asia/Shanghai",
        };

        LocationPlace place = Assert.IsType<LocationPlace>(weather.ToPlace());

        Assert.Equal("330106", place.LocationKey);
        Assert.Equal("330106", place.RegionCode);
    }

    [Fact]
    public void Load_WhenLocationKeyCannotBeRebuiltFromCoordinates_FallsBackToAuto()
    {
        // 位置键必须能从区划代码或坐标重建，不一致的键视为无效位置。
        WriteJson(
            """
            {
              "island": {
                "weather": {
                  "locationMode": "manual",
                  "locationKey": "coord:1.00,2.00",
                  "isMainlandChina": false,
                  "fullName": "日本 东京都 东京",
                  "shortName": "东京",
                  "latitude": 35.6895,
                  "longitude": 139.6917,
                  "timeZone": "Asia/Tokyo"
                }
              }
            }
            """);

        WeatherSettings weather = LoadWeather();

        Assert.False(weather.HasPlace);
        Assert.Equal(WeatherLocationMode.Auto, weather.LocationMode);
    }

    [Fact]
    public void ApplyPlace_RecordsOriginAndResolvedAt()
    {
        var weather = new WeatherSettings();
        DateTimeOffset resolvedAt = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

        weather.ApplyPlace(WestLakePlace(), PlaceOrigin.Auto, resolvedAt);

        Assert.Equal(PlaceOrigin.Auto, weather.PlaceOrigin);
        Assert.Equal(resolvedAt, weather.PlaceResolvedAt);
        Assert.True(weather.HasPlace);

        // 手动选择会覆盖来源与时刻：城市只有一份，最后确定者说了算。
        weather.ApplyPlace(OtherRegionPlace(), PlaceOrigin.Manual, null);

        Assert.Equal(PlaceOrigin.Manual, weather.PlaceOrigin);
        Assert.Null(weather.PlaceResolvedAt);
        Assert.Equal("东京", weather.ShortName);
    }

    [Fact]
    public void Load_WithoutOrigin_TreatsExistingPlaceAsManual()
    {
        WriteJson(
            """
            {
              "island": {
                "weather": {
                  "locationMode": "manual",
                  "locationKey": "330106",
                  "isMainlandChina": true,
                  "fullName": "浙江省 杭州市 西湖区",
                  "shortName": "西湖区",
                  "latitude": 30.25961,
                  "longitude": 120.13031,
                  "timeZone": "Asia/Shanghai"
                }
              }
            }
            """);

        WeatherSettings weather = LoadWeather();

        // 旧配置没有来源字段，存在可用城市即视为用户手动选择。
        Assert.Equal(PlaceOrigin.Manual, weather.PlaceOrigin);
        Assert.Equal(WeatherLocationMode.Manual, weather.LocationMode);
    }

    [Fact]
    public void Load_WhenPlaceOriginIsUndefined_NormalizesToValidOrigin()
    {
        WriteJson(
            """
            {
              "island": {
                "weather": {
                  "locationMode": "manual",
                  "locationKey": "330106",
                  "isMainlandChina": true,
                  "fullName": "浙江省 杭州市 西湖区",
                  "shortName": "西湖区",
                  "latitude": 30.25961,
                  "longitude": 120.13031,
                  "timeZone": "Asia/Shanghai",
                  "placeOrigin": 99
                }
              }
            }
            """);

        WeatherSettings weather = LoadWeather();

        Assert.Equal(PlaceOrigin.Manual, weather.PlaceOrigin);
    }

    /// <summary>写入一份原始配置文件，由加载流程触发归一化。</summary>
    /// <param name="json">配置文件内容。</param>
    private void WriteJson(string json)
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(_settingsPath, json);
    }

    /// <summary>加载配置文件并返回天气分组。</summary>
    /// <returns>归一化后的天气配置。</returns>
    private WeatherSettings LoadWeather() => new JsonSettingsStore(_settingsPath).Load().Island.Weather;

    /// <summary>构造西湖区的统一位置。</summary>
    private static LocationPlace WestLakePlace()
        => Assert.IsType<LocationPlace>(
            LocationPlace.TryCreateForMainland("330106", "浙江省 杭州市 西湖区", "西湖区", 30.25961, 120.13031));

    /// <summary>构造一套「其他地区」的统一位置。</summary>
    private static LocationPlace OtherRegionPlace()
        => Assert.IsType<LocationPlace>(
            LocationPlace.TryCreateForOtherRegion("日本 东京都 东京", "东京", 35.6895, 139.6917, "Asia/Tokyo"));
}
