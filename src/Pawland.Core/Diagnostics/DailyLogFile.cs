using System.Globalization;
using System.Text;

namespace Pawland.Core.Diagnostics;

/// <summary>
/// 按天分文件的日志写入器：每天一个 <c>yyyyMMdd.log</c>，单行清洗落盘，
/// 并按 <see cref="Policy"/> 清理超期与超容量的历史文件。
/// </summary>
internal sealed class DailyLogFile
{
    private const int MaxMessageLength = 512;
    private const string FileExtension = ".log";
    private const string FilePattern = "*" + FileExtension;
    private const int DateLength = 8;
    private const string DateFormat = "yyyyMMdd";

    /// <summary>累计写入达到 64 KB 后触发一次清理，避免每次追加都枚举目录。</summary>
    private const long CleanupWriteThresholdBytes = 64 * 1024;

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly int NewLineByteCount = Utf8NoBom.GetByteCount(Environment.NewLine);

    private readonly Lock _gate = new();
    private readonly string _directory;

    private RetentionPolicy _policy = RetentionPolicy.Default;
    private DateOnly? _lastCleanupDate;
    private long _bytesSinceCleanup;

    internal DailyLogFile(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _directory = directory;
    }

    internal string DirectoryPath => _directory;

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

    /// <summary>统一换算为本机时间，保证文件名日期与行首时间戳不跨天错位。</summary>
    internal static DateTimeOffset Normalize(DateTimeOffset timestamp) => timestamp.ToLocalTime();

    internal string FilePathFor(DateTimeOffset timestamp)
        => Path.Combine(
            _directory,
            string.Concat(
                Normalize(timestamp).ToString(DateFormat, CultureInfo.InvariantCulture),
                FileExtension));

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
                return;
            }

            _bytesSinceCleanup += Utf8NoBom.GetByteCount(line) + NewLineByteCount;

            DateOnly written = ToLocalDate(timestamp);
            if (_lastCleanupDate != written || _bytesSinceCleanup >= CleanupWriteThresholdBytes)
            {
                CleanupLocked(written);
            }
        }
    }

    internal LogCleanupResult CleanupAll(DateTimeOffset timestamp)
    {
        lock (_gate)
        {
            _lastCleanupDate = ToLocalDate(timestamp);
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

    /// <summary>折叠控制字符与连续空白为单个空格并截断超长文本，确保每条日志仅占一行。</summary>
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

    internal static string FormatTimestamp(DateTimeOffset timestamp)
        => Normalize(timestamp).ToString("O", CultureInfo.InvariantCulture);

    private static DateOnly Today() => DateOnly.FromDateTime(DateTime.Now);

    private static DateOnly ToLocalDate(DateTimeOffset timestamp)
        => DateOnly.FromDateTime(Normalize(timestamp).DateTime);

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

        // 按日期升序删除直到总容量不超限；遇到当日文件即停止以保护正在写入的日志。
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
            return entries;
        }

        entries.Sort(static (left, right) => left.Date.CompareTo(right.Date));
        return entries;
    }

    private sealed class LogFileEntry(DateOnly date, string path, long length)
    {
        internal DateOnly Date { get; } = date;
        internal string Path { get; } = path;
        internal long Length { get; } = length;
        internal bool Deleted { get; set; }
    }
}
