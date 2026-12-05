namespace Pawland.Core.Diagnostics;

/// <summary>
/// 日志保留策略：目录容量上限（数值 + 单位）与自动清理期限（数值 + 单位）。
/// </summary>
/// <remarks>
/// <para>取值来自 <see cref="Pawland.Core.Settings.DiagnosticsSettings"/>，人工编辑配置文件可能引入非正数、
/// 未定义的枚举或极端大值，因此所有换算入口均先经 <see cref="Normalized"/> 归一化。</para>
/// <para><c>default(RetentionPolicy)</c> 或非正数值均回落至 <see cref="DefaultMaxSizeValue"/>（20 MB）与
/// <see cref="DefaultRetentionValue"/>（30 天），避免退化为过小阈值而误删历史日志。</para>
/// </remarks>
public readonly record struct RetentionPolicy(
    int MaxSizeValue,
    LogSizeUnit MaxSizeUnit,
    int RetentionValue,
    LogRetentionUnit RetentionUnit)
{
    /// <summary>数值下限：容量与期限均不接受 0 或负数。</summary>
    public const int MinValue = 1;

    /// <summary>容量上限默认值（配合 <see cref="LogSizeUnit.MB"/> 为 20 MB）。</summary>
    public const int DefaultMaxSizeValue = 20;

    /// <summary>自动清理期限默认值（配合 <see cref="LogRetentionUnit.Days"/> 为 30 天）。</summary>
    public const int DefaultRetentionValue = 30;

    /// <summary>
    /// 容量数值上限：按 <see cref="LogSizeUnit.GB"/> 换算后约 1 PB，
    /// 可防止 <see cref="CapacityBytes"/> 溢出并拦截极端配置值。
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
    /// 目录容量上限的字节数（<c>1024</c> 进制）；数值先经 <see cref="Normalized"/> 归一化，
    /// 乘法溢出前返回 <see cref="long.MaxValue"/>。
    /// </summary>
    public long CapacityBytes
    {
        get
        {
            RetentionPolicy normalized = Normalized();
            long multiplier = normalized.MaxSizeUnit switch
            {
                LogSizeUnit.KB => Kilobyte,
                LogSizeUnit.GB => Gigabyte,
                _ => Megabyte,
            };

            return normalized.MaxSizeValue > long.MaxValue / multiplier
                ? long.MaxValue
                : normalized.MaxSizeValue * multiplier;
        }
    }

    /// <summary>将非正数、未定义枚举与越界值归一化至合法区间；<see langword="default"/> 回落为 <see cref="Default"/>。</summary>
    /// <returns>可直接用于日志清理的策略副本。</returns>
    public RetentionPolicy Normalized()
    {
        if (this == default)
        {
            return Default;
        }

        LogSizeUnit sizeUnit = Enum.IsDefined(MaxSizeUnit) ? MaxSizeUnit : LogSizeUnit.MB;
        LogRetentionUnit retentionUnit = Enum.IsDefined(RetentionUnit) ? RetentionUnit : LogRetentionUnit.Days;

        int maxSize = MaxSizeValue < MinValue
            ? DefaultMaxSizeValue
            : Math.Min(MaxSizeValue, MaxSizeValueLimit);

        int maxRetention = MaxRetentionValue(retentionUnit);
        int retention = RetentionValue < MinValue
            ? Math.Min(DefaultRetentionValue, maxRetention)
            : Math.Min(RetentionValue, maxRetention);

        return new RetentionPolicy(maxSize, sizeUnit, retention, retentionUnit);
    }

    /// <summary>获取指定期限单位允许的最大数值。</summary>
    /// <param name="unit">期限单位。</param>
    /// <returns>该单位对应的上限；未定义单位按天处理。</returns>
    public static int MaxRetentionValue(LogRetentionUnit unit) => unit switch
    {
        LogRetentionUnit.Months => MaxRetentionMonths,
        LogRetentionUnit.Years => MaxRetentionYears,
        _ => MaxRetentionDays,
    };

    /// <summary>
    /// 以 <paramref name="today"/> 为基准回推保留期限，得到早于该日期即删除的截止日期。
    /// </summary>
    /// <param name="today">本机日期（日志文件对应日历日）。</param>
    /// <returns>截止日期；超出 <see cref="DateOnly"/> 范围时返回 <see cref="DateOnly.MinValue"/>。</returns>
    public DateOnly GetCutoffDate(DateOnly today)
    {
        RetentionPolicy normalized = Normalized();

        try
        {
            return normalized.RetentionUnit switch
            {
                LogRetentionUnit.Months => today.AddMonths(-normalized.RetentionValue),
                LogRetentionUnit.Years => today.AddYears(-normalized.RetentionValue),
                _ => today.AddDays(-normalized.RetentionValue),
            };
        }
        catch (ArgumentOutOfRangeException)
        {
            // 极端取值越界时放弃按日期删除，避免影响正常日志写入。
            return DateOnly.MinValue;
        }
    }
}
