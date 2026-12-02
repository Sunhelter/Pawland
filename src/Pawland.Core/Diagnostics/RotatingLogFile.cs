using System.Globalization;
using System.Text;

namespace Pawland.Core.Diagnostics;

/// <summary>
/// 单文件轮转日志的底层写入器：建目录、追加、超限轮转，失败静默。
/// </summary>
/// <remarks>
/// <para>额度日志与应用错误日志只是格式不同，落盘行为完全一致，统一走这里，
/// 避免两套轮转与清洗逻辑各自演化。</para>
/// <para>每条严格占一行：控制字符与连续空白折叠成单个空格，超长内容截断。</para>
/// </remarks>
internal sealed class RotatingLogFile
{
    /// <summary>默认单文件大小上限（256 KB）。</summary>
    internal const long DefaultMaxBytes = 256 * 1024;

    /// <summary>单条日志的最大字符数。</summary>
    private const int MaxMessageLength = 512;

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly Lock _gate = new();
    private readonly string _filePath;
    private readonly long _maxBytes;

    /// <summary>构造写入器。</summary>
    /// <param name="filePath">目标日志文件的完整路径。</param>
    /// <param name="maxBytes">单文件大小上限（字节），必须大于 0。</param>
    /// <exception cref="ArgumentException"><paramref name="filePath"/> 为空。</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxBytes"/> 小于等于 0。</exception>
    internal RotatingLogFile(string filePath, long maxBytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);

        _filePath = filePath;
        _maxBytes = maxBytes;
    }

    internal string FilePath => _filePath;

    internal long MaxBytes => _maxBytes;

    internal string BackupFilePath => _filePath + ".1.log";

    // 磁盘异常静默忽略：记日志失败不能反过来影响主流程。
    internal void Append(string line)
    {
        lock (_gate)
        {
            try
            {
                string? directory = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                RotateIfNeeded();
                File.AppendAllText(_filePath, line + Environment.NewLine, Utf8NoBom);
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

    private void RotateIfNeeded()
    {
        if (!File.Exists(_filePath))
        {
            return;
        }

        if (new FileInfo(_filePath).Length < _maxBytes)
        {
            return;
        }

        File.Move(_filePath, BackupFilePath, overwrite: true);
    }
}
