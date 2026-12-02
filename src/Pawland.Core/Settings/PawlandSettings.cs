namespace Pawland.Core.Settings;

/// <summary>
/// 持久化配置的根模型。字段随功能阶段追加，删除或改名时提升 <see cref="CurrentVersion"/>。
/// 敏感令牌与凭据不进这里（ADR-0005），需要时走凭据管理器或 DPAPI。
/// </summary>
public sealed class PawlandSettings
{
    /// <summary>当前写入磁盘的配置版本号。</summary>
    public const int CurrentVersion = 1;

    /// <summary>配置结构版本，用于后续做字段迁移。</summary>
    public int Version { get; set; } = CurrentVersion;

    /// <summary>启动与托盘行为。</summary>
    public StartupSettings Startup { get; set; } = new();

    /// <summary>小猫本体状态。</summary>
    public PetSettings Pet { get; set; } = new();

    /// <summary>岛态与信息胶囊的开关。</summary>
    public IslandSettings Island { get; set; } = new();

    /// <summary>诊断日志级别。</summary>
    public DiagnosticsSettings Diagnostics { get; set; } = new();

    /// <summary>创建一份全部取默认值的配置。</summary>
    /// <returns>新的配置实例，各组均为独立对象。</returns>
    public static PawlandSettings CreateDefault() => new();

    /// <summary>
    /// 补齐反序列化后仍为 <c>null</c> 的分组（JSON 里显式写成 <c>null</c>），并修正非法版本号。
    /// 文件里缺失的字段已由属性初始化器兜底，这里只处理显式空值。
    /// </summary>
    internal void Normalize()
    {
        if (Version < 1)
        {
            Version = CurrentVersion;
        }

        if (Startup is null)
        {
            Startup = new StartupSettings();
        }

        if (Pet is null)
        {
            Pet = new PetSettings();
        }

        if (Island is null)
        {
            Island = new IslandSettings();
        }

        if (Diagnostics is null)
        {
            Diagnostics = new DiagnosticsSettings();
        }

        Island.Normalize();
    }
}
