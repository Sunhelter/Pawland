using System.Reflection;
using Pawland.Core.Settings;

namespace Pawland.Tests;

/// <summary>
/// 桥接端口配置的测试（ADR-0008）：默认值、序列化往返、旧版配置兼容与非法值回退。
/// 每个测试使用独立临时目录，不触碰用户的 <c>%APPDATA%</c>。
/// </summary>
public sealed class QuotaBridgeSettingsTests : IDisposable
{
    private readonly string _directory;
    private readonly string _settingsPath;

    public QuotaBridgeSettingsTests()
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
    public void CreateDefault_UsesLoopbackBridgePort()
    {
        AiQuotaSettings quota = PawlandSettings.CreateDefault().Island.AiQuota;

        Assert.Equal(AppBuildProfile.Current.DefaultBridgePort, AiQuotaSettings.DefaultBridgePort);
        Assert.Equal(1024, AiQuotaSettings.MinBridgePort);
        Assert.Equal(65535, AiQuotaSettings.MaxBridgePort);
        Assert.Equal(AppBuildProfile.Current.DefaultBridgePort, quota.BridgePort);
    }

    [Fact]
    public void Save_ThenLoad_RoundTripsBridgePort()
    {
        var store = new JsonSettingsStore(_settingsPath);
        var expected = new PawlandSettings
        {
            Island = new IslandSettings
            {
                AiQuota = new AiQuotaSettings { BridgePort = 20000 },
            },
        };

        store.Save(expected);
        PawlandSettings actual = store.Load();

        Assert.Equal(20000, actual.Island.AiQuota.BridgePort);
    }

    [Fact]
    public void Load_LegacyJsonWithoutBridgePort_FallsBackToDefault()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(
            _settingsPath,
            """
            {
              "island": {
                "aiQuota": {
                  "geminiWebEnabled": true,
                  "staggeredPollIntervalMinutes": 3
                }
              }
            }
            """);

        PawlandSettings settings = new JsonSettingsStore(_settingsPath).Load();

        Assert.Equal(AiQuotaSettings.DefaultBridgePort, settings.Island.AiQuota.BridgePort);
        Assert.True(settings.Island.AiQuota.GeminiWebEnabled);
        Assert.Equal(3, settings.Island.AiQuota.StaggeredPollIntervalMinutes);
    }

    [Theory]
    [InlineData(80)]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(70000)]
    public void Load_InvalidBridgePort_FallsBackToDefault(int invalidPort)
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(
            _settingsPath,
            $$"""
              {
                "island": {
                  "aiQuota": {
                    "bridgePort": {{invalidPort}}
                  }
                }
              }
              """);

        PawlandSettings settings = new JsonSettingsStore(_settingsPath).Load();

        Assert.Equal(AiQuotaSettings.DefaultBridgePort, settings.Island.AiQuota.BridgePort);
    }

    [Theory]
    [InlineData(AiQuotaSettings.MinBridgePort)]
    [InlineData(19821)]
    [InlineData(AiQuotaSettings.MaxBridgePort)]
    public void Normalize_KeepsPortsInsideRange(int port)
    {
        var quota = new AiQuotaSettings { BridgePort = port };

        InvokeNormalize(quota);

        Assert.Equal(port, quota.BridgePort);
    }

    [Theory]
    [InlineData(int.MinValue)]
    [InlineData(int.MaxValue)]
    public void Normalize_ExtremePorts_FallBackToDefault(int port)
    {
        var quota = new AiQuotaSettings { BridgePort = port };

        InvokeNormalize(quota);

        Assert.Equal(AiQuotaSettings.DefaultBridgePort, quota.BridgePort);
    }

    /// <summary>直接调用内部的 <c>Normalize</c>，覆盖反序列化之外的边界值。</summary>
    private static void InvokeNormalize(AiQuotaSettings settings)
        => typeof(AiQuotaSettings)
            .GetMethod("Normalize", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(settings, null);
}
