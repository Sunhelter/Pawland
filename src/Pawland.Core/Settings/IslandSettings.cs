using Pawland.Core.Forms;

namespace Pawland.Core.Settings;

/// <summary>岛态与信息胶囊的开关，以及两个胶囊各自的详细配置（ADR-0007）。</summary>
/// <remarks>
/// <see cref="Pinned"/> 记录「宠物模块关闭后遗留的常驻岛」：按 ADR-0002，关闭模块时已吸附的岛
/// 不收起，只降级为普通灵动岛。这个状态必须落盘，否则隐藏小猫后重启会把岛一起丢掉。
/// </remarks>
public sealed class IslandSettings
{
    /// <summary>悬浮胶囊态距工作区边缘的默认留白（DIP）。</summary>
    public const double DefaultEdgeMarginDip = 8.0;

    /// <summary>悬浮胶囊态距工作区边缘的最小留白（DIP），贴边时不留白。</summary>
    public const double MinEdgeMarginDip = 0.0;

    /// <summary>悬浮胶囊态距工作区边缘的最大留白（DIP）。</summary>
    public const double MaxEdgeMarginDip = 64.0;

    /// <summary>收起态外观形态，默认悬浮胶囊态。</summary>
    public IslandAppearance Appearance { get; set; } = IslandAppearance.FloatingCapsule;

    /// <summary>定位方式，默认贴工作区边缘停靠。</summary>
    public IslandPositionMode PositionMode { get; set; } = IslandPositionMode.Docked;

    /// <summary><see cref="IslandPositionMode.Docked"/> 下的停靠边，默认上边。</summary>
    public IslandDockEdge DockEdge { get; set; } = IslandDockEdge.Top;

    /// <summary>
    /// 悬浮胶囊态距所贴工作区边缘的留白（DIP），物理像素换算由平台层完成。
    /// 物理刘海附着态忽略此值，固定平齐贴边（0px）。
    /// </summary>
    public double EdgeMarginDip { get; set; } = DefaultEdgeMarginDip;

    /// <summary>是否在岛态展示天气胶囊。</summary>
    public bool WeatherCapsuleEnabled { get; set; } = true;

    /// <summary>是否在岛态展示 AI 额度胶囊。</summary>
    public bool AiQuotaCapsuleEnabled { get; set; } = true;

    /// <summary>天气胶囊的数据源、定位与刷新配置（ADR-0007）。</summary>
    public WeatherSettings Weather { get; set; } = new();

    /// <summary>AI 额度胶囊的浏览器选择、启用源与刷新配置（ADR-0007）。</summary>
    public AiQuotaSettings AiQuota { get; set; } = new();

    /// <summary>是否保留一座与小猫解耦的常驻岛（宠物模块关闭后仍显示）。</summary>
    public bool Pinned { get; set; }

    /// <summary>常驻岛左上角的水平坐标（物理像素）；没有记忆时为 <see langword="null"/>。</summary>
    public double? X { get; set; }

    /// <summary>常驻岛左上角的垂直坐标（物理像素）；没有记忆时为 <see langword="null"/>。</summary>
    public double? Y { get; set; }

    /// <summary>补齐显式写成 <c>null</c> 的胶囊分组，并交给各组自行修正非法取值。</summary>
    internal void Normalize()
    {
        if (Weather is null)
        {
            Weather = new WeatherSettings();
        }

        if (AiQuota is null)
        {
            AiQuota = new AiQuotaSettings();
        }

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
