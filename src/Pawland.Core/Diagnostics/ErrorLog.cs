namespace Pawland.Core.Diagnostics;

/// <summary>
/// 应用日志：被捕获后不再上抛的异常与可恢复失败统一落盘，按级别过滤。
/// </summary>
/// <remarks>
/// 不写凭据、Cookie 或 API Key；每条严格一行（控制字符与连续空白折叠成单个空格）。
/// 日志写不进去时静默忽略，不能反过来拖垮主流程。
/// </remarks>
public sealed class ErrorLog
{
    /// <summary>默认单文件大小上限（256 KB）。</summary>
    public const long DefaultMaxBytes = RotatingLogFile.DefaultMaxBytes;

    private readonly RotatingLogFile _writer;
    private int _minimumLevel;

    /// <summary>构造日志写入器。</summary>
    /// <param name="filePath">目标日志文件的完整路径。</param>
    /// <param name="minimumLevel">最低记录级别，默认只记错误。</param>
    /// <param name="maxBytes">单文件大小上限（字节）。</param>
    public ErrorLog(string filePath, LogLevel minimumLevel = LogLevel.Error, long maxBytes = DefaultMaxBytes)
    {
        _writer = new RotatingLogFile(filePath, maxBytes);
        _minimumLevel = (int)minimumLevel;
    }

    public string FilePath => _writer.FilePath;

    public long MaxBytes => _writer.MaxBytes;

    public string BackupFilePath => _writer.BackupFilePath;

    /// <summary>最低记录级别；设置页改动后直接赋新值即可生效。</summary>
    public LogLevel MinimumLevel
    {
        get => (LogLevel)Volatile.Read(ref _minimumLevel);
        set => Volatile.Write(ref _minimumLevel, (int)value);
    }

    public bool IsEnabled(LogLevel level) => level >= MinimumLevel;

    /// <summary>记录一条异常；低于最低级别时直接丢弃。</summary>
    /// <param name="timestamp">发生时刻。</param>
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
    /// <param name="timestamp">发生时刻。</param>
    /// <param name="level">级别。</param>
    /// <param name="scope">出处作用域。</param>
    /// <param name="message">说明文本。</param>
    public void Write(DateTimeOffset timestamp, LogLevel level, string scope, string message)
    {
        if (!IsEnabled(level))
        {
            return;
        }

        _writer.Append(FormatEntry(timestamp, level, scope, message));
    }

    /// <summary>把一条记录格式化成单行文本。</summary>
    /// <param name="timestamp">发生时刻。</param>
    /// <param name="level">级别。</param>
    /// <param name="scope">出处作用域。</param>
    /// <param name="message">说明文本。</param>
    public static string FormatEntry(DateTimeOffset timestamp, LogLevel level, string scope, string message)
        => string.Concat(
            RotatingLogFile.FormatTimestamp(timestamp),
            " [",
            level.ToString(),
            "] [",
            RotatingLogFile.Sanitize(scope, fallback: "unknown"),
            "] ",
            RotatingLogFile.Sanitize(message, fallback: "(empty)"));
}
