namespace Pawland.Core.Settings;

/// <summary>岛态与信息胶囊的开关，以及两个胶囊各自的详细配置（ADR-0007）。</summary>
/// <remarks>
/// <see cref="Pinned"/> 记录「宠物模块关闭后遗留的常驻岛」：按 ADR-0002，关闭模块时已吸附的岛
/// 不收起，只降级为普通灵动岛。这个状态必须落盘，否则隐藏小猫后重启会把岛一起丢掉。
/// </remarks>
public sealed class IslandSettings
{
    /// <summary>是否在岛态展示天气胶囊。默认关闭，由用户在设置里主动开启。</summary>
    /// <remarks>
    /// 胶囊一旦开启就会按间隔发起网络请求，AI 额度还会去探测并连接浏览器的远程调试端口。
    /// 未做任何配置就弹出调试连接、或让「只想看时间」的用户持续产生出站请求，都不该作为默认行为。
    /// </remarks>
    public bool WeatherCapsuleEnabled { get; set; }

    /// <summary>是否在岛态展示 AI 额度胶囊。默认关闭，由用户在设置里主动开启。</summary>
    /// <remarks>
    /// 与 <see cref="WeatherCapsuleEnabled"/> 同理：默认开启会在应用启动瞬间探测 Chromium 调试端口，
    /// 用户还没同意就被连上浏览器。必须在设置里显式打开后才允许采集。
    /// </remarks>
    public bool AiQuotaCapsuleEnabled { get; set; }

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

        Weather.Normalize();
        AiQuota.Normalize();
    }
}
