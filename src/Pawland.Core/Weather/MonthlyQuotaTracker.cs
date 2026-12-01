using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Pawland.Core.Capsules;

namespace Pawland.Core.Weather;

/// <summary>
/// 和风天气的月度出站请求计数保护（ADR-0007）。计数按月落盘，跨月自动归零；
/// 达到上限或计数文件写不进去时直接拒绝发起请求，宁可少刷新一次也不超额。
/// </summary>
/// <remarks>
/// 计数文件与快照缓存同属本地状态，不含任何凭据；写入沿用临时文件 + 原子替换，
/// 多实例并发调用由进程内锁与文件替换共同保证不会读到半截内容。
/// </remarks>
public sealed class MonthlyQuotaTracker
{
    /// <summary>默认月度请求上限，留出余量对应和风免费额度的 5,000 次/月。</summary>
    public const int DefaultMonthlyLimit = 5000;

    private const string TempFileSuffix = ".tmp";

    private readonly Lock _gate = new();
    private readonly string _filePath;
    private readonly int _monthlyLimit;
    private readonly Func<DateTimeOffset> _clock;
    private readonly JsonTypeInfo<MonthlyQuotaState> _typeInfo = CapsulesJsonContext.Default.MonthlyQuotaState;

    /// <param name="filePath">计数文件的完整路径，目录在写入时自动创建。</param>
    /// <param name="monthlyLimit">月度请求上限，必须大于 0。</param>
    /// <param name="clock">取当前时间的委托，便于测试跨月边界。</param>
    public MonthlyQuotaTracker(string filePath, int monthlyLimit = DefaultMonthlyLimit, Func<DateTimeOffset>? clock = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(monthlyLimit);

        _filePath = filePath;
        _monthlyLimit = monthlyLimit;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    /// <summary>计数文件路径。</summary>
    public string FilePath => _filePath;

    /// <summary>月度请求上限。</summary>
    public int MonthlyLimit => _monthlyLimit;

    /// <summary>读取当前计数状态，跨月时按已归零处理。</summary>
    /// <returns>当月计数快照；文件缺失或损坏时返回计数为 0 的新实例。</returns>
    public MonthlyQuotaState ReadState()
    {
        lock (_gate)
        {
            return ReadStateCore(_clock());
        }
    }

    /// <summary>尝试为一次出站请求计数。</summary>
    /// <returns>计数已成功落盘、可以发起请求时为 <see langword="true"/>；已达上限或落盘失败时为 <see langword="false"/>。</returns>
    public bool TryConsume()
    {
        lock (_gate)
        {
            MonthlyQuotaState state = ReadStateCore(_clock());
            if (state.Count >= _monthlyLimit)
            {
                return false;
            }

            state.Count++;

            // 落盘失败就不发请求：否则计数清零后可能一路超额调用。
            return TryWrite(state);
        }
    }

    /// <summary>读取计数文件；不存在、损坏或读不到时都按当月零计数处理。</summary>
    /// <param name="now">当前时间，用于判定是否跨月。</param>
    private MonthlyQuotaState ReadStateCore(DateTimeOffset now)
    {
        MonthlyQuotaState? state = null;

        try
        {
            if (File.Exists(_filePath))
            {
                using var stream = new FileStream(
                    _filePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read | FileShare.Delete);

                state = JsonSerializer.Deserialize(stream, _typeInfo);
            }
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            // 计数只是保护措施，读不到就当作当月尚未计数，避免把功能彻底卡死。
            state = null;
        }

        if (state is null || state.Year != now.Year || state.Month != now.Month || state.Count < 0)
        {
            return new MonthlyQuotaState { Year = now.Year, Month = now.Month, Count = 0 };
        }

        return state;
    }

    /// <summary>原子写入计数状态。</summary>
    /// <param name="state">要写入的状态。</param>
    /// <returns>写入成功时为 <see langword="true"/>；目录不可写等磁盘错误时为 <see langword="false"/>。</returns>
    private bool TryWrite(MonthlyQuotaState state)
    {
        string tempPath = _filePath + "." + Guid.NewGuid().ToString("N") + TempFileSuffix;

        try
        {
            string? directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, state, _typeInfo);
                stream.Flush(flushToDisk: true);
            }

            try
            {
                File.Replace(tempPath, _filePath, destinationBackupFileName: null, ignoreMetadataErrors: true);
            }
            catch (FileNotFoundException)
            {
                File.Move(tempPath, _filePath, overwrite: true);
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            try
            {
                File.Delete(tempPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 临时文件残留不影响计数结果。
            }
        }
    }
}
