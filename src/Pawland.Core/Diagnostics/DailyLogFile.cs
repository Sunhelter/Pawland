using System.Globalization;
using System.Text;

namespace Pawland.Core.Diagnostics;

/// <summary>
/// 按天分文件的日志写入器：目录下每天一个 <c>yyyyMMdd.log</c>，追加写入，磁盘异常静默。
/// </summary>
/// <remarks>
/// <para>不再按大小轮转：文件名本身就带日期，跨天自然分文件，旧日期文件原样保留，由用户自行清理。</para>
/// <para>时间口径：文件名日期与行首时间戳都先经 <see cref="Normalize"/> 换算成本机时间再取值，
/// 两者恒定落在同一天，不会因传入偏移量与运行机时区不同而跨天错位；运行时传 <see cref="DateTimeOffset.Now"/>，
/// 换算前后一致，等价于按本机日期归档。</para>
/// <para>每条严格占一行：控制字符与连续空白折叠成单个空格，超长内容截断。</para>
/// </remarks>
internal sealed class DailyLogFile
{
    /// <summary>
    /// 单条日志的最大字符数。
    /// </summary>
    /// <remarks>
    /// 临时放大到 64K：定位 WorkBuddy 401 需要把完整 <c>Cookie</c> 头（约 7.7K 字符）写进日志，
    /// 512 的上限会把内容截断成误导性的半截。诊断结束后恢复 512。
    /// </remarks>
    private const int MaxMessageLength = 65536;

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly Lock _gate = new();
    private readonly string _directory;

    /// <param name="directory">日志目录；文件按写入时刻的本地日期命名。</param>
    /// <exception cref="ArgumentException"><paramref name="directory"/> 为空。</exception>
    internal DailyLogFile(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _directory = directory;
    }

    internal string DirectoryPath => _directory;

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

    /// <summary>取某个时刻对应的日志文件路径。</summary>
    /// <param name="timestamp">写入时刻；换算成本机时间后取其日期。</param>
    /// <returns>形如 <c>logs\20261203.log</c> 的完整路径。</returns>
    internal string FilePathFor(DateTimeOffset timestamp)
        => Path.Combine(
            _directory,
            string.Concat(
                Normalize(timestamp).ToString("yyyyMMdd", CultureInfo.InvariantCulture),
                ".log"));

    // 磁盘异常静默忽略：记日志失败不能反过来影响主流程。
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
                // 日志落盘失败不能反过来影响主流程。
            }
        }
    }

    // 控制字符与连续空白折叠成单个空格，保证每条日志严格占一行。
    internal static string Sanitize(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        var builder = new StringBuilder(Math.Min(value.Length, MaxMessageLength));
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

    /// <summary>把时刻格式化成行首时间戳：ISO 8601 往返格式，时区偏移取本机时区。</summary>
    /// <param name="timestamp">原始时刻，偏移量可以是任意时区。</param>
    /// <remarks>与文件名日期共用 <see cref="Normalize"/> 的换算结果，保证两处日期一致。</remarks>
    internal static string FormatTimestamp(DateTimeOffset timestamp)
        => Normalize(timestamp).ToString("O", CultureInfo.InvariantCulture);
}
