using System.Text.Json.Serialization;
using Pawland.Core.Diagnostics;
using Pawland.Core.Forms;

namespace Pawland.Core.Settings;

/// <summary>
/// 持久化配置根模型
/// </summary>
public sealed class PawlandSettings
{
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;
    public AppThemeMode ThemeMode { get; set; } = AppThemeMode.System;
    public StartupSettings Startup { get; set; } = new();
    public IslandSettings Island { get; set; } = new();
    public DiagnosticsSettings Diagnostics { get; set; } = new();

    public static PawlandSettings CreateDefault() => new();

    internal void Normalize()
    {
        if (Version < 1)
        {
            Version = CurrentVersion;
        }

        if (!Enum.IsDefined(ThemeMode))
        {
            ThemeMode = AppThemeMode.System;
        }

        Startup ??= new StartupSettings();
        Island ??= new IslandSettings();
        Diagnostics ??= new DiagnosticsSettings();

        Island.Normalize();
        Diagnostics.Normalize();
    }
}

/// <summary>
/// 启动与托盘行为配置
/// </summary>
public sealed class StartupSettings
{
    public bool RunAtStartup { get; set; }

    public bool CloseToTray { get; set; } = true;
}

/// <summary>
/// 诊断日志配置
/// </summary>
public sealed class DiagnosticsSettings
{
    public LogLevel MinimumLevel { get; set; } = LogLevel.Error;
    public int MaxSizeValue { get; set; } = RetentionPolicy.DefaultMaxSizeValue;
    public LogSizeUnit MaxSizeUnit { get; set; } = LogSizeUnit.MB;
    public int RetentionValue { get; set; } = RetentionPolicy.DefaultRetentionValue;
    public LogRetentionUnit RetentionUnit { get; set; } = LogRetentionUnit.Days;

    public RetentionPolicy ToRetentionPolicy() => new RetentionPolicy(
        MaxSizeValue,
        MaxSizeUnit,
        RetentionValue,
        RetentionUnit).Normalized();

    internal void Normalize()
    {
        if (!Enum.IsDefined(MinimumLevel))
        {
            MinimumLevel = LogLevel.Error;
        }

        RetentionPolicy normalized = ToRetentionPolicy();
        MaxSizeValue = normalized.MaxSizeValue;
        MaxSizeUnit = normalized.MaxSizeUnit;
        RetentionValue = normalized.RetentionValue;
        RetentionUnit = normalized.RetentionUnit;
    }
}

/// <summary>
/// 灵动岛配置
/// </summary>
public sealed class IslandSettings
{
    public const double DefaultSnapThresholdDip = IslandDocking.DefaultSnapThresholdDip;
    public const double MinSnapThresholdDip = 0.0;
    public const double MaxSnapThresholdDip = 64.0;

    public const double DefaultHoverWakeSeconds = 1.5;
    public const double MinHoverWakeSeconds = 0.5;
    public const double MaxHoverWakeSeconds = 5.0;

    [JsonConverter(typeof(IslandAppearanceJsonConverter))]
    public IslandAppearance Appearance { get; set; } = IslandAppearance.NotchAttached;
    public IslandPositionMode PositionMode { get; set; } = IslandPositionMode.Docked;
    public IslandDockEdge DockEdge { get; set; } = IslandDockEdge.Top;

    public IslandInteractionMode InteractionMode { get; set; } = IslandInteractionMode.ClickThrough;
    public double HoverWakeSeconds { get; set; } = DefaultHoverWakeSeconds;

    public double SnapThresholdDip { get; set; } = DefaultSnapThresholdDip;

    public bool WeatherCapsuleEnabled { get; set; } = true;
    public bool AiQuotaCapsuleEnabled { get; set; } = true;
    public WeatherSettings Weather { get; set; } = new();
    public AiQuotaSettings AiQuota { get; set; } = new();

    public double? X { get; set; }
    public double? Y { get; set; }

    [JsonIgnore]
    public bool IsWeatherShownOnIsland => Weather.Enabled && WeatherCapsuleEnabled;

    [JsonIgnore]
    public bool IsAiQuotaShownOnIsland => AiQuota.Enabled && AiQuotaCapsuleEnabled;

    internal void Normalize()
    {
        Weather ??= new WeatherSettings();
        AiQuota ??= new AiQuotaSettings();

        if (!Enum.IsDefined(PositionMode))
        {
            PositionMode = IslandPositionMode.Docked;
        }

        if (PositionMode == IslandPositionMode.Docked)
        {
            Appearance = IslandAppearance.NotchAttached;
        }
        else if (!Enum.IsDefined(Appearance))
        {
            Appearance = IslandAppearance.FloatingIsland;
        }

        if (DockEdge is not (IslandDockEdge.Top or IslandDockEdge.Bottom))
        {
            DockEdge = IslandDockEdge.Top;
        }

        if (!Enum.IsDefined(InteractionMode))
        {
            InteractionMode = IslandInteractionMode.ClickThrough;
        }

        HoverWakeSeconds = double.IsFinite(HoverWakeSeconds)
            ? Math.Clamp(Math.Round(HoverWakeSeconds * 2.0, MidpointRounding.AwayFromZero) / 2.0, MinHoverWakeSeconds, MaxHoverWakeSeconds)
            : DefaultHoverWakeSeconds;

        SnapThresholdDip = double.IsFinite(SnapThresholdDip)
            ? Math.Clamp(SnapThresholdDip, MinSnapThresholdDip, MaxSnapThresholdDip)
            : DefaultSnapThresholdDip;

        if (X is double x && !double.IsFinite(x))
        {
            X = null;
        }

        if (Y is double y && !double.IsFinite(y))
        {
            Y = null;
        }

        Weather.Normalize();
        AiQuota.Normalize();
    }
}

/// <summary>
/// 灵动岛鼠标交互模式
/// </summary>
public enum IslandInteractionMode
{
    ClickThrough = 0,
    Direct = 1,
}

/// <summary>
/// 天气数据源
/// </summary>
public enum WeatherProviderKind
{
    OpenMeteo = 0,
    QWeather = 1,
}

/// <summary>
/// 天气定位方式
/// </summary>
public enum WeatherLocationMode
{
    Auto = 0,
    Manual = 1,
}

/// <summary>
/// 用量槽位轮播策略
/// </summary>
public enum AiQuotaCarouselMode
{
    OnLatestRefresh = 0,
    Timed = 1,
    Fixed = 2,
}

/// <summary>
/// 应用外观主题模式
/// </summary>
public enum AppThemeMode
{
    System = 0,
    Light = 1,
    Dark = 2,
}
