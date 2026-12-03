namespace Pawland.Core.Diagnostics;

/// <summary>
/// 通用日志：异常、可恢复失败与诊断信息统一落盘，按级别过滤，每天一个文件。
/// </summary>
/// <remarks>
/// 不写凭据、Cookie 或 API Key；每条严格一行（控制字符与连续空白折叠成单个空格）。
/// 日志写不进去时静默忽略，不能反过来拖垮主流程。
/// </remarks>
public sealed class Log
{
    private readonly DailyLogFile _writer;
    private int _minimumLevel;

    /// <param name="directoryPath">日志目录；文件名取写入时刻的 <c>yyyyMMdd.log</c>。</param>
    /// <param name="minimumLevel">最低记录级别，默认只记错误。</param>
    public Log(string directoryPath, LogLevel minimumLevel = LogLevel.Error)
    {
        _writer = new DailyLogFile(directoryPath);
        _minimumLevel = (int)minimumLevel;
    }

    /// <summary>日志目录；每天的文件按日期命名。</summary>
    public string DirectoryPath => _writer.DirectoryPath;

    /// <summary>最低记录级别；设置页改动后直接赋新值即可生效。</summary>
    public LogLevel MinimumLevel
    {
        get => (LogLevel)Volatile.Read(ref _minimumLevel);
        set => Volatile.Write(ref _minimumLevel, (int)value);
    }

    public bool IsEnabled(LogLevel level) => level >= MinimumLevel;

    /// <summary>记录一条异常；低于最低级别时直接丢弃。</summary>
    /// <param name="timestamp">发生时刻；换算成本机时间后决定写入哪一天的日志。</param>
    /// <param name="level">级别。</param>
    /// <param name="scope">出处作用域，例如 <c>quota/staggered</c>。</param>
    /// <param name="exception">捕获到的异常。</param>
    public void Write(DateTimeOffset timestamp, LogLevel level, string scope, Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        if (!IsEnabled(level))
        {
            return;
        }

        // 外层消息往往是框架包的通用文案，内层才指向真正的失败原因。
        Exception root = exception.GetBaseException();
        Write(timestamp, level, scope, string.Concat(exception.GetType().FullName, ": ", root.Message));
    }

    /// <summary>记录一条文字说明；低于最低级别时直接丢弃。</summary>
    /// <param name="timestamp">发生时刻；换算成本机时间后决定写入哪一天的日志。</param>
    /// <param name="level">级别。</param>
    /// <param name="scope">出处作用域。</param>
    /// <param name="message">说明文本。</param>
    public void Write(DateTimeOffset timestamp, LogLevel level, string scope, string message)
    {
        if (!IsEnabled(level))
        {
            return;
        }

        _writer.Append(timestamp, FormatEntry(timestamp, level, scope, message));
    }

    /// <summary>把一条记录格式化成单行文本。</summary>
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
