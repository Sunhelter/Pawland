using Pawland.Core.Capsules;
using Pawland.Core.Settings;

namespace Pawland.Tests;

/// <summary>
/// 通用原子 JSON 缓存的契约：读写往返、损坏回退、临时文件清理与并发安全（ADR-0007）。
/// 每个测试用独立临时目录。
/// </summary>
public sealed class JsonFileCacheTests : IDisposable
{
    private readonly string _directory;
    private readonly string _cachePath;

    public JsonFileCacheTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "PawlandTests", Guid.NewGuid().ToString("N"));
        _cachePath = Path.Combine(_directory, "weather.json");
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
    public void Save_FirstWrite_DoesNotThrowFileNotFoundBeforeLanding()
    {
        // 目标文件还不存在时不能靠 File.Replace 抛异常来探测：调试器会把这种被吞掉的首次异常
        // 当成启动期错误报出来。异常设置里勾选「引发时中断」也必须干净通过。
        IReadOnlyList<Exception> thrown = FirstChanceWatcher.Capture<FileNotFoundException>(
            () => CreateCache().Save(new WeatherSnapshot { CityName = "杭州" }));

        Assert.Empty(thrown);
        Assert.Equal("杭州", CreateCache().Load()!.CityName);
    }

    [Fact]
    public void Load_WhenFileMissing_ReturnsNullWithoutCreatingDirectory()
    {
        JsonFileCache<WeatherSnapshot> cache = CreateCache();

        Assert.Null(cache.Load());
        Assert.False(Directory.Exists(_directory));
    }

    [Fact]
    public void Save_ThenLoad_RoundTripsEveryField()
    {
        JsonFileCache<WeatherSnapshot> cache = CreateCache();
        var expected = new WeatherSnapshot
        {
            Provider = WeatherProviderKind.QWeather,
            CityName = "深圳",
            TemperatureCelsius = 19.4,
            Condition = WeatherCondition.Cloudy,
            ConditionText = "阴",
            TodayHighCelsius = 23.1,
            TodayLowCelsius = 16.2,
            PrecipitationProbabilityPercent = 35.0,
            PrecipitationMillimeters = 0.4,
            RelativeHumidityPercent = 70.0,
            WindSpeedKilometersPerHour = 12.6,
            WindDirectionDegrees = 45.0,
            WindDirectionText = "东北",
            FetchedAt = new DateTimeOffset(2026, 12, 2, 8, 0, 0, TimeSpan.FromHours(8)),
            IsStale = false,
        };

        cache.Save(expected);
        WeatherSnapshot? actual = cache.Load();

        Assert.NotNull(actual);
        Assert.Equal(WeatherProviderKind.QWeather, actual.Provider);
        Assert.Equal("深圳", actual.CityName);
        Assert.Equal(19.4, actual.TemperatureCelsius!.Value, 6);
        Assert.Equal(WeatherCondition.Cloudy, actual.Condition);
        Assert.Equal("阴", actual.ConditionText);
        Assert.Equal(23.1, actual.TodayHighCelsius!.Value, 6);
        Assert.Equal(16.2, actual.TodayLowCelsius!.Value, 6);
        Assert.Equal(35.0, actual.PrecipitationProbabilityPercent!.Value, 6);
        Assert.Equal(0.4, actual.PrecipitationMillimeters!.Value, 6);
        Assert.Equal(70.0, actual.RelativeHumidityPercent!.Value, 6);
        Assert.Equal(12.6, actual.WindSpeedKilometersPerHour!.Value, 6);
        Assert.Equal(45.0, actual.WindDirectionDegrees!.Value, 6);
        Assert.Equal("东北", actual.WindDirectionText);
        Assert.Equal(expected.FetchedAt, actual.FetchedAt);
        Assert.Null(actual.ErrorMessage);
    }

    [Fact]
    public void Load_WhenJsonCorrupt_ReturnsNullAndQuarantinesFile()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(_cachePath, "{ \"cityName\": \"深圳\", ");
        JsonFileCache<WeatherSnapshot> cache = CreateCache();

        Assert.Null(cache.Load());
        Assert.False(File.Exists(_cachePath));
        Assert.True(File.Exists(cache.CorruptFilePath));
    }

    [Fact]
    public void Load_WhenFileEmpty_ReturnsNull()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(_cachePath, string.Empty);

        Assert.Null(CreateCache().Load());
    }

    [Fact]
    public void Save_CreatesMissingDirectory()
    {
        string nestedPath = Path.Combine(_directory, "cache", "weather.json");
        var cache = new JsonFileCache<WeatherSnapshot>(nestedPath, CapsulesJsonContext.Default.WeatherSnapshot);

        cache.Save(new WeatherSnapshot { CityName = "深圳" });

        Assert.True(File.Exists(nestedPath));
    }

    [Fact]
    public void Save_DoesNotLeaveTemporaryFilesBehind()
    {
        JsonFileCache<WeatherSnapshot> cache = CreateCache();

        cache.Save(new WeatherSnapshot { CityName = "深圳" });
        cache.Save(new WeatherSnapshot { CityName = "上海" });

        string[] files = Directory.GetFiles(_directory);
        Assert.Single(files);
        Assert.Equal(_cachePath, files[0]);
    }

    [Fact]
    public void Delete_RemovesFileAndReportsMissingOnSecondCall()
    {
        JsonFileCache<WeatherSnapshot> cache = CreateCache();
        cache.Save(new WeatherSnapshot { CityName = "深圳" });

        Assert.True(cache.Delete());
        Assert.False(cache.Delete());
        Assert.Null(cache.Load());
    }

    [Fact]
    public void SaveAndLoad_UnderConcurrency_StayConsistent()
    {
        JsonFileCache<WeatherSnapshot> cache = CreateCache();
        cache.Save(new WeatherSnapshot { CityName = "深圳" });

        Parallel.For(0, 40, index =>
        {
            cache.Save(new WeatherSnapshot { CityName = "城市" + index.ToString("D2", System.Globalization.CultureInfo.InvariantCulture) });
            WeatherSnapshot? loaded = cache.Load();
            Assert.True(loaded is null || loaded.CityName.Length > 0);
        });

        Assert.NotNull(cache.Load());
        Assert.DoesNotContain(
            Directory.GetFiles(_directory),
            path => path.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Constructor_RejectsEmptyPath()
    {
        Assert.Throws<ArgumentException>(() => new JsonFileCache<WeatherSnapshot>(" ", CapsulesJsonContext.Default.WeatherSnapshot));
        Assert.Throws<ArgumentNullException>(
            () => new JsonFileCache<WeatherSnapshot>(null!, CapsulesJsonContext.Default.WeatherSnapshot));
    }

    private JsonFileCache<WeatherSnapshot> CreateCache()
        => new(_cachePath, CapsulesJsonContext.Default.WeatherSnapshot);
}
