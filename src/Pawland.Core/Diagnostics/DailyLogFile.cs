using System.Globalization;
using System.Text;

namespace Pawland.Core.Diagnostics;

/// <summary>
/// 按天分文件的日志写入器：目录下每天一个 <c>yyyyMMdd.log</c>，追加写入，磁盘异常静默，
/// 并按 <see cref="Policy"/> 清理超出期限与容量上限的历史文件。
/// </summary>
/// <remarks>
/// <para>按天分文件保存，旧文件由 <see cref="Policy"/> 控制保留期限与容量上限。</para>
/// <para>时间口径：文件名日期与行首时间戳均先经 <see cref="Normalize"/> 换算成本机时间再取值，
/// 两者恒定落在同一天，不会因传入偏移量与运行机时区不同而跨天错位；运行时传 <see cref="DateTimeOffset.Now"/>，
/// 换算前后一致，等价于按本机日期归档。</para>
/// <para>每条严格占一行：控制字符与连续空白折叠为单个空格，超长内容截断。</para>
/// <para>清理仅在三种时机发生：构造或修改策略时、跨天后的首次写入以及累计写入达到轻量阈值，
/// 避免每次 <c>Append</c> 都枚举整个目录。</para>
/// </remarks>
internal sealed class DailyLogFile
{
    /// <summary>单条日志的最大字符数。</summary>
    private const int MaxMessageLength = 512;

    /// <summary>日志文件扩展名；仅「8 位日期 + 该扩展名」的文件参与清理。</summary>
    private const string FileExtension = ".log";

    private const string FilePattern = "*" + FileExtension;

    /// <summary>文件名中日期段的长度，<c>yyyyMMdd</c>。</summary>
    private const int DateLength = 8;

    private const string DateFormat = "yyyyMMdd";

    /// <summary>
    /// 累计写入字节数的清理阈值（64 KB）。命中后执行一次清理，兼顾写入性能与容量控制。
    /// </summary>
    private const long CleanupWriteThresholdBytes = 64 * 1024;

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private static readonly int NewLineByteCount = Utf8NoBom.GetByteCount(Environment.NewLine);

    private readonly Lock _gate = new();
    private readonly string _directory;

    private RetentionPolicy _policy = RetentionPolicy.Default;

    /// <summary>上次清理所依据的本机日期；为 <see langword="null"/> 表示尚未执行过清理。</summary>
    private DateOnly? _lastCleanupDate;

    private long _bytesSinceCleanup;

    /// <summary>初始化按天日志文件写入器。</summary>
    /// <param name="directory">日志目录；文件按写入时刻的本地日期命名。</param>
    /// <exception cref="ArgumentException"><paramref name="directory"/> 为空。</exception>
    internal DailyLogFile(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _directory = directory;
    }

    /// <summary>日志目录路径。</summary>
    internal string DirectoryPath => _directory;

    /// <summary>保留策略；赋值后立即按新策略清理一次目录。</summary>
    internal RetentionPolicy Policy
    {
        get
        {
            lock (_gate)
            {
                return _policy;
            }
        }

        set
        {
            lock (_gate)
            {
                _policy = value.Normalized();
                CleanupLocked(Today());
            }
        }
    }

    /// <summary>
    /// 把时刻统一换算成本机时间，作为文件名日期与行首时间戳的唯一取值口径。
    /// </summary>
    /// <remarks>
    /// 两处都基于同一换算结果，因此同一条日志的文件名日期与行首日期不会跨天错位；
    /// 传入 <see cref="DateTimeOffset.Now"/> 时为恒等变换，仍按本机日期归档。
    /// </remarks>
    /// <param name="timestamp">原始时刻，偏移量可以是任意时区。</param>
    /// <returns>换算到本机时区后的时刻。</returns>
    internal static DateTimeOffset Normalize(DateTimeOffset timestamp) => timestamp.ToLocalTime();

    /// <summary>获取某个时刻对应的日志文件路径。</summary>
    /// <param name="timestamp">写入时刻；换算成本机时间后取其日期。</param>
    /// <returns>形如 <c>logs\20261203.log</c> 的完整路径。</returns>
    internal string FilePathFor(DateTimeOffset timestamp)
        => Path.Combine(
            _directory,
            string.Concat(
                Normalize(timestamp).ToString(DateFormat, CultureInfo.InvariantCulture),
                FileExtension));

    /// <summary>
    /// 判断文件名是否为本写入器管理的按天日志：严格匹配 <c>yyyyMMdd.log</c>，且日期为有效本机日期。
    /// </summary>
    /// <param name="fileName">不带目录的文件名。</param>
    /// <param name="date">解析出的日期。</param>
    /// <returns>符合口径时为 <see langword="true"/>。</returns>
    internal static bool TryParseLogFileName(string fileName, out DateOnly date)
    {
        date = default;

        if (fileName.Length != DateLength + FileExtension.Length
            || !fileName.EndsWith(FileExtension, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        ReadOnlySpan<char> digits = fileName.AsSpan(0, DateLength);
        foreach (char ch in digits)
        {
            if (ch is < '0' or > '9')
            {
                return false;
            }
        }

        return DateOnly.TryParseExact(digits, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }

    /// <summary>追加单行日志；磁盘异常时静默忽略，不阻断主流程。</summary>
    internal void Append(DateTimeOffset timestamp, string line)
    {
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(_directory);
                File.AppendAllText(FilePathFor(timestamp), line + Environment.NewLine, Utf8NoBom);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 日志写入失败不应影响主流程。
                return;
            }

            _bytesSinceCleanup += Utf8NoBom.GetByteCount(line) + NewLineByteCount;

            DateOnly written = DateOnly.FromDateTime(Normalize(timestamp).DateTime);

            // 跨天或累计写入达到阈值时触发一次清理，避免频繁枚举目录。
            if (_lastCleanupDate != written || _bytesSinceCleanup >= CleanupWriteThresholdBytes)
            {
                CleanupLocked(written);
            }
        }
    }

    /// <summary>清理日志目录下全部匹配的按天日志文件（含当日文件）。</summary>
    /// <param name="timestamp">清理时刻，取本机日期作为「当日」。</param>
    /// <returns>删除的文件数与释放的字节数。</returns>
    internal LogCleanupResult CleanupAll(DateTimeOffset timestamp)
    {
        lock (_gate)
        {
            DateOnly today = DateOnly.FromDateTime(Normalize(timestamp).DateTime);
            _lastCleanupDate = today;
            _bytesSinceCleanup = 0;

            int deleted = 0;
            long freed = 0;

            foreach (LogFileEntry entry in EnumerateEntries())
            {
                if (!TryDelete(entry))
                {
                    continue;
                }

                deleted++;
                freed += entry.Length;
            }

            return new LogCleanupResult(deleted, freed);
        }
    }

    /// <summary>折叠控制字符与连续空白为单个空格，确保每条日志仅占一行。</summary>
    internal static string Sanitize(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        StringBuilder builder = new(Math.Min(value.Length, MaxMessageLength));
        bool lastWasSpace = false;

        foreach (char ch in value.Trim())
        {
            if (builder.Length >= MaxMessageLength)
            {
                break;
            }

            if (char.IsControl(ch) || char.IsWhiteSpace(ch))
            {
                if (!lastWasSpace)
                {
                    builder.Append(' ');
                    lastWasSpace = true;
                }

                continue;
            }

            builder.Append(ch);
            lastWasSpace = false;
        }

        return builder.Length == 0 ? fallback : builder.ToString();
    }

    /// <summary>将时刻格式化为行首时间戳：ISO 8601 往返格式，时区偏移取本机时区。</summary>
    /// <param name="timestamp">原始时刻，偏移量可以是任意时区。</param>
    /// <remarks>与文件名日期共用 <see cref="Normalize"/> 的换算结果，保证两处日期一致。</remarks>
    internal static string FormatTimestamp(DateTimeOffset timestamp)
        => Normalize(timestamp).ToString("O", CultureInfo.InvariantCulture);

    private static DateOnly Today() => DateOnly.FromDateTime(DateTime.Now);

    /// <summary>删除单个文件；被占用或权限不足时静默跳过，返回 <see langword="false"/>。</summary>
    private static bool TryDelete(LogFileEntry entry)
    {
        try
        {
            File.Delete(entry.Path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// 在锁内执行一次保留策略清理：先按期限删除过期文件，再按容量从旧到新删除直到不超过上限。
    /// </summary>
    /// <param name="today">本机日期，期限与保护当日文件均以此为准。</param>
    private LogCleanupResult CleanupLocked(DateOnly today)
    {
        _lastCleanupDate = today;
        _bytesSinceCleanup = 0;

        List<LogFileEntry> entries = EnumerateEntries();
        if (entries.Count == 0)
        {
            return LogCleanupResult.Empty;
        }

        int deleted = 0;
        long freed = 0;

        DateOnly cutoff = _policy.GetCutoffDate(today);

        foreach (LogFileEntry entry in entries)
        {
            // 当日文件正在写入中，始终不参与期限清理。
            if (entry.Date == today || entry.Date >= cutoff)
            {
                continue;
            }

            if (!TryDelete(entry))
            {
                continue;
            }

            entry.Deleted = true;
            deleted++;
            freed += entry.Length;
        }

        long total = 0;
        foreach (LogFileEntry entry in entries)
        {
            if (!entry.Deleted)
            {
                total += entry.Length;
            }
        }

        long limit = _policy.CapacityBytes;

        // 按日期升序删除，直到总容量不超过上限；遇到当日文件即停止，避免删除正在写入的日志。
        foreach (LogFileEntry entry in entries)
        {
            if (total <= limit)
            {
                break;
            }

            if (entry.Deleted)
            {
                continue;
            }

            if (entry.Date == today)
            {
                break;
            }

            if (!TryDelete(entry))
            {
                continue;
            }

            entry.Deleted = true;
            total -= entry.Length;
            deleted++;
            freed += entry.Length;
        }

        return new LogCleanupResult(deleted, freed);
    }

    /// <summary>枚举目录内全部按天日志文件，按日期升序排列。</summary>
    private List<LogFileEntry> EnumerateEntries()
    {
        List<LogFileEntry> entries = [];

        try
        {
            foreach (string path in Directory.EnumerateFiles(_directory, FilePattern))
            {
                if (!TryParseLogFileName(Path.GetFileName(path), out DateOnly date))
                {
                    continue;
                }

                long length;
                try
                {
                    length = new FileInfo(path).Length;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue;
                }

                entries.Add(new LogFileEntry(date, path, length));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 目录不存在或不可读时视作无可清理文件。
            return entries;
        }

        entries.Sort(static (left, right) => left.Date.CompareTo(right.Date));
        return entries;
    }

    /// <summary>目录内的一个按天日志文件；<see cref="Deleted"/> 用于在容量清理阶段跳过已删除项。</summary>
    private sealed class LogFileEntry(DateOnly date, string path, long length)
    {
        internal DateOnly Date { get; } = date;

        internal string Path { get; } = path;

        internal long Length { get; } = length;

        internal bool Deleted { get; set; }
    }
}
