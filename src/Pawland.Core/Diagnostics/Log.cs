namespace Pawland.Core.Diagnostics;

/// <summary>
/// 日志级别
/// </summary>
public enum LogLevel
{
    Debug = 0,
    Information = 1,
    Warning = 2,
    Error = 3,
}

/// <summary>
/// 日志容量上限单位
/// </summary>
public enum LogSizeUnit
{
    KB = 0,
    MB = 1,
    GB = 2,
}

/// <summary>
/// 日志清理期限单位
/// </summary>
public enum LogRetentionUnit
{
    Days = 0,
    Months = 1,
    Years = 2,
}

/// <summary>
/// 日志清理结果
/// </summary>
public readonly record struct LogCleanupResult(int DeletedFiles, long FreedBytes)
{
    public static LogCleanupResult Empty => default;
    public bool HasDeletedFiles => DeletedFiles > 0;
}

/// <summary>
/// 日志保留策略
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

    // 按 GB 换算约 1 PB，防止 CapacityBytes 溢出。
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

    /// <summary>
    /// 回推日志清理截止日期
    /// </summary>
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
/// 脱敏日志记录器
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

    /// <summary>
    /// 立即清理全部日志文件
    /// </summary>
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
        string redactedMessage = LogRedactor.RedactSensitiveText(root.Message, 400);
        Write(timestamp, level, scope, string.Concat(exception.GetType().FullName, ": ", redactedMessage));
    }

    public void Write(LogLevel level, string scope, string message)
    {
        if (!IsEnabled(level))
        {
            return;
        }

        DateTimeOffset now = DateTimeOffset.Now;
        _writer.Append(now, FormatEntry(now, level, scope, message));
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
