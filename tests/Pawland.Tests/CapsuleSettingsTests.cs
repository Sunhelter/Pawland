using Pawland.Core.Capsules;
using Pawland.Core.Security;
using Pawland.Core.Settings;

namespace Pawland.Tests;

/// <summary>
/// 胶囊相关配置的默认值、往返序列化、旧版兼容与边界裁剪（ADR-0005 / ADR-0007）。
/// 每个测试使用独立临时目录，不触碰用户的 `%APPDATA%`。
/// </summary>
public sealed class CapsuleSettingsTests : IDisposable
{
    private readonly string _directory;
    private readonly string _settingsPath;

    public CapsuleSettingsTests()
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
    public void CreateDefault_WeatherUsesOpenMeteoAndAutoLocation()
    {
        PawlandSettings settings = PawlandSettings.CreateDefault();

        WeatherSettings weather = settings.Island.Weather;
        Assert.Equal(WeatherProviderKind.OpenMeteo, weather.Provider);
        Assert.Equal(WeatherLocationMode.Auto, weather.LocationMode);
        Assert.Equal(WeatherSettings.DefaultRefreshIntervalMinutes, weather.RefreshIntervalMinutes);
        Assert.Equal(string.Empty, weather.RegionCode);
        Assert.Equal(string.Empty, weather.Province);
        Assert.Equal(string.Empty, weather.City);
        Assert.Equal(string.Empty, weather.District);
        Assert.Equal(string.Empty, weather.QWeatherHost);
        Assert.False(weather.HasManualRegion);
        Assert.Null(weather.ToRegion());
    }

    [Fact]
    public void CreateDefault_AiQuotaHasNoSources()
    {
        PawlandSettings settings = PawlandSettings.CreateDefault();

        AiQuotaSettings quota = settings.Island.AiQuota;

        // 没有接入任何账号：设置页「已接入账号」初始为空，添加账号后才开始刷新。
        Assert.False(quota.GeminiWebEnabled);
        Assert.False(quota.WorkBuddyEnabled);
        Assert.False(quota.OpenCodeGoEnabled);
        Assert.False(quota.AntigravityWebEnabled);
        Assert.False(quota.DeepSeekWebEnabled);
        Assert.False(quota.StitchWebEnabled);
        Assert.Empty(quota.AccountLabels);
        Assert.Equal(AiQuotaSettings.DefaultRefreshIntervalMinutes, quota.RefreshIntervalMinutes);
        Assert.Equal(AiQuotaSettings.DefaultBridgePort, quota.BridgePort);
    }

    [Fact]
    public void Save_ThenLoad_RoundTripsCapsuleSettings()
    {
        var store = new JsonSettingsStore(_settingsPath);
        var expected = new PawlandSettings
        {
            Island = new IslandSettings
            {
                Weather = new WeatherSettings
                {
                    Provider = WeatherProviderKind.QWeather,
                    LocationMode = WeatherLocationMode.Manual,
                    RegionCode = "330106",
                    Province = "浙江省",
                    City = "杭州市",
                    District = "西湖区",
                    QWeatherHost = "abc123.qweatherapi.com",
                    RefreshIntervalMinutes = 30,
                },
                AiQuota = new AiQuotaSettings
                {
                    BridgePort = 19999,
                    GeminiWebEnabled = false,
                    WorkBuddyEnabled = false,
                    OpenCodeGoEnabled = true,
                    AntigravityWebEnabled = true,
                    StitchWebEnabled = true,
                    RefreshIntervalMinutes = 15,
                },
            },
        };

        store.Save(expected);
        PawlandSettings actual = store.Load();

        Assert.Equal(WeatherProviderKind.QWeather, actual.Island.Weather.Provider);
        Assert.Equal(WeatherLocationMode.Manual, actual.Island.Weather.LocationMode);
        Assert.Equal("330106", actual.Island.Weather.RegionCode);
        Assert.Equal("浙江省", actual.Island.Weather.Province);
        Assert.Equal("杭州市", actual.Island.Weather.City);
        Assert.Equal("西湖区", actual.Island.Weather.District);
        Assert.Equal("浙江省 杭州市 西湖区", actual.Island.Weather.ToRegion()!.FullName);
        Assert.Equal("abc123.qweatherapi.com", actual.Island.Weather.QWeatherHost);
        Assert.Equal(30, actual.Island.Weather.RefreshIntervalMinutes);

        Assert.Equal(19999, actual.Island.AiQuota.BridgePort);
        Assert.False(actual.Island.AiQuota.GeminiWebEnabled);
        Assert.False(actual.Island.AiQuota.WorkBuddyEnabled);
        Assert.True(actual.Island.AiQuota.OpenCodeGoEnabled);
        Assert.True(actual.Island.AiQuota.AntigravityWebEnabled);
        Assert.True(actual.Island.AiQuota.StitchWebEnabled);
        Assert.Equal(15, actual.Island.AiQuota.RefreshIntervalMinutes);
    }

    [Fact]
    public void Save_WritesCapsuleEnumsAsStrings()
    {
        var store = new JsonSettingsStore(_settingsPath);
        store.Save(new PawlandSettings
        {
            Island = new IslandSettings
            {
                Weather = new WeatherSettings { Provider = WeatherProviderKind.QWeather },
                AiQuota = new AiQuotaSettings { CarouselMode = AiQuotaCarouselMode.Timed },
            },
        });

        string json = File.ReadAllText(_settingsPath);

        // 手改配置时不必记枚举序号，计算属性不写入配置文件。
        Assert.Contains("\"qWeather\"", json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"timed\"", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("hasManualRegion", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Load_LegacyJsonWithoutCapsuleSettings_FillsDefaults()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(
            _settingsPath,
            """
            {
              "version": 1,
              "island": { "weatherCapsuleEnabled": false, "aiQuotaCapsuleEnabled": true }
            }
            """);
        var store = new JsonSettingsStore(_settingsPath);

        PawlandSettings settings = store.Load();

        Assert.False(settings.Island.WeatherCapsuleEnabled);
        Assert.Equal(WeatherProviderKind.OpenMeteo, settings.Island.Weather.Provider);
        Assert.Equal(AiQuotaSettings.DefaultBridgePort, settings.Island.AiQuota.BridgePort);
        Assert.False(File.Exists(store.CorruptFilePath));
    }

    [Fact]
    public void Load_LegacyAiQuotaWithBrowserFields_IgnoresRemovedFields()
    {
        // 历史版本配置中的未知字段必须被忽略并无损加载，不得判定为配置损坏。
        Directory.CreateDirectory(_directory);
        File.WriteAllText(
            _settingsPath,
            """
            {
              "version": 1,
              "island": {
                "aiQuota": {
                  "browser": "chrome",
                  "userDataDirectory": "D:////ChromeProfile",
                  "geminiWebEnabled": true,
                  "openCodeGoEnabled": true,
                  "bridgePort": 19999,
                  "refreshIntervalMinutes": 9
                }
              }
            }
            """);
        var store = new JsonSettingsStore(_settingsPath);

        PawlandSettings settings = store.Load();

        Assert.True(settings.Island.AiQuota.GeminiWebEnabled);
        Assert.True(settings.Island.AiQuota.OpenCodeGoEnabled);
        Assert.Equal(19999, settings.Island.AiQuota.BridgePort);
        Assert.Equal(9, settings.Island.AiQuota.RefreshIntervalMinutes);
        Assert.False(File.Exists(store.CorruptFilePath));
    }

    [Fact]
    public void AttachedProviders_MigrateEnabledSourcesOnLoad()
    {
        // 旧配置没有 attachedProviders：已启用的来源要自动补进清单，关掉开关后卡片才不会消失。
        Directory.CreateDirectory(_directory);
        File.WriteAllText(
            _settingsPath,
            """
            {
              "version": 1,
              "island": { "aiQuota": { "geminiWebEnabled": true, "deepSeekWebEnabled": true } }
            }
            """);
        var store = new JsonSettingsStore(_settingsPath);

        AiQuotaSettings quota = store.Load().Island.AiQuota;

        Assert.True(quota.IsProviderAttached(AiQuotaProviderKind.GeminiWeb));
        Assert.True(quota.IsProviderAttached(AiQuotaProviderKind.DeepSeekWeb));
        Assert.False(quota.IsProviderAttached(AiQuotaProviderKind.WorkBuddy));
        Assert.False(quota.IsProviderAttached(AiQuotaProviderKind.OpenCodeGo));
    }

    [Fact]
    public void AttachedProviders_SurviveDisabledAndDropOnDetach()
    {
        var store = new JsonSettingsStore(_settingsPath);
        var settings = new PawlandSettings();
        AiQuotaSettings quota = settings.Island.AiQuota;

        Assert.True(quota.AttachProvider(AiQuotaProviderKind.WorkBuddy));
        Assert.False(quota.AttachProvider(AiQuotaProviderKind.WorkBuddy));
        quota.SetProviderEnabled(AiQuotaProviderKind.WorkBuddy, true);
        quota.SetProviderEnabled(AiQuotaProviderKind.WorkBuddy, false);

        store.Save(settings);
        PawlandSettings reloadedRoot = store.Load();
        AiQuotaSettings reloaded = reloadedRoot.Island.AiQuota;

        // 关掉开关只是暂停更新：来源仍在已接入清单里。
        Assert.False(reloaded.IsProviderEnabled(AiQuotaProviderKind.WorkBuddy));
        Assert.True(reloaded.IsProviderAttached(AiQuotaProviderKind.WorkBuddy));

        Assert.True(reloaded.DetachProvider(AiQuotaProviderKind.WorkBuddy));
        store.Save(reloadedRoot);
        Assert.False(store.Load().Island.AiQuota.IsProviderAttached(AiQuotaProviderKind.WorkBuddy));
    }

    [Fact]
    public void Load_LegacyJsonWithoutStitchField_DefaultsToDisabled()
    {
        // Stitch 是 PR A 新增的来源：旧 settings.json 没有这个字段，必须无损加载并按「未接入」处理。
        Directory.CreateDirectory(_directory);
        File.WriteAllText(
            _settingsPath,
            """
            {
              "version": 1,
              "island": {
                "aiQuota": {
                  "geminiWebEnabled": true,
                  "antigravityWebEnabled": true,
                  "attachedProviders": ["GeminiWeb", "AntigravityWeb"]
                }
              }
            }
            """);
        var store = new JsonSettingsStore(_settingsPath);

        AiQuotaSettings quota = store.Load().Island.AiQuota;

        Assert.False(quota.StitchWebEnabled);
        Assert.False(quota.IsProviderEnabled(AiQuotaProviderKind.StitchWeb));
        Assert.False(quota.IsProviderAttached(AiQuotaProviderKind.StitchWeb));
        Assert.True(quota.IsProviderEnabled(AiQuotaProviderKind.GeminiWeb));
        Assert.False(File.Exists(store.CorruptFilePath));
    }

    [Fact]
    public void GoogleHelpers_TrackAttachedAndEnabledSubProviders()
    {
        var quota = new AiQuotaSettings();

        Assert.False(quota.HasAnyAttachedGoogleProvider());
        Assert.False(quota.HasAnyEnabledGoogleProvider());

        quota.AttachProvider(AiQuotaProviderKind.GeminiWeb);
        quota.SetProviderEnabled(AiQuotaProviderKind.GeminiWeb, true);

        Assert.True(quota.HasAnyAttachedGoogleProvider());
        Assert.True(quota.HasAnyEnabledGoogleProvider());

        quota.SetProviderEnabled(AiQuotaProviderKind.GeminiWeb, false);
        Assert.True(quota.HasAnyAttachedGoogleProvider());
        Assert.False(quota.HasAnyEnabledGoogleProvider());

        // 非 Google 来源不影响家族判定。
        quota.AttachProvider(AiQuotaProviderKind.WorkBuddy);
        quota.SetProviderEnabled(AiQuotaProviderKind.WorkBuddy, true);
        Assert.False(quota.HasAnyEnabledGoogleProvider());
    }

    [Fact]
    public void SetGoogleProvidersEnabled_OnlyTouchesAttachedSubProviders()
    {
        var quota = new AiQuotaSettings();
        quota.AttachProvider(AiQuotaProviderKind.GeminiWeb);
        quota.AttachProvider(AiQuotaProviderKind.StitchWeb);

        // Antigravity 没添加过：总开关不该把它悄悄启起来。
        Assert.True(quota.SetGoogleProvidersEnabled(true));
        Assert.True(quota.GeminiWebEnabled);
        Assert.True(quota.StitchWebEnabled);
        Assert.False(quota.AntigravityWebEnabled);

        Assert.True(quota.SetGoogleProvidersEnabled(false));
        Assert.False(quota.GeminiWebEnabled);
        Assert.False(quota.StitchWebEnabled);

        // 已经是目标状态时不再算改动。
        Assert.False(quota.SetGoogleProvidersEnabled(false));
    }

    [Fact]
    public void GoogleLabel_ReadsLegacyPerProviderLabelAndWritesSharedKey()
    {
        var store = new JsonSettingsStore(_settingsPath);
        var settings = new PawlandSettings();

        // 旧配置只把备注写在一张 Gemini 卡上：聚合卡片要能直接沿用。
        settings.Island.AiQuota.SetAccountLabel(AiQuotaProviderKind.GeminiWeb, "主力号");
        Assert.Equal("主力号", settings.Island.AiQuota.GetGoogleAccountLabel());

        settings.Island.AiQuota.SetGoogleAccountLabel("家庭号");
        Assert.Equal("家庭号", settings.Island.AiQuota.GetGoogleAccountLabel());
        Assert.Equal(string.Empty, settings.Island.AiQuota.GetAccountLabel(AiQuotaProviderKind.GeminiWeb));
        Assert.True(settings.Island.AiQuota.AccountLabels.ContainsKey(AiQuotaSettings.GoogleAccountLabelKey));

        store.Save(settings);
        AiQuotaSettings reloaded = store.Load().Island.AiQuota;
        Assert.Equal("家庭号", reloaded.GetGoogleAccountLabel());

        // 清空共享备注后不再回落到任何子产品备注。
        reloaded.SetGoogleAccountLabel("  ");
        Assert.Equal(string.Empty, reloaded.GetGoogleAccountLabel());
        Assert.False(reloaded.AccountLabels.ContainsKey(AiQuotaSettings.GoogleAccountLabelKey));
    }

    [Fact]
    public void DetachAllGoogleProviders_ClearsFlagsAttachmentAndLabels()
    {
        var quota = new AiQuotaSettings();

        foreach (AiQuotaProviderKind kind in AiQuotaSettingsText.GoogleProviders)
        {
            quota.AttachProvider(kind);
            quota.SetProviderEnabled(kind, true);
            quota.SetAccountLabel(kind, "备用号");
        }

        quota.SetGoogleAccountLabel("家庭号");

        Assert.True(quota.DetachAllGoogleProviders());

        foreach (AiQuotaProviderKind kind in AiQuotaSettingsText.GoogleProviders)
        {
            Assert.False(quota.IsProviderEnabled(kind));
            Assert.False(quota.IsProviderAttached(kind));
            Assert.Equal(string.Empty, quota.GetAccountLabel(kind));
        }

        Assert.Equal(string.Empty, quota.GetGoogleAccountLabel());
        Assert.False(quota.HasAnyAttachedGoogleProvider());

        // 都已经清理干净：再调一次不再算改动。
        Assert.False(quota.DetachAllGoogleProviders());
    }

    [Fact]
    public void Load_WhenCapsuleSectionsAreNull_UsesDefaults()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(
            _settingsPath,
            """
            {
              "version": 1,
              "island": { "weather": null, "aiQuota": null }
            }
            """);
        var store = new JsonSettingsStore(_settingsPath);

        PawlandSettings settings = store.Load();

        Assert.NotNull(settings.Island.Weather);
        Assert.NotNull(settings.Island.AiQuota);
        Assert.Equal(WeatherSettings.DefaultRefreshIntervalMinutes, settings.Island.Weather.RefreshIntervalMinutes);
        Assert.Equal(AiQuotaSettings.DefaultRefreshIntervalMinutes, settings.Island.AiQuota.RefreshIntervalMinutes);
    }

    [Fact]
    public void Load_ClampsRefreshIntervals()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(
            _settingsPath,
            """
            {
              "island": {
                "weather": { "refreshIntervalMinutes": 0 },
                "aiQuota": { "refreshIntervalMinutes": 9999 }
              }
            }
            """);
        var store = new JsonSettingsStore(_settingsPath);

        PawlandSettings settings = store.Load();

        Assert.Equal(WeatherSettings.MinRefreshIntervalMinutes, settings.Island.Weather.RefreshIntervalMinutes);
        Assert.Equal(AiQuotaSettings.MaxRefreshIntervalMinutes, settings.Island.AiQuota.RefreshIntervalMinutes);
    }

    [Fact]
    public void Load_LegacyManualCoordinates_AreIgnoredAndFallBackToAuto()
    {
        // 旧配置只有地名与经纬度：未知字段必须被忽略、不触发损坏隔离，手动模式因缺区划退回自动定位。
        Directory.CreateDirectory(_directory);
        File.WriteAllText(
            _settingsPath,
            """
            {
              "island": {
                "weather": {
                  "locationMode": "manual",
                  "cityName": "不存在的地方",
                  "latitude": 100.0,
                  "longitude": 200.0,
                  "timeZone": "Asia/Shanghai"
                }
              }
            }
            """);
        var store = new JsonSettingsStore(_settingsPath);

        PawlandSettings settings = store.Load();

        Assert.Equal(WeatherLocationMode.Auto, settings.Island.Weather.LocationMode);
        Assert.False(settings.Island.Weather.HasManualRegion);
        Assert.Null(settings.Island.Weather.ToRegion());
        Assert.False(File.Exists(store.CorruptFilePath));
    }

    [Fact]
    public void Load_KeepsCompleteManualRegionAndTrimsFields()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(
            _settingsPath,
            """
            {
              "island": {
                "weather": {
                  "locationMode": "manual",
                  "regionCode": " 330106 ",
                  "province": " 浙江省 ",
                  "city": " 杭州市 ",
                  "district": " 西湖区 "
                }
              }
            }
            """);
        var store = new JsonSettingsStore(_settingsPath);

        PawlandSettings settings = store.Load();

        WeatherSettings weather = settings.Island.Weather;
        Assert.Equal(WeatherLocationMode.Manual, weather.LocationMode);
        Assert.Equal("330106", weather.RegionCode);
        Assert.Equal("浙江省", weather.Province);
        Assert.Equal("杭州市", weather.City);
        Assert.Equal("西湖区", weather.District);
        Assert.Equal("浙江省 杭州市 西湖区", weather.ToRegion()!.FullName);
    }

    [Fact]
    public void Load_WhenManualRegionIsIncomplete_FallsBackToAuto()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(
            _settingsPath,
            """
            {
              "island": {
                "weather": {
                  "locationMode": "manual",
                  "regionCode": "330106",
                  "province": "",
                  "city": "",
                  "district": ""
                }
              }
            }
            """);
        var store = new JsonSettingsStore(_settingsPath);

        PawlandSettings settings = store.Load();

        Assert.Equal(WeatherLocationMode.Auto, settings.Island.Weather.LocationMode);
        Assert.False(settings.Island.Weather.HasManualRegion);
    }

    [Fact]
    public void Load_UndefinedEnumNumbers_FallBackToDefaults()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(
            _settingsPath,
            """
            {
              "island": {
                "weather": { "provider": 99, "locationMode": 42 },
                "aiQuota": { "carouselMode": 99 }
              }
            }
            """);
        var store = new JsonSettingsStore(_settingsPath);

        PawlandSettings settings = store.Load();

        Assert.Equal(WeatherProviderKind.OpenMeteo, settings.Island.Weather.Provider);
        Assert.Equal(WeatherLocationMode.Auto, settings.Island.Weather.LocationMode);
        Assert.Equal(AiQuotaCarouselMode.OnLatestRefresh, settings.Island.AiQuota.CarouselMode);
        Assert.Equal(AiQuotaSettings.DefaultBridgePort, settings.Island.AiQuota.BridgePort);
    }

    [Fact]
    public void PawlandPaths_ExposeCredentialsAndCacheDirectories()
    {
        string expectedCredentials = Path.Combine(PawlandPaths.SettingsDirectory, "credentials");
        string expectedCache = Path.Combine(PawlandPaths.SettingsDirectory, "cache");

        Assert.Equal(expectedCredentials, PawlandPaths.CredentialsDirectory);
        Assert.Equal(expectedCache, PawlandPaths.CacheDirectory);
    }

    [Fact]
    public void SecretStore_RoundTripsUtf8AndBytesBySlot()
    {
        var store = new InMemorySecretStore();

        Assert.Null(store.ReadString(SecretSlots.QWeatherKey));

        store.WriteString(SecretSlots.QWeatherKey, "密钥-key");
        Assert.Equal("密钥-key", store.ReadString(SecretSlots.QWeatherKey));

        store.Write(SecretSlots.UserscriptBridgeToken, [1, 2, 3]);
        Assert.Equal(new byte[] { 1, 2, 3 }, store.Read(SecretSlots.UserscriptBridgeToken));

        Assert.True(store.Delete(SecretSlots.UserscriptBridgeToken));
        Assert.False(store.Delete(SecretSlots.UserscriptBridgeToken));
        Assert.Null(store.Read(SecretSlots.UserscriptBridgeToken));
    }

    [Fact]
    public void SecretStore_RejectsInvalidSlots()
    {
        var store = new InMemorySecretStore();

        Assert.Throws<ArgumentException>(() => store.Read("../settings"));
        Assert.Throws<ArgumentException>(() => store.Write("has space", [1]));
        Assert.Throws<ArgumentException>(() => store.Read(string.Empty));
        Assert.Throws<ArgumentNullException>(() => store.Read(null!));
        Assert.False(SecretSlots.IsValid(new string('a', SecretSlots.MaxLength + 1)));
    }

    [Theory]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData(".hidden")]
    [InlineData("trailing.")]
    [InlineData("a..b")]
    public void SecretSlots_RejectPathLikeNames(string slot)
    {
        // 槽位名会被用作文件名片段，能改变路径语义的写法必须在契约层就挡掉。
        Assert.False(SecretSlots.IsValid(slot));
        Assert.Throws<ArgumentException>(() => new InMemorySecretStore().Read(slot));
    }

    [Fact]
    public void Save_WritesCapsuleSections()
    {
        var store = new JsonSettingsStore(_settingsPath);

        store.Save(PawlandSettings.CreateDefault());

        string json = File.ReadAllText(_settingsPath);
        Assert.Contains("\"weather\"", json, StringComparison.Ordinal);
        Assert.Contains("\"aiQuota\"", json, StringComparison.Ordinal);
        Assert.Contains("\"qWeatherHost\"", json, StringComparison.Ordinal);
        Assert.Contains("\"geminiWebEnabled\"", json, StringComparison.Ordinal);
    }
}
