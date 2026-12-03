namespace Pawland.Core.Diagnostics;

/// <summary>
/// 通用日志：异常、可恢复失败与诊断信息统一落盘，按级别过滤，每天一个文件，并按保留策略自动清理。
/// </summary>
/// <remarks>
/// <para>不写凭据、Cookie 或 API Key；每条严格一行（控制字符与连续空白折叠成单个空格）。</para>
/// <para>日志写不进去时静默忽略，不能反过来拖垮主流程；清理同样只操作本目录内符合
/// <c>yyyyMMdd.log</c> 的文件，不碰其他文件与子目录。</para>
/// </remarks>
public sealed class Log
{
    private readonly DailyLogFile _writer;
    private int _minimumLevel;

    /// <param name="directoryPath">日志目录；文件名取写入时刻的 <c>yyyyMMdd.log</c>。</param>
    /// <param name="minimumLevel">最低记录级别，默认只记错误。</param>
    /// <param name="policy">保留策略；为 <see langword="null"/> 时取 <see cref="RetentionPolicy.Default"/>（20 MB / 30 天）。</param>
    /// <remarks>构造时按策略清理一次目录，启动即可把过期与超量文件处理掉。</remarks>
    public Log(string directoryPath, LogLevel minimumLevel = LogLevel.Error, RetentionPolicy? policy = null)
    {
        _writer = new DailyLogFile(directoryPath);
        _minimumLevel = (int)minimumLevel;

        // 赋策略本身就会触发一次清理，作为启动期的首次清理。
        _writer.Policy = policy ?? RetentionPolicy.Default;
    }

    /// <summary>日志目录；每天的文件按日期命名。</summary>
    public string DirectoryPath => _writer.DirectoryPath;

    /// <summary>最低记录级别；设置页改动后直接赋新值即可生效。</summary>
    public LogLevel MinimumLevel
    {
        get => (LogLevel)Volatile.Read(ref _minimumLevel);
        set => Volatile.Write(ref _minimumLevel, (int)value);
    }

    /// <summary>日志保留策略；赋值后按新策略立即清理一次目录。</summary>
    public RetentionPolicy Policy
    {
        get => _writer.Policy;
        set => _writer.Policy = value;
    }

    public bool IsEnabled(LogLevel level) => level >= MinimumLevel;

    /// <summary>立即清理日志目录下的全部按天日志文件（含当日文件），供设置页「立即清理」使用。</summary>
    /// <returns>删除的文件数与释放的字节数；目录不可读时返回空结果。</returns>
    /// <remarks>磁盘操作全在写入门锁内完成，可安全地从后台线程调用。</remarks>
    public LogCleanupResult CleanupNow() => _writer.CleanupAll(DateTimeOffset.Now);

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
