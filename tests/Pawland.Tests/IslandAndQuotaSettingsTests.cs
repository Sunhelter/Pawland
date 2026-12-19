using System.Reflection;
using Pawland.Core.Capsules;
using Pawland.Core.Forms;
using Pawland.Core.Settings;

namespace Pawland.Tests;

/// <summary>
/// 灵动岛与模型用量配置的默认值、序列化往返与非法值回退（ADR-0006、ADR-0007）。
/// 每个测试使用独立临时目录，不触碰用户的 <c>%APPDATA%</c>。
/// </summary>
public sealed class IslandAndQuotaSettingsTests : IDisposable
{
    private readonly string _directory;
    private readonly string _settingsPath;

    public IslandAndQuotaSettingsTests()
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
    public void CreateDefault_UsesStaggeredPollingAndLatestRefresh()
    {
        PawlandSettings settings = PawlandSettings.CreateDefault();
        AiQuotaSettings quota = settings.Island.AiQuota;

        Assert.False(quota.DeepSeekWebEnabled);
        Assert.Equal(AiQuotaSettings.DefaultStaggeredPollIntervalMinutes, quota.StaggeredPollIntervalMinutes);
        Assert.Equal(2, quota.StaggeredPollIntervalMinutes);
        Assert.Equal(AiQuotaCarouselMode.OnLatestRefresh, quota.CarouselMode);
        Assert.Equal(AiQuotaSettings.DefaultCarouselIntervalSeconds, quota.CarouselIntervalSeconds);
        Assert.Equal(AiQuotaProviderKind.GeminiWeb, quota.FixedCarouselProvider);

        // 收起态默认单源轮播：全部铺开需要用户显式切换。
        Assert.Equal(AiQuotaCapsuleDisplayMode.SingleCarousel, quota.CapsuleDisplayMode);
        Assert.Equal(AiQuotaDisplayStyle.DualRing, quota.DisplayStyle);
    }

    [Fact]
    public void Save_ThenLoad_RoundTripsDisplayStyle()
    {
        var store = new JsonSettingsStore(_settingsPath);
        var expected = new PawlandSettings
        {
            Island = new IslandSettings
            {
                AiQuota = new AiQuotaSettings { DisplayStyle = AiQuotaDisplayStyle.Numeric },
            },
        };

        store.Save(expected);
        PawlandSettings actual = store.Load();

        Assert.Equal(AiQuotaDisplayStyle.Numeric, actual.Island.AiQuota.DisplayStyle);
    }

    [Fact]
    public void Normalize_UndefinedDisplayStyle_FallsBackToDualRing()
    {
        var quota = new AiQuotaSettings { DisplayStyle = (AiQuotaDisplayStyle)99 };

        InvokeNormalize(quota);

        Assert.Equal(AiQuotaDisplayStyle.DualRing, quota.DisplayStyle);
    }

    [Fact]
    public void Normalize_NumericDisplayStyle_ForcesSingleCarousel()
    {
        var quota = new AiQuotaSettings
        {
            DisplayStyle = AiQuotaDisplayStyle.Numeric,
            CapsuleDisplayMode = AiQuotaCapsuleDisplayMode.AllSpread,
        };

        InvokeNormalize(quota);

        Assert.Equal(AiQuotaDisplayStyle.Numeric, quota.DisplayStyle);
        Assert.Equal(AiQuotaCapsuleDisplayMode.SingleCarousel, quota.CapsuleDisplayMode);
    }

    [Fact]
    public void Save_ThenLoad_RoundTripsCapsuleDisplayMode()
    {
        var store = new JsonSettingsStore(_settingsPath);
        var expected = new PawlandSettings
        {
            Island = new IslandSettings
            {
                AiQuota = new AiQuotaSettings { CapsuleDisplayMode = AiQuotaCapsuleDisplayMode.AllSpread },
            },
        };

        store.Save(expected);
        PawlandSettings actual = store.Load();

        Assert.Equal(AiQuotaCapsuleDisplayMode.AllSpread, actual.Island.AiQuota.CapsuleDisplayMode);
    }

    [Fact]
    public void Normalize_UndefinedCapsuleDisplayMode_FallsBackToSingleCarousel()
    {
        var quota = new AiQuotaSettings { CapsuleDisplayMode = (AiQuotaCapsuleDisplayMode)42 };

        InvokeNormalize(quota);

        Assert.Equal(AiQuotaCapsuleDisplayMode.SingleCarousel, quota.CapsuleDisplayMode);
    }

    [Fact]
    public void Load_UndefinedCapsuleDisplayModeNumber_FallsBackToSingleCarousel()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(
            _settingsPath,
            """
            {
              "version": 1,
              "island": { "aiQuota": { "capsuleDisplayMode": 77 } }
            }
            """);
        var store = new JsonSettingsStore(_settingsPath);

        AiQuotaSettings quota = store.Load().Island.AiQuota;

        Assert.Equal(AiQuotaCapsuleDisplayMode.SingleCarousel, quota.CapsuleDisplayMode);
        Assert.False(File.Exists(store.CorruptFilePath));
    }

    [Fact]
    public void CountEnabledProviders_SplitsQuotaAndBalanceSources()
    {
        var quota = new AiQuotaSettings
        {
            GeminiWebEnabled = true,
            AntigravityWebEnabled = true,
            WorkBuddyEnabled = true,
        };

        Assert.Equal(2, quota.CountEnabledProviders(balanceProviders: false));
        Assert.Equal(1, quota.CountEnabledProviders(balanceProviders: true));

        quota.DeepSeekWebEnabled = true;
        quota.GeminiWebEnabled = false;

        Assert.Equal(1, quota.CountEnabledProviders(balanceProviders: false));
        Assert.Equal(2, quota.CountEnabledProviders(balanceProviders: true));

        Assert.Equal(0, new AiQuotaSettings().CountEnabledProviders(balanceProviders: false));
    }

    [Fact]
    public void CreateDefault_DefaultsToNotchDockedOnTopEdge()
    {
        IslandSettings island = PawlandSettings.CreateDefault().Island;

        Assert.Equal(IslandPositionMode.Docked, island.PositionMode);
        Assert.Equal(IslandAppearance.NotchAttached, island.Appearance);
        Assert.Equal(IslandDockEdge.Top, island.DockEdge);
        Assert.Equal(IslandSettings.DefaultSnapThresholdDip, island.SnapThresholdDip);
        Assert.Equal(25.0, island.SnapThresholdDip);
    }

    [Fact]
    public void Appearance_Normalize_DockedAlwaysForcesNotchAttached()
    {
        var docked = new IslandSettings
        {
            PositionMode = IslandPositionMode.Docked,
            Appearance = IslandAppearance.FloatingIsland,
        };
        InvokeNormalize(docked);
        Assert.Equal(IslandAppearance.NotchAttached, docked.Appearance);

        // 自由移动可停在桌面中段（悬浮岛），也可停在顶/底边任意横向位置（刘海）。
        var freeNotch = new IslandSettings
        {
            PositionMode = IslandPositionMode.Free,
            Appearance = IslandAppearance.NotchAttached,
        };
        InvokeNormalize(freeNotch);
        Assert.Equal(IslandAppearance.NotchAttached, freeNotch.Appearance);

        var freeInvalid = new IslandSettings
        {
            PositionMode = IslandPositionMode.Free,
            Appearance = (IslandAppearance)88,
        };
        InvokeNormalize(freeInvalid);
        Assert.Equal(IslandAppearance.FloatingIsland, freeInvalid.Appearance);
    }

    [Fact]
    public void IslandDisplayVisibility_RequiresBothServiceAndCapsuleSwitches()
    {
        var island = new IslandSettings();
        Assert.True(island.Weather.Enabled);
        Assert.True(island.AiQuota.Enabled);
        Assert.True(island.IsWeatherShownOnIsland);
        Assert.True(island.IsAiQuotaShownOnIsland);

        // 仅关闭灵动岛展示时，服务总开关保持启用。
        island.WeatherCapsuleEnabled = false;
        island.AiQuotaCapsuleEnabled = false;
        Assert.True(island.Weather.Enabled);
        Assert.True(island.AiQuota.Enabled);
        Assert.False(island.IsWeatherShownOnIsland);
        Assert.False(island.IsAiQuotaShownOnIsland);

        // 服务总开关关闭时，灵动岛同步隐藏且不改变内容模块开关记忆。
        island.WeatherCapsuleEnabled = true;
        island.AiQuotaCapsuleEnabled = true;
        island.Weather.Enabled = false;
        island.AiQuota.Enabled = false;
        Assert.False(island.IsWeatherShownOnIsland);
        Assert.False(island.IsAiQuotaShownOnIsland);
    }

    [Fact]
    public void Normalize_LeftOrRightDockEdge_FallsBackToTop()
    {
        var left = new IslandSettings { DockEdge = IslandDockEdge.Left };
        InvokeNormalize(left);
        Assert.Equal(IslandDockEdge.Top, left.DockEdge);

        var right = new IslandSettings { DockEdge = IslandDockEdge.Right };
        InvokeNormalize(right);
        Assert.Equal(IslandDockEdge.Top, right.DockEdge);
    }

    [Fact]
    public void Save_ThenLoad_RoundTripsDeltaSettings()
    {
        var store = new JsonSettingsStore(_settingsPath);
        var expected = new PawlandSettings
        {
            Island = new IslandSettings
            {
                Appearance = IslandAppearance.FloatingIsland,
                PositionMode = IslandPositionMode.Free,
                DockEdge = IslandDockEdge.Bottom,
                SnapThresholdDip = 24.5,
                Weather = new WeatherSettings { Enabled = false },
                AiQuota = new AiQuotaSettings
                {
                    Enabled = false,
                    DeepSeekWebEnabled = true,
                    StaggeredPollIntervalMinutes = 9,
                    CarouselMode = AiQuotaCarouselMode.Timed,
                    CarouselIntervalSeconds = 42,
                    FixedCarouselProvider = AiQuotaProviderKind.DeepSeekWeb,
                },
            },
        };

        store.Save(expected);
        PawlandSettings actual = store.Load();

        Assert.Equal(IslandAppearance.FloatingIsland, actual.Island.Appearance);
        Assert.Equal(IslandPositionMode.Free, actual.Island.PositionMode);
        Assert.Equal(IslandDockEdge.Bottom, actual.Island.DockEdge);
        Assert.Equal(24.5, actual.Island.SnapThresholdDip);
        Assert.False(actual.Island.Weather.Enabled);
        Assert.False(actual.Island.AiQuota.Enabled);
        Assert.True(actual.Island.AiQuota.DeepSeekWebEnabled);
        Assert.Equal(9, actual.Island.AiQuota.StaggeredPollIntervalMinutes);
        Assert.Equal(AiQuotaCarouselMode.Timed, actual.Island.AiQuota.CarouselMode);
        Assert.Equal(42, actual.Island.AiQuota.CarouselIntervalSeconds);
        Assert.Equal(AiQuotaProviderKind.DeepSeekWeb, actual.Island.AiQuota.FixedCarouselProvider);
    }

    [Fact]
    public void Load_ClampsNewIntervalsAndInvalidEnumsFallBackToDefaults()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(
            _settingsPath,
            """
            {
              "island": {
                "appearance": 88,
                "positionMode": 99,
                "dockEdge": 77,
                "snapThresholdDip": -12,
                "aiQuota": {
                  "carouselMode": 66,
                  "fixedCarouselProvider": 55,
                  "staggeredPollIntervalMinutes": 9999,
                  "carouselIntervalSeconds": 0
                }
              }
            }
            """);
        var store = new JsonSettingsStore(_settingsPath);

        PawlandSettings settings = store.Load();
        IslandSettings island = settings.Island;
        AiQuotaSettings quota = island.AiQuota;

        Assert.Equal(IslandPositionMode.Docked, island.PositionMode);
        Assert.Equal(IslandAppearance.NotchAttached, island.Appearance);
        Assert.Equal(IslandDockEdge.Top, island.DockEdge);
        Assert.Equal(IslandSettings.MinSnapThresholdDip, island.SnapThresholdDip);
        Assert.Equal(AiQuotaCarouselMode.OnLatestRefresh, quota.CarouselMode);
        Assert.Equal(AiQuotaProviderKind.GeminiWeb, quota.FixedCarouselProvider);
        Assert.Equal(AiQuotaSettings.MaxStaggeredPollIntervalMinutes, quota.StaggeredPollIntervalMinutes);
        Assert.Equal(AiQuotaSettings.MinCarouselIntervalSeconds, quota.CarouselIntervalSeconds);
    }

    [Fact]
    public void Normalize_NonFiniteNumbers_AreReplacedByDefaults()
    {
        var island = new IslandSettings
        {
            SnapThresholdDip = double.NaN,
            X = double.PositiveInfinity,
            Y = double.NegativeInfinity,
            AiQuota = new AiQuotaSettings
            {
                StaggeredPollIntervalMinutes = int.MinValue,
                CarouselIntervalSeconds = int.MaxValue,
            },
        };

        InvokeNormalize(island);

        Assert.Equal(IslandSettings.DefaultSnapThresholdDip, island.SnapThresholdDip);
        Assert.Null(island.X);
        Assert.Null(island.Y);
        Assert.Equal(AiQuotaSettings.MinStaggeredPollIntervalMinutes, island.AiQuota.StaggeredPollIntervalMinutes);
        Assert.Equal(AiQuotaSettings.MaxCarouselIntervalSeconds, island.AiQuota.CarouselIntervalSeconds);
    }

    [Theory]
    [InlineData(AiQuotaProviderKind.GeminiWeb, false)]
    [InlineData(AiQuotaProviderKind.WorkBuddy, false)]
    [InlineData(AiQuotaProviderKind.OpenCodeGo, false)]
    [InlineData(AiQuotaProviderKind.AntigravityWeb, false)]
    [InlineData(AiQuotaProviderKind.DeepSeekWeb, false)]
    [InlineData(AiQuotaProviderKind.StitchWeb, false)]
    [InlineData(AiQuotaProviderKind.GoogleFlowWeb, false)]
    [InlineData(AiQuotaProviderKind.AiStudioBillingWeb, false)]
    [InlineData((AiQuotaProviderKind)99, false)]
    public void IsProviderEnabled_CoversAllSources(AiQuotaProviderKind kind, bool expected)
    {
        AiQuotaSettings quota = PawlandSettings.CreateDefault().Island.AiQuota;

        Assert.Equal(expected, quota.IsProviderEnabled(kind));
    }

    private static void InvokeNormalize(IslandSettings settings)
        => typeof(IslandSettings)
            .GetMethod("Normalize", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(settings, null);

    private static void InvokeNormalize(AiQuotaSettings settings)
        => typeof(AiQuotaSettings)
            .GetMethod("Normalize", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(settings, null);
}
