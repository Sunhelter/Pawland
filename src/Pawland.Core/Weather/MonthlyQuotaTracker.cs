using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Pawland.Core.Capsules;
using Pawland.Core.Storage;

namespace Pawland.Core.Weather;

/// <summary>
/// 和风天气的月度出站请求计数保护（ADR-0007）。计数按月落盘，跨月自动归零；
/// 达到上限或计数文件写入失败时拒绝发起请求，确保不超出月度配额。
/// </summary>
/// <remarks>
/// 计数文件与快照缓存同属本地状态，不含任何凭据；写入通过原子替换完成，
/// 多实例并发调用由进程内锁与原子替换保证不会读取到不完整内容。
/// </remarks>
public sealed class MonthlyQuotaTracker
{
    /// <summary>默认月度请求上限，对应和风免费额度并留出余量（5,000 次 / 月）。</summary>
    public const int DefaultMonthlyLimit = 5000;

    private readonly Lock _gate = new();
    private readonly string _filePath;
    private readonly int _monthlyLimit;
    private readonly Func<DateTimeOffset> _clock;
    private readonly JsonTypeInfo<MonthlyQuotaState> _typeInfo = CapsulesJsonContext.Default.MonthlyQuotaState;

    /// <summary>构造月度请求计数追踪器。</summary>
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

    /// <summary>计数文件完整路径。</summary>
    public string FilePath => _filePath;

    /// <summary>月度请求上限。</summary>
    public int MonthlyLimit => _monthlyLimit;

    /// <summary>读取当前计数状态，跨月时按已归零处理。</summary>
    /// <returns>当月计数快照；文件缺失、损坏或暂时无法读取时返回计数为 0 的新实例。</returns>
    public MonthlyQuotaState ReadState()
    {
        lock (_gate)
        {
            DateTimeOffset now = _clock();
            return ReadStateCore(now) ?? NewMonthState(now);
        }
    }

    /// <summary>尝试消耗一次月度请求配额并持久化计数。</summary>
    /// <returns>计数已成功落盘且可发起请求时为 <see langword="true"/>；已达上限、文件被占用或写入失败时为 <see langword="false"/>。</returns>
    public bool TryConsume()
    {
        lock (_gate)
        {
            DateTimeOffset now = _clock();
            MonthlyQuotaState? state = ReadStateCore(now);

            // 无法读取已有计数时拒绝放行，避免按 0 覆盖当月累计值导致配额限制失效。
            if (state is null)
            {
                return false;
            }

            if (state.Count >= _monthlyLimit)
            {
                return false;
            }

            state.Count++;

            return TryWrite(state);
        }
    }

    /// <summary>从磁盘读取并校验当月计数状态。</summary>
    /// <param name="now">当前时间，用于判定是否跨月。</param>
    /// <returns>当月计数状态；文件被占用等暂时无法读取情形返回 <see langword="null"/>。</returns>
    private MonthlyQuotaState? ReadStateCore(DateTimeOffset now)
    {
        if (!File.Exists(_filePath))
        {
            return NewMonthState(now);
        }

        MonthlyQuotaState? state;
        try
        {
            using var stream = new FileStream(
                _filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read | FileShare.Delete);

            state = JsonSerializer.Deserialize(stream, _typeInfo);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            // 内容损坏与文件缺失同等处理：从当月 0 重新计数。
            return NewMonthState(now);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 文件被占用或权限不足属于暂时无法读取，由调用方拒绝本次请求。
            return null;
        }

        if (state is null || state.Year != now.Year || state.Month != now.Month || state.Count < 0)
        {
            return NewMonthState(now);
        }

        return state;
    }

    private static MonthlyQuotaState NewMonthState(DateTimeOffset now)
        => new() { Year = now.Year, Month = now.Month, Count = 0 };

    /// <summary>原子写入计数状态。</summary>
    /// <returns>写入成功时为 <see langword="true"/>；目录不可写等磁盘错误时为 <see langword="false"/>。</returns>
    private bool TryWrite(MonthlyQuotaState state)
    {
        try
        {
            AtomicFile.WriteJson(_filePath, state, _typeInfo);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
