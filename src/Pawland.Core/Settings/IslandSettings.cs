namespace Pawland.Core.Settings;

/// <summary>岛态与信息胶囊的基础开关。胶囊自身的配置项等对应功能落地时再补。</summary>
/// <remarks>
/// <see cref="Pinned"/> 记录「宠物模块关闭后遗留的常驻岛」：按 ADR-0002，关闭模块时已吸附的岛
/// 不收起，只降级为普通灵动岛。这个状态必须落盘，否则隐藏小猫后重启会把岛一起丢掉。
/// </remarks>
public sealed class IslandSettings
{
    /// <summary>是否在岛态展示天气胶囊。</summary>
    public bool WeatherCapsuleEnabled { get; set; } = true;

    /// <summary>是否在岛态展示 AI 额度胶囊。</summary>
    public bool AiQuotaCapsuleEnabled { get; set; } = true;

    /// <summary>是否保留一座与小猫解耦的常驻岛（宠物模块关闭后仍显示）。</summary>
    public bool Pinned { get; set; }

    /// <summary>常驻岛左上角的水平坐标（物理像素）；没有记忆时为 <see langword="null"/>。</summary>
    public double? X { get; set; }

    /// <summary>常驻岛左上角的垂直坐标（物理像素）；没有记忆时为 <see langword="null"/>。</summary>
    public double? Y { get; set; }
}
