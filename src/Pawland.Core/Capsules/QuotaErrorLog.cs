using System.Globalization;
using System.Text;

namespace Pawland.Core.Capsules;

/// <summary>
/// AI 额度采集的本地诊断错误日志（ADR-0007）。
/// 只记录时间戳、来源、触发路径、会话保存时刻/存活时长与脱敏错误摘要，绝不写入 Cookie、Token 或 API Key。
/// </summary>
/// <remarks>
/// 单文件超过 <see cref="MaxBytes"/> 时轮转到 <c>.1.log</c>（覆盖旧备份），限制磁盘占用；
/// 任何磁盘读写异常都在内部消化，不影响额度采集与 UI 主流程。
/// </remarks>
public sealed class QuotaErrorLog
{
    /// <summary>默认单文件大小上限（256 KB）。</summary>
    public const long DefaultMaxBytes = 256 * 1024;

    /// <summary>单条日志中错误摘要的最大字符数。</summary>
    private const int MaxMessageLength = 512;

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly Lock _gate = new();
    private readonly string _filePath;
    private readonly long _maxBytes;

    /// <summary>构造错误日志写入器。</summary>
    /// <param name="filePath">目标日志文件的完整路径。</param>
    /// <param name="maxBytes">单文件大小上限（字节），必须大于 0。</param>
    /// <exception cref="ArgumentException"><paramref name="filePath"/> 为空。</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxBytes"/> 小于等于 0。</exception>
    public QuotaErrorLog(string filePath, long maxBytes = DefaultMaxBytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);

        _filePath = filePath;
        _maxBytes = maxBytes;
    }

    /// <summary>当前日志文件的完整路径。</summary>
    public string FilePath => _filePath;

    /// <summary>单文件大小上限（字节）。</summary>
    public long MaxBytes => _maxBytes;

    /// <summary>轮转备份文件路径（<c>&lt;filePath&gt;.1.log</c>）。</summary>
    public string BackupFilePath => _filePath + ".1.log";

    /// <summary>把一条错误记录格式化为单行文本，便于离线单测与人工检索。</summary>
    /// <param name="timestamp">错误发生时刻。</param>
    /// <param name="provider">来源标识；全局异常可传 <see langword="null"/>。</param>
    /// <param name="trigger">触发路径（如 <c>staggered</c> / <c>manual-all</c> / <c>manual-single</c>）。</param>
    /// <param name="message">中文错误摘要。</param>
    /// <param name="sessionSavedAt">触发刷新前已保存会话的时刻；用于观察网页会话有效期。</param>
    /// <returns>不含换行符的单行日志文本。</returns>
    public static string FormatEntry(
        DateTimeOffset timestamp,
        AiQuotaProviderKind? provider,
        string trigger,
        string? message,
        DateTimeOffset? sessionSavedAt = null)
    {
        string providerTag = provider is AiQuotaProviderKind kind ? kind.ToString() : "All";
        string safeTrigger = Sanitize(trigger, fallback: "unknown");
        string safeMessage = Sanitize(message, fallback: "(empty)");

        var builder = new StringBuilder(160);
        builder.Append(timestamp.ToString("O", CultureInfo.InvariantCulture));
        builder.Append(" [").Append(providerTag).Append(']');
        builder.Append(" trigger=").Append(safeTrigger);

        if (sessionSavedAt is DateTimeOffset savedAt && savedAt != default)
        {
            TimeSpan age = timestamp - savedAt;
            if (age < TimeSpan.Zero)
            {
                age = TimeSpan.Zero;
            }

            builder.Append(" session_saved_at=").Append(savedAt.ToString("O", CultureInfo.InvariantCulture));
            builder.Append(" session_age=").Append(FormatDuration(age));
        }

        builder.Append(" | ").Append(safeMessage);
        return builder.ToString();
    }

    /// <summary>向日志文件追加一条错误记录；磁盘异常静默忽略。</summary>
    /// <param name="timestamp">错误发生时刻。</param>
    /// <param name="provider">来源标识；全局异常可传 <see langword="null"/>。</param>
    /// <param name="trigger">触发路径。</param>
    /// <param name="message">中文错误摘要。</param>
    /// <param name="sessionSavedAt">触发刷新前已保存会话的时刻。</param>
    public void Append(
        DateTimeOffset timestamp,
        AiQuotaProviderKind? provider,
        string trigger,
        string? message,
        DateTimeOffset? sessionSavedAt = null)
    {
        string line = FormatEntry(timestamp, provider, trigger, message, sessionSavedAt);

        lock (_gate)
        {
            try
            {
                string? directory = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                RotateIfNeededCore();
                File.AppendAllText(_filePath, line + Environment.NewLine, Utf8NoBom);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 日志落盘失败绝不阻断额度采集与界面。
            }
        }
    }

    /// <summary>若当前文件已达到体积上限则轮转到备份文件。</summary>
    private void RotateIfNeededCore()
    {
        if (!File.Exists(_filePath))
        {
            return;
        }

        long length = new FileInfo(_filePath).Length;
        if (length < _maxBytes)
        {
            return;
        }

        File.Move(_filePath, BackupFilePath, overwrite: true);
    }

    /// <summary>把时间跨度格式化为紧凑可读文本（如 <c>2d4h15m</c>、<c>42m10s</c>）。</summary>
    /// <param name="duration">非负时间跨度。</param>
    private static string FormatDuration(TimeSpan duration)
    {
        if (duration.TotalDays >= 1.0)
        {
            return string.Create(
                CultureInfo.InvariantCulture,
                $"{(int)duration.TotalDays}d{duration.Hours}h{duration.Minutes}m");
        }

        if (duration.TotalHours >= 1.0)
        {
            return string.Create(
                CultureInfo.InvariantCulture,
                $"{duration.Hours}h{duration.Minutes}m{duration.Seconds}s");
        }

        if (duration.TotalMinutes >= 1.0)
        {
            return string.Create(
                CultureInfo.InvariantCulture,
                $"{duration.Minutes}m{duration.Seconds}s");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{(int)duration.TotalSeconds}s");
    }

    /// <summary>清除控制字符与换行并截断超长文本，保证每条日志严格占一行。</summary>
    /// <param name="value">原始文本。</param>
    /// <param name="fallback">为空时的回退文本。</param>
    private static string Sanitize(string? value, string fallback)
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
}
