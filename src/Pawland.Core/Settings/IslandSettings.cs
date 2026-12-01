namespace Pawland.Core.Settings;

/// <summary>岛态与信息胶囊的基础开关。胶囊自身的配置项等对应功能落地时再补。</summary>
public sealed class IslandSettings
{
    /// <summary>是否在岛态展示天气胶囊。</summary>
    public bool WeatherCapsuleEnabled { get; set; } = true;

    /// <summary>是否在岛态展示 AI 额度胶囊。</summary>
    public bool AiQuotaCapsuleEnabled { get; set; } = true;
}
