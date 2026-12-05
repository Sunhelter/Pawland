using Pawland.Core.Diagnostics;
using Pawland.Core.Settings;

namespace Pawland.Tests;

/// <summary>
/// 日志保留配置的默认值、JSON 往返、旧版配置兼容与非法值钳位（ADR-0005）。
/// 每个测试使用独立临时目录，不触碰用户的 <c>%APPDATA%</c>。
/// </summary>
public sealed class DiagnosticsSettingsTests : IDisposable
{
    private readonly string _directory;
    private readonly string _settingsPath;

    public DiagnosticsSettingsTests()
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
    public void CreateDefault_UsesRetentionDefaults()
    {
        DiagnosticsSettings diagnostics = PawlandSettings.CreateDefault().Diagnostics;

        Assert.Equal(LogLevel.Error, diagnostics.MinimumLevel);
        Assert.Equal(20, diagnostics.MaxSizeValue);
        Assert.Equal(LogSizeUnit.MB, diagnostics.MaxSizeUnit);
        Assert.Equal(30, diagnostics.RetentionValue);
        Assert.Equal(LogRetentionUnit.Days, diagnostics.RetentionUnit);
        Assert.Equal(20L * 1024 * 1024, diagnostics.ToRetentionPolicy().CapacityBytes);
    }

    [Fact]
    public void Save_ThenLoad_RoundTripsRetentionSettings()
    {
        var store = new JsonSettingsStore(_settingsPath);
        var expected = new PawlandSettings
        {
            Diagnostics = new DiagnosticsSettings
            {
                MinimumLevel = LogLevel.Debug,
                MaxSizeValue = 3,
                MaxSizeUnit = LogSizeUnit.GB,
                RetentionValue = 6,
                RetentionUnit = LogRetentionUnit.Months,
            },
        };

        store.Save(expected);
        PawlandSettings actual = store.Load();

        Assert.Equal(LogLevel.Debug, actual.Diagnostics.MinimumLevel);
        Assert.Equal(3, actual.Diagnostics.MaxSizeValue);
        Assert.Equal(LogSizeUnit.GB, actual.Diagnostics.MaxSizeUnit);
        Assert.Equal(6, actual.Diagnostics.RetentionValue);
        Assert.Equal(LogRetentionUnit.Months, actual.Diagnostics.RetentionUnit);
    }

    [Fact]
    public void Save_WritesRetentionEnumsAsNames()
    {
        var store = new JsonSettingsStore(_settingsPath);
        store.Save(new PawlandSettings
        {
            Diagnostics = new DiagnosticsSettings { MaxSizeUnit = LogSizeUnit.GB, RetentionUnit = LogRetentionUnit.Years },
        });

        string json = File.ReadAllText(_settingsPath);

        // 手改配置时不必记枚举序号：枚举按名字落盘（UseStringEnumConverter）。
        Assert.Contains("\"GB\"", json, StringComparison.Ordinal);
        Assert.Contains("\"Years\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_FillsRetentionDefaultsWhenOldSettingsLackTheFields()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(
            _settingsPath,
            """
            {
              "version": 1,
              "diagnostics": {
                "minimumLevel": "Warning"
              }
            }
            """);
        var store = new JsonSettingsStore(_settingsPath);

        DiagnosticsSettings diagnostics = store.Load().Diagnostics;

        Assert.Equal(LogLevel.Warning, diagnostics.MinimumLevel);
        Assert.Equal(20, diagnostics.MaxSizeValue);
        Assert.Equal(LogSizeUnit.MB, diagnostics.MaxSizeUnit);
        Assert.Equal(30, diagnostics.RetentionValue);
        Assert.Equal(LogRetentionUnit.Days, diagnostics.RetentionUnit);
    }

    [Fact]
    public void Load_FillsRetentionDefaultsWhenDiagnosticsGroupIsMissing()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(_settingsPath, """{ "version": 1 }""");
        var store = new JsonSettingsStore(_settingsPath);

        DiagnosticsSettings diagnostics = store.Load().Diagnostics;

        Assert.Equal(LogLevel.Error, diagnostics.MinimumLevel);
        Assert.Equal(20, diagnostics.MaxSizeValue);
        Assert.Equal(30, diagnostics.RetentionValue);
    }

    [Fact]
    public void Load_ClampsIllegalRetentionValues()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(
            _settingsPath,
            """
            {
              "diagnostics": {
                "minimumLevel": 99,
                "maxSizeValue": -5,
                "maxSizeUnit": 42,
                "retentionValue": 999999,
                "retentionUnit": 77
              }
            }
            """);
        var store = new JsonSettingsStore(_settingsPath);

        DiagnosticsSettings diagnostics = store.Load().Diagnostics;

        Assert.Equal(LogLevel.Error, diagnostics.MinimumLevel);
        Assert.Equal(RetentionPolicy.DefaultMaxSizeValue, diagnostics.MaxSizeValue);
        Assert.Equal(LogSizeUnit.MB, diagnostics.MaxSizeUnit);
        // 未定义的单位退回天，数值钳到按天计的期限上限。
        Assert.Equal(RetentionPolicy.MaxRetentionDays, diagnostics.RetentionValue);
        Assert.Equal(LogRetentionUnit.Days, diagnostics.RetentionUnit);
    }

    [Fact]
    public void Load_ClampsOverflowingCapacityValue()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(
            _settingsPath,
            """
            {
              "diagnostics": {
                "maxSizeValue": 2147483647,
                "maxSizeUnit": "GB"
              }
            }
            """);
        var store = new JsonSettingsStore(_settingsPath);

        DiagnosticsSettings diagnostics = store.Load().Diagnostics;

        Assert.Equal(RetentionPolicy.MaxSizeValueLimit, diagnostics.MaxSizeValue);
        Assert.True(diagnostics.ToRetentionPolicy().CapacityBytes > 0);
    }

    [Fact]
    public void Normalize_KeepsRetentionUnitCapsPerUnit()
    {
        // 按年计的期限上限远小于按天计，钳位必须按单位分别计算。
        Assert.Equal(
            RetentionPolicy.MaxRetentionYears,
            new RetentionPolicy(20, LogSizeUnit.MB, int.MaxValue, LogRetentionUnit.Years).Normalized().RetentionValue);

        Assert.Equal(
            RetentionPolicy.MaxRetentionMonths,
            new RetentionPolicy(20, LogSizeUnit.MB, int.MaxValue, LogRetentionUnit.Months).Normalized().RetentionValue);
    }
}
