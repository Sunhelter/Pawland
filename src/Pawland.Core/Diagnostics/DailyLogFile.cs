using System.Globalization;
using System.Text;

namespace Pawland.Core.Diagnostics;

/// <summary>
/// 按天分文件的日志写入器：目录下每天一个 <c>yyyyMMdd.log</c>，追加写入，磁盘异常静默。
/// </summary>
/// <remarks>
/// <para>不再按大小轮转：文件名本身就带日期，跨天自然分文件，旧日期文件原样保留，由用户自行清理。</para>
/// <para>每条严格占一行：控制字符与连续空白折叠成单个空格，超长内容截断。</para>
/// </remarks>
internal sealed class DailyLogFile
{
    /// <summary>单条日志的最大字符数。</summary>
    private const int MaxMessageLength = 512;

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

    /// <summary>取某个时刻对应的日志文件路径。</summary>
    /// <param name="timestamp">写入时刻，按本地日期归档。</param>
    /// <returns>形如 <c>logs\20261203.log</c> 的完整路径。</returns>
    internal string FilePathFor(DateTimeOffset timestamp)
        => Path.Combine(
            _directory,
            string.Concat(
                timestamp.ToLocalTime().ToString("yyyyMMdd", CultureInfo.InvariantCulture),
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

    internal static string FormatTimestamp(DateTimeOffset timestamp)
        => timestamp.ToString("O", CultureInfo.InvariantCulture);
}
