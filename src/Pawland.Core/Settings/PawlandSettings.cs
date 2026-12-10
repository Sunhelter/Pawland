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
    public StartupSettings Startup { get; set; } = new();
    public PetSettings Pet { get; set; } = new();
    public IslandSettings Island { get; set; } = new();
    public DiagnosticsSettings Diagnostics { get; set; } = new();

    public static PawlandSettings CreateDefault() => new();

    internal void Normalize()
    {
        if (Version < 1)
        {
            Version = CurrentVersion;
        }

        Startup ??= new StartupSettings();
        Pet ??= new PetSettings();
        Island ??= new IslandSettings();
        Diagnostics ??= new DiagnosticsSettings();

        Pet.Normalize();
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
/// 桌面小猫配置
/// </summary>
public sealed class PetSettings
{
    public bool Visible { get; set; } = true;

    public PetForm Form { get; set; } = PetForm.Free;

    public double? X { get; set; }
    public double? Y { get; set; }

    internal void Normalize()
    {
        if (Form is not (PetForm.Free or PetForm.Islanded))
        {
            Form = PetForm.Free;
        }

        if (X is double x && !double.IsFinite(x))
        {
            X = null;
        }

        if (Y is double y && !double.IsFinite(y))
        {
            Y = null;
        }
    }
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
/// 灵动岛与胶囊配置
/// </summary>
public sealed class IslandSettings
{
    public const double DefaultEdgeMarginDip = 8.0;
    public const double MinEdgeMarginDip = 0.0;
    public const double MaxEdgeMarginDip = 64.0;

    public IslandAppearance Appearance { get; set; } = IslandAppearance.FloatingCapsule;
    public IslandPositionMode PositionMode { get; set; } = IslandPositionMode.Docked;
    public IslandDockEdge DockEdge { get; set; } = IslandDockEdge.Top;

    public double EdgeMarginDip { get; set; } = DefaultEdgeMarginDip;

    public bool WeatherCapsuleEnabled { get; set; } = true;
    public bool AiQuotaCapsuleEnabled { get; set; } = true;
    public WeatherSettings Weather { get; set; } = new();
    public AiQuotaSettings AiQuota { get; set; } = new();

    public bool Pinned { get; set; }

    public double? X { get; set; }
    public double? Y { get; set; }

    internal void Normalize()
    {
        Weather ??= new WeatherSettings();
        AiQuota ??= new AiQuotaSettings();

        if (!Enum.IsDefined(Appearance))
        {
            Appearance = IslandAppearance.FloatingCapsule;
        }

        if (!Enum.IsDefined(PositionMode))
        {
            PositionMode = IslandPositionMode.Docked;
        }

        if (!Enum.IsDefined(DockEdge))
        {
            DockEdge = IslandDockEdge.Top;
        }

        EdgeMarginDip = double.IsFinite(EdgeMarginDip)
            ? Math.Clamp(EdgeMarginDip, MinEdgeMarginDip, MaxEdgeMarginDip)
            : DefaultEdgeMarginDip;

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
