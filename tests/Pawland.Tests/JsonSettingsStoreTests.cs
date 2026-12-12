using System.Text.Json;
using System.Text.Json.Serialization;
using Pawland.Core.Diagnostics;
using Pawland.Core.Forms;
using Pawland.Core.Settings;

namespace Pawland.Tests;

/// <summary>
/// 配置存储的契约测试：默认值、往返序列化、缺失与损坏回退、未知字段兼容、原子与并发读写（ADR-0005）。
/// 每个测试用独立临时目录，不触碰用户的 `%APPDATA%`。
/// </summary>
public sealed class JsonSettingsStoreTests : IDisposable
{
    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        // 枚举落盘为字符串（例如停靠边），读取端要与 store 的源生成选项保持一致。
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _directory;
    private readonly string _settingsPath;

    public JsonSettingsStoreTests()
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
    public void Save_FirstWrite_DoesNotThrowFileNotFoundBeforeLanding()
    {
        // 用户清空 %APPDATA%\Pawland 后首次启动会走这条路径：不能先抛一次 FileNotFoundException。
        var store = new JsonSettingsStore(_settingsPath);

        IReadOnlyList<Exception> thrown = FirstChanceWatcher.Capture<FileNotFoundException>(
            () => store.Save(PawlandSettings.CreateDefault()));

        Assert.Empty(thrown);
        Assert.Equal(PawlandSettings.CurrentVersion, store.Load().Version);
    }

    [Fact]
    public void Load_WhenFileMissing_ReturnsDefaultsWithoutCreatingFiles()
    {
        var store = new JsonSettingsStore(_settingsPath);

        PawlandSettings settings = store.Load();

        Assert.Equal(PawlandSettings.CurrentVersion, settings.Version);
        Assert.True(settings.Startup.CloseToTray);
        Assert.False(settings.Startup.RunAtStartup);
        Assert.True(settings.Island.WeatherCapsuleEnabled);
        Assert.True(settings.Island.AiQuotaCapsuleEnabled);
        Assert.False(Directory.Exists(_directory));
    }

    [Fact]
    public void Save_ThenLoad_RoundTripsEveryField()
    {
        var store = new JsonSettingsStore(_settingsPath);
        var expected = new PawlandSettings
        {
            ThemeMode = AppThemeMode.Dark,
            Startup = new StartupSettings { RunAtStartup = true, CloseToTray = false },
            Island = new IslandSettings
            {
                PositionMode = IslandPositionMode.Free,
                DockEdge = IslandDockEdge.Bottom,
                SnapThresholdDip = 16.0,
                WeatherCapsuleEnabled = false,
                AiQuotaCapsuleEnabled = false,
                X = 1784.0,
                Y = 420.0,
            },
            Diagnostics = new DiagnosticsSettings { MinimumLevel = LogLevel.Warning },
        };

        store.Save(expected);
        PawlandSettings actual = store.Load();

        Assert.Equal(expected.Version, actual.Version);
        Assert.Equal(expected.ThemeMode, actual.ThemeMode);
        Assert.Equal(expected.Startup.RunAtStartup, actual.Startup.RunAtStartup);
        Assert.Equal(expected.Startup.CloseToTray, actual.Startup.CloseToTray);
        Assert.Equal(expected.Island.PositionMode, actual.Island.PositionMode);
        Assert.Equal(expected.Island.DockEdge, actual.Island.DockEdge);
        Assert.Equal(expected.Island.SnapThresholdDip, actual.Island.SnapThresholdDip);
        Assert.Equal(expected.Island.WeatherCapsuleEnabled, actual.Island.WeatherCapsuleEnabled);
        Assert.Equal(expected.Island.AiQuotaCapsuleEnabled, actual.Island.AiQuotaCapsuleEnabled);
        Assert.Equal(expected.Island.X, actual.Island.X);
        Assert.Equal(expected.Island.Y, actual.Island.Y);
        Assert.Equal(expected.Diagnostics.MinimumLevel, actual.Diagnostics.MinimumLevel);
    }

    [Fact]
    public void Save_WritesDockEdgeAndAppearanceAsStrings()
    {
        var store = new JsonSettingsStore(_settingsPath);
        store.Save(new PawlandSettings
        {
            Island = new IslandSettings { DockEdge = IslandDockEdge.Bottom },
        });

        string json = File.ReadAllText(_settingsPath);

        Assert.Contains("\"bottom\"", json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"notchAttached\"", json, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(AppThemeMode.System)]
    [InlineData(AppThemeMode.Light)]
    [InlineData(AppThemeMode.Dark)]
    public void Save_ThenLoad_RoundTripsThemeModeAsString(AppThemeMode mode)
    {
        var store = new JsonSettingsStore(_settingsPath);
        store.Save(new PawlandSettings { ThemeMode = mode });

        string json = File.ReadAllText(_settingsPath);
        PawlandSettings actual = store.Load();

        Assert.Contains($"\"themeMode\": \"{mode}\"", json, StringComparison.Ordinal);
        Assert.Equal(mode, actual.ThemeMode);
    }

    [Fact]
    public void Load_WhenThemeModeOutOfRangeNumber_NormalizesToSystemWithoutQuarantining()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(_settingsPath, "{ \"version\": 1, \"themeMode\": 99 }");
        var store = new JsonSettingsStore(_settingsPath);

        PawlandSettings settings = store.Load();

        Assert.Equal(AppThemeMode.System, settings.ThemeMode);
        Assert.False(File.Exists(store.CorruptFilePath));
    }

    [Fact]
    public void Save_CreatesMissingDirectory()
    {
        string nestedPath = Path.Combine(_directory, "nested", "deeper", "settings.json");
        var store = new JsonSettingsStore(nestedPath);

        store.Save(PawlandSettings.CreateDefault());

        Assert.True(File.Exists(nestedPath));
    }

    [Fact]
    public void Save_WritesCamelCaseIndentedJson()
    {
        var store = new JsonSettingsStore(_settingsPath);

        store.Save(PawlandSettings.CreateDefault());

        string json = File.ReadAllText(_settingsPath);
        Assert.Contains("\"version\"", json, StringComparison.Ordinal);
        Assert.Contains("\"island\"", json, StringComparison.Ordinal);
        Assert.Contains("\"snapThresholdDip\"", json, StringComparison.Ordinal);
        Assert.Contains(Environment.NewLine, json, StringComparison.Ordinal);
    }

    [Fact]
    public void Save_DoesNotLeaveTemporaryFilesBehind()
    {
        var store = new JsonSettingsStore(_settingsPath);

        store.Save(PawlandSettings.CreateDefault());
        store.Save(new PawlandSettings { Startup = new StartupSettings { CloseToTray = false } });

        string[] files = Directory.GetFiles(_directory);
        Assert.Equal(2, files.Length);
        Assert.Contains(_settingsPath, files);
        Assert.Contains(store.BackupFilePath, files);
        Assert.DoesNotContain(files, path => path.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Save_WhenFileExists_KeepsPreviousContentAsBackup()
    {
        var store = new JsonSettingsStore(_settingsPath);
        store.Save(new PawlandSettings { Startup = new StartupSettings { CloseToTray = false } });

        store.Save(new PawlandSettings { Startup = new StartupSettings { CloseToTray = true } });

        Assert.True(File.Exists(store.BackupFilePath));
        PawlandSettings? backup = JsonSerializer.Deserialize<PawlandSettings>(
            File.ReadAllText(store.BackupFilePath),
            ReadOptions);
        Assert.NotNull(backup);
        Assert.False(backup.Startup.CloseToTray);
    }

    [Fact]
    public void Load_WhenJsonCorrupt_ReturnsDefaultsAndQuarantinesFile()
    {
        Directory.CreateDirectory(_directory);
        const string broken = "{ \"startup\": { \"closeToTray\": tru }";
        File.WriteAllText(_settingsPath, broken);
        var store = new JsonSettingsStore(_settingsPath);

        PawlandSettings settings = store.Load();

        Assert.True(settings.Startup.CloseToTray);
        Assert.False(File.Exists(_settingsPath));
        Assert.True(File.Exists(store.CorruptFilePath));
        Assert.Equal(broken, File.ReadAllText(store.CorruptFilePath));
    }

    [Fact]
    public void Load_WhenJsonCorrupt_UsesBackupInsteadOfDefaults()
    {
        var store = new JsonSettingsStore(_settingsPath);
        store.Save(new PawlandSettings { Startup = new StartupSettings { CloseToTray = false } });
        store.Save(new PawlandSettings { Startup = new StartupSettings { CloseToTray = true } });
        File.WriteAllText(_settingsPath, "not json at all");

        PawlandSettings settings = store.Load();

        Assert.False(settings.Startup.CloseToTray);
        Assert.True(File.Exists(store.CorruptFilePath));
    }

    [Fact]
    public void Load_WhenFileEmpty_ReturnsDefaults()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(_settingsPath, string.Empty);
        var store = new JsonSettingsStore(_settingsPath);

        PawlandSettings settings = store.Load();

        Assert.Equal(PawlandSettings.CurrentVersion, settings.Version);
        Assert.NotNull(settings.Island);
    }

    [Fact]
    public void Load_WhenFieldsMissing_FillsThemWithDefaults()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(_settingsPath, "{ \"startup\": { \"closeToTray\": false } }");
        var store = new JsonSettingsStore(_settingsPath);

        PawlandSettings settings = store.Load();

        Assert.False(settings.Startup.CloseToTray);
        Assert.Equal(PawlandSettings.CurrentVersion, settings.Version);
        Assert.Equal(AppThemeMode.System, settings.ThemeMode);
        Assert.True(settings.Island.WeatherCapsuleEnabled);
        Assert.False(File.Exists(store.CorruptFilePath));
    }

    [Fact]
    public void Load_WhenFileHasLegacyOrUnknownFields_IgnoresThem()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(
            _settingsPath,
            """
            {
              "version": 1,
              "pet": { "visible": false, "futureColor": "mocha" },
              "island": { "appearance": "FloatingCapsule", "edgeMarginDip": 12.0, "weatherCapsuleEnabled": false },
              "futureSection": { "enabled": true }
            }
            """);
        var store = new JsonSettingsStore(_settingsPath);

        PawlandSettings settings = store.Load();

        Assert.False(settings.Island.WeatherCapsuleEnabled);
        Assert.False(File.Exists(store.CorruptFilePath));
    }

    [Fact]
    public void Load_WhenLegacyFloatingCapsuleInFreeMode_MapsToFloatingIsland()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(
            _settingsPath,
            """
            {
              "version": 1,
              "island": {
                "positionMode": "Free",
                "appearance": "FloatingCapsule",
                "x": 240.0,
                "y": 160.0
              }
            }
            """);
        var store = new JsonSettingsStore(_settingsPath);

        PawlandSettings settings = store.Load();

        Assert.Equal(IslandPositionMode.Free, settings.Island.PositionMode);
        Assert.Equal(IslandAppearance.FloatingIsland, settings.Island.Appearance);
        Assert.Equal(240.0, settings.Island.X);
        Assert.Equal(160.0, settings.Island.Y);
        Assert.False(File.Exists(store.CorruptFilePath));
    }

    [Fact]
    public void Load_WhenSectionsAreNull_ProducesDefaultSections()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(
            _settingsPath,
            """
            {
              "version": 1,
              "startup": null,
              "island": null
            }
            """);
        var store = new JsonSettingsStore(_settingsPath);

        PawlandSettings settings = store.Load();

        Assert.NotNull(settings.Startup);
        Assert.NotNull(settings.Island);
        Assert.True(settings.Startup.CloseToTray);
    }

    [Fact]
    public void Load_WhenValueHasWrongType_ReturnsDefaults()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(_settingsPath, "{ \"startup\": { \"closeToTray\": \"yes\" } }");
        var store = new JsonSettingsStore(_settingsPath);

        PawlandSettings settings = store.Load();

        Assert.True(settings.Startup.CloseToTray);
        Assert.True(File.Exists(store.CorruptFilePath));
    }

    [Fact]
    public void Load_KeepsNewerVersionAndNormalizesInvalidOne()
    {
        Directory.CreateDirectory(_directory);
        var store = new JsonSettingsStore(_settingsPath);

        File.WriteAllText(_settingsPath, "{ \"version\": 7 }");
        Assert.Equal(7, store.Load().Version);

        File.WriteAllText(_settingsPath, "{ \"version\": 0 }");
        Assert.Equal(PawlandSettings.CurrentVersion, store.Load().Version);
    }

    [Fact]
    public void Load_WhenPrimaryCorrupt_RestoresBackupToPrimaryFile()
    {
        var store = new JsonSettingsStore(_settingsPath);
        store.Save(new PawlandSettings { Startup = new StartupSettings { CloseToTray = false } });
        store.Save(new PawlandSettings { Startup = new StartupSettings { CloseToTray = true } });
        File.WriteAllText(_settingsPath, "{ \"startup\": oops }");

        PawlandSettings recovered = store.Load();

        // 备份里是上一份内容（关闭窗口退出），恢复后要能活到下次启动，而不是只活在本次会话。
        Assert.False(recovered.Startup.CloseToTray);
        Assert.True(File.Exists(_settingsPath));
        Assert.False(store.Load().Startup.CloseToTray);
        Assert.True(File.Exists(store.CorruptFilePath));
    }

    [Fact]
    public void Load_WhenFileLocked_FallsBackToDefaultsWithoutQuarantiningOrOverwriting()
    {
        var store = new JsonSettingsStore(_settingsPath);
        store.Save(new PawlandSettings { Startup = new StartupSettings { CloseToTray = false } });

        using (new FileStream(_settingsPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            PawlandSettings fallback = store.Load();

            // 读不到主文件又没有备份时回默认值，不能沿用文件里的 false，也不能把文件判成损坏。
            Assert.True(fallback.Startup.CloseToTray);
            Assert.False(File.Exists(store.CorruptFilePath));
            Assert.True(File.Exists(_settingsPath));
        }

        // 占用释放后仍读到原来的内容，说明锁期间没有动过文件。
        Assert.False(store.Load().Startup.CloseToTray);
    }

    [Fact]
    public void SaveAndLoad_UnderConcurrency_StayConsistent()
    {
        var store = new JsonSettingsStore(_settingsPath);
        store.Save(PawlandSettings.CreateDefault());

        Parallel.For(0, 40, index =>
        {
            store.Save(new PawlandSettings { Startup = new StartupSettings { CloseToTray = index % 2 == 0 } });
            PawlandSettings loaded = store.Load();
            Assert.NotNull(loaded.Startup);
        });

        PawlandSettings final = store.Load();
        Assert.Equal(PawlandSettings.CurrentVersion, final.Version);
        Assert.DoesNotContain(
            Directory.GetFiles(_directory),
            path => path.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Constructor_RejectsEmptyPath()
    {
        Assert.Throws<ArgumentException>(() => new JsonSettingsStore(" "));
        Assert.Throws<ArgumentNullException>(() => new JsonSettingsStore(null!));
    }

    [Fact]
    public void Save_RejectsNullSettings()
    {
        var store = new JsonSettingsStore(_settingsPath);

        Assert.Throws<ArgumentNullException>(() => store.Save(null!));
    }
}
