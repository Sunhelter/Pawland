namespace Pawland.Core.Diagnostics;

/// <summary>日志级别；数值越大越严重，低于最低级别的记录不落盘。</summary>
public enum LogLevel
{
    Debug = 0,
    Information = 1,
    Warning = 2,
    Error = 3,
}

/// <summary>日志目录容量上限单位（按 <c>1024</c> 进制换算，枚举名同步用于配置文件序列化）。</summary>
public enum LogSizeUnit
{
    KB = 0,
    MB = 1,
    GB = 2,
}

/// <summary>日志自动清理的日历期限单位（枚举名同步用于配置文件序列化）。</summary>
public enum LogRetentionUnit
{
    Days = 0,
    Months = 1,
    Years = 2,
}

/// <summary>一次日志清理的结果：已删除的按天日志文件数与释放的字节数。</summary>
public readonly record struct LogCleanupResult(int DeletedFiles, long FreedBytes)
{
    public static LogCleanupResult Empty => default;
    public bool HasDeletedFiles => DeletedFiles > 0;
}

/// <summary>
/// 日志保留策略（容量上限与清理期限）。<see langword="default"/> 或非正值经
/// <see cref="Normalized"/> 收敛至默认策略，避免退化为过小阈值误删日志。
/// </summary>
public readonly record struct RetentionPolicy(
    int MaxSizeValue,
    LogSizeUnit MaxSizeUnit,
    int RetentionValue,
    LogRetentionUnit RetentionUnit)
{
    public const int MinValue = 1;
    public const int DefaultMaxSizeValue = 20;
    public const int DefaultRetentionValue = 30;

    /// <summary>按 GB 换算约 1 PB，防止 <see cref="CapacityBytes"/> 溢出。</summary>
    public const int MaxSizeValueLimit = 1_048_576;

    public const int MaxRetentionDays = 3650;
    public const int MaxRetentionMonths = 1200;
    public const int MaxRetentionYears = 100;

    private const long Kilobyte = 1024L;
    private const long Megabyte = Kilobyte * 1024L;
    private const long Gigabyte = Megabyte * 1024L;

    public static RetentionPolicy Default => new(
        DefaultMaxSizeValue,
        LogSizeUnit.MB,
        DefaultRetentionValue,
        LogRetentionUnit.Days);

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

    public static int MaxRetentionValue(LogRetentionUnit unit) => unit switch
    {
        LogRetentionUnit.Months => MaxRetentionMonths,
        LogRetentionUnit.Years => MaxRetentionYears,
        _ => MaxRetentionDays,
    };

    /// <summary>以 <paramref name="today"/> 为基准回推截止日期；越界时返回 <see cref="DateOnly.MinValue"/>。</summary>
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
            return DateOnly.MinValue;
        }
    }
}

/// <summary>
/// 通用脱敏日志：按级别过滤，按本地日期写入 <c>yyyyMMdd.log</c> 并按保留策略清理；
/// 磁盘异常静默忽略，不阻断主流程。
/// </summary>
public sealed class Log
{
    private readonly DailyLogFile _writer;
    private int _minimumLevel;

    public Log(string directoryPath, LogLevel minimumLevel = LogLevel.Error, RetentionPolicy? policy = null)
    {
        _writer = new DailyLogFile(directoryPath);
        _minimumLevel = (int)minimumLevel;

        // 赋策略时同步执行启动期首次清理。
        _writer.Policy = policy ?? RetentionPolicy.Default;
    }

    public string DirectoryPath => _writer.DirectoryPath;

    public LogLevel MinimumLevel
    {
        get => (LogLevel)Volatile.Read(ref _minimumLevel);
        set => Volatile.Write(ref _minimumLevel, (int)value);
    }

    public RetentionPolicy Policy
    {
        get => _writer.Policy;
        set => _writer.Policy = value;
    }

    public bool IsEnabled(LogLevel level) => level >= MinimumLevel;

    /// <summary>立即清理日志目录下的全部按天日志文件（含当日文件）。</summary>
    public LogCleanupResult CleanupNow() => _writer.CleanupAll(DateTimeOffset.Now);

    public void Write(DateTimeOffset timestamp, LogLevel level, string scope, Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        if (!IsEnabled(level))
        {
            return;
        }

        // 外层消息多为框架通用包装，内层通常指向实际失败原因。
        Exception root = exception.GetBaseException();
        Write(timestamp, level, scope, string.Concat(exception.GetType().FullName, ": ", root.Message));
    }

    public void Write(DateTimeOffset timestamp, LogLevel level, string scope, string message)
    {
        if (!IsEnabled(level))
        {
            return;
        }

        _writer.Append(timestamp, FormatEntry(timestamp, level, scope, message));
    }

    public static string FormatEntry(DateTimeOffset timestamp, LogLevel level, string scope, string message)
        => string.Concat(
            DailyLogFile.FormatTimestamp(timestamp),
            " [",
            level.ToString(),
            "] [",
            DailyLogFile.Sanitize(scope, fallback: "unknown"),
            "] ",
            DailyLogFile.Sanitize(message, fallback: "(empty)"));
}
