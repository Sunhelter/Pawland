using Pawland.Core.Diagnostics;

namespace Pawland.Core.Settings;

/// <summary>诊断日志的开关级别与保留策略。</summary>
/// <remarks>
/// 新增字段都带默认值：旧版 <c>settings.json</c> 缺这些字段时按属性初始化器取值，
/// 显式写成非法值的由 <see cref="Normalize"/> 收敛（ADR-0005）。
/// </remarks>
public sealed class DiagnosticsSettings
{
    /// <summary>最低记录级别；默认只记错误，排查问题时才放宽。</summary>
    public LogLevel MinimumLevel { get; set; } = LogLevel.Error;

    /// <summary>日志目录容量上限的数值，默认 20（配合 <see cref="MaxSizeUnit"/> 即 20 MB）。</summary>
    public int MaxSizeValue { get; set; } = RetentionPolicy.DefaultMaxSizeValue;

    /// <summary>容量上限的单位，默认 MB。</summary>
    public LogSizeUnit MaxSizeUnit { get; set; } = LogSizeUnit.MB;

    /// <summary>自动清理期限的数值，默认 30（配合 <see cref="RetentionValue"/> 的单位即 30 天）。</summary>
    public int RetentionValue { get; set; } = RetentionPolicy.DefaultRetentionValue;

    /// <summary>自动清理期限的单位，默认天。</summary>
    public LogRetentionUnit RetentionUnit { get; set; } = LogRetentionUnit.Days;

    /// <summary>转换成写入门可直接使用的保留策略；取值先经钳位，不会把非法配置带进清理逻辑。</summary>
    /// <returns>归一化后的保留策略。</returns>
    public RetentionPolicy ToRetentionPolicy() => new RetentionPolicy(
        MaxSizeValue,
        MaxSizeUnit,
        RetentionValue,
        RetentionUnit).Normalized();

    /// <summary>修正反序列化后的非法取值：未定义的枚举退回默认值，容量与期限数值钳到合法区间。</summary>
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
