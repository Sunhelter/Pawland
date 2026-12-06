namespace Pawland.Core.Settings;

/// <summary>
/// 持久化配置的根模型。字段随功能阶段追加，删除或改名时提升 <see cref="CurrentVersion"/>。
/// 敏感令牌与凭据不进这里（ADR-0005），需要时使用凭据管理器或 DPAPI。
/// </summary>
public sealed class PawlandSettings
{
    /// <summary>当前写入磁盘的配置版本号。</summary>
    public const int CurrentVersion = 1;

    /// <summary>配置结构版本，用于后续做字段迁移。</summary>
    public int Version { get; set; } = CurrentVersion;

    /// <summary>启动与窗口关闭行为配置。</summary>
    public StartupSettings Startup { get; set; } = new();

    /// <summary>小猫状态与位置记忆配置。</summary>
    public PetSettings Pet { get; set; } = new();

    /// <summary>灵动岛形态、布局与信息胶囊配置。</summary>
    public IslandSettings Island { get; set; } = new();

    /// <summary>诊断日志级别与保留策略配置。</summary>
    public DiagnosticsSettings Diagnostics { get; set; } = new();

    /// <summary>创建一份全部取默认值的配置。</summary>
    public static PawlandSettings CreateDefault() => new();

    /// <summary>
    /// 补齐反序列化后为 <see langword="null"/> 的分组，并归一化各分组内的边界值。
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

        Pet.Normalize();
        Island.Normalize();
        Diagnostics.Normalize();
    }
}
