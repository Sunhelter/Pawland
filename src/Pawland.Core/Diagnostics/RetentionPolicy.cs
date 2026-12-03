namespace Pawland.Core.Diagnostics;

/// <summary>
/// 日志保留策略：目录容量上限（数值 + 单位）与自动清理期限（数值 + 单位）。
/// </summary>
/// <remarks>
/// <para>取值来自 <see cref="Pawland.Core.Settings.DiagnosticsSettings"/>，手改配置文件可能带进非正数、
/// 未定义的枚举或极端大值，因此所有换算入口都先经 <see cref="Normalized"/> 钳位。</para>
/// <para><c>default(RetentionPolicy)</c> 的数值为 0，换算时按 <see cref="DefaultMaxSizeValue"/> 与
/// <see cref="DefaultRetentionValue"/> 兜底，不会退化成「上限 0 字节、期限 0 天」把日志全删掉。</para>
/// </remarks>
public readonly record struct RetentionPolicy(
    int MaxSizeValue,
    LogSizeUnit MaxSizeUnit,
    int RetentionValue,
    LogRetentionUnit RetentionUnit)
{
    /// <summary>数值下限：容量与期限都不接受 0 或负数。</summary>
    public const int MinValue = 1;

    /// <summary>容量上限默认值（配合 <see cref="LogSizeUnit.MB"/> 即 20 MB）。</summary>
    public const int DefaultMaxSizeValue = 20;

    /// <summary>自动清理期限默认值（配合 <see cref="LogRetentionUnit.Days"/> 即 30 天）。</summary>
    public const int DefaultRetentionValue = 30;

    /// <summary>
    /// 容量数值上限：按 <see cref="LogSizeUnit.GB"/> 换算后约 1 PB，既不会让 <see cref="CapacityBytes"/> 溢出，
    /// 也把「手改配置写成 int.MaxValue」这类无意义取值钳到可执行范围。
    /// </summary>
    public const int MaxSizeValueLimit = 1_048_576;

    /// <summary>按天计的期限上限（约 10 年）。</summary>
    public const int MaxRetentionDays = 3650;

    /// <summary>按月计的期限上限（100 年）。</summary>
    public const int MaxRetentionMonths = 1200;

    /// <summary>按年计的期限上限。</summary>
    public const int MaxRetentionYears = 100;

    private const long Kilobyte = 1024L;

    private const long Megabyte = Kilobyte * 1024L;

    private const long Gigabyte = Megabyte * 1024L;

    /// <summary>默认策略：20 MB / 30 天。</summary>
    public static RetentionPolicy Default => new(
        DefaultMaxSizeValue,
        LogSizeUnit.MB,
        DefaultRetentionValue,
        LogRetentionUnit.Days);

    /// <summary>
    /// 目录容量上限的字节数（<c>1024</c> 进制）；数值按 <see cref="MaxSizeValueLimit"/> 钳位，
    /// 乘法在越界前先换成 <see cref="long.MaxValue"/>，不会溢出成负数。
    /// </summary>
    public long CapacityBytes
    {
        get
        {
            long multiplier = MaxSizeUnit switch
            {
                LogSizeUnit.KB => Kilobyte,
                LogSizeUnit.GB => Gigabyte,
                _ => Megabyte,
            };

            int value = Math.Clamp(MaxSizeValue, MinValue, MaxSizeValueLimit);
            return value > long.MaxValue / multiplier ? long.MaxValue : value * multiplier;
        }
    }

    /// <summary>把非正数、未定义枚举与超大值收敛到合法区间。</summary>
    /// <returns>可直接用于清理的策略副本。</returns>
    public RetentionPolicy Normalized()
    {
        LogSizeUnit sizeUnit = Enum.IsDefined(MaxSizeUnit) ? MaxSizeUnit : LogSizeUnit.MB;
        LogRetentionUnit retentionUnit = Enum.IsDefined(RetentionUnit) ? RetentionUnit : LogRetentionUnit.Days;

        return new RetentionPolicy(
            Math.Clamp(MaxSizeValue, MinValue, MaxSizeValueLimit),
            sizeUnit,
            Math.Clamp(RetentionValue, MinValue, MaxRetentionValue(retentionUnit)),
            retentionUnit);
    }

    /// <summary>某个期限单位允许的最大数值。</summary>
    /// <param name="unit">期限单位。</param>
    /// <returns>该单位下的上限；未定义的单位按天处理。</returns>
    public static int MaxRetentionValue(LogRetentionUnit unit) => unit switch
    {
        LogRetentionUnit.Months => MaxRetentionMonths,
        LogRetentionUnit.Years => MaxRetentionYears,
        _ => MaxRetentionDays,
    };

    /// <summary>
    /// 以 <paramref name="today"/> 为基准倒退保留期限，得到「早于该日期即删除」的截止日期。
    /// </summary>
    /// <param name="today">本机日期，取日志文件换算后的当天。</param>
    /// <returns>截止日期；取值极端到 <see cref="DateOnly"/> 无法表示时返回 <see cref="DateOnly.MinValue"/>（不设期限）。</returns>
    public DateOnly GetCutoffDate(DateOnly today)
    {
        LogRetentionUnit unit = Enum.IsDefined(RetentionUnit) ? RetentionUnit : LogRetentionUnit.Days;
        int value = Math.Clamp(RetentionValue, MinValue, MaxRetentionValue(unit));

        try
        {
            return unit switch
            {
                LogRetentionUnit.Months => today.AddMonths(-value),
                LogRetentionUnit.Years => today.AddYears(-value),
                _ => today.AddDays(-value),
            };
        }
        catch (ArgumentOutOfRangeException)
        {
            // 宁可一个文件都不删，也不因为超范围取值抛出异常打断写日志。
            return DateOnly.MinValue;
        }
    }
}
