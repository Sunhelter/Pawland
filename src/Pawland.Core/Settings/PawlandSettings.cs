using Pawland.Core.Diagnostics;
using Pawland.Core.Forms;

namespace Pawland.Core.Settings;

/// <summary>持久化配置根模型，敏感令牌与凭据不写入此模型（ADR-0005）。</summary>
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

/// <summary>启动与托盘行为配置。</summary>
public sealed class StartupSettings
{
    public bool RunAtStartup { get; set; }

    /// <summary>关闭主窗口时隐藏到托盘（<c>false</c> 表示直接退出）。</summary>
    public bool CloseToTray { get; set; } = true;
}

/// <summary>桌面小猫可见性、稳定形态与物理像素坐标记忆（ADR-0002）。</summary>
public sealed class PetSettings
{
    public bool Visible { get; set; } = true;

    /// <summary>退出时的稳定形态；拖拽与吸附等中间态不落盘。</summary>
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

/// <summary>诊断日志级别与保留策略配置（ADR-0005）。</summary>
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

/// <summary>灵动岛外观、停靠位置与信息胶囊配置（ADR-0002、ADR-0007）。</summary>
public sealed class IslandSettings
{
    public const double DefaultEdgeMarginDip = 8.0;
    public const double MinEdgeMarginDip = 0.0;
    public const double MaxEdgeMarginDip = 64.0;

    public IslandAppearance Appearance { get; set; } = IslandAppearance.FloatingCapsule;
    public IslandPositionMode PositionMode { get; set; } = IslandPositionMode.Docked;
    public IslandDockEdge DockEdge { get; set; } = IslandDockEdge.Top;

    /// <summary>悬浮胶囊态距所贴工作区边缘的留白（DIP）；物理刘海附着态忽略此值。</summary>
    public double EdgeMarginDip { get; set; } = DefaultEdgeMarginDip;

    public bool WeatherCapsuleEnabled { get; set; } = true;
    public bool AiQuotaCapsuleEnabled { get; set; } = true;
    public WeatherSettings Weather { get; set; } = new();
    public AiQuotaSettings AiQuota { get; set; } = new();

    /// <summary>宠物模块关闭后是否保留常驻岛（ADR-0002）。</summary>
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

/// <summary>天气数据源。</summary>
public enum WeatherProviderKind
{
    /// <summary>Open-Meteo，免 Key，默认数据源。</summary>
    OpenMeteo = 0,

    /// <summary>和风天气，需用户自备 API Key 与 API Host。</summary>
    QWeather = 1,
}

/// <summary>天气定位方式。</summary>
public enum WeatherLocationMode
{
    /// <summary>自动定位；失败时回退至当前已保存城市。</summary>
    Auto = 0,

    /// <summary>使用手动选择的城市与经纬度。</summary>
    Manual = 1,
}

/// <summary>收起态模型用量槽位的单源轮播策略（ADR-0007）。</summary>
public enum AiQuotaCarouselMode
{
    /// <summary>某个来源完成刷新时切换到该来源，其余时间不重绘。</summary>
    OnLatestRefresh = 0,

    /// <summary>按固定间隔依次轮播已启用来源。</summary>
    Timed = 1,

    /// <summary>始终展示一个固定来源；不可用时回退到其他来源。</summary>
    Fixed = 2,
}
