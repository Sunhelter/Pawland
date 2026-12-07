namespace Pawland.Core.Location;

/// <summary>
/// 独立自动定位服务的只读契约（ADR-0007）。状态、位置与定位时刻都通过属性读取，
/// 状态变化通过 <see cref="StateChanged"/> 通知订阅方。
/// </summary>
public interface IAutoLocationService
{
    /// <summary>当前定位状态。</summary>
    LocationProbeState State { get; }

    /// <summary>最近一次成功定位的位置；从未定位成功时为 <see langword="null"/>。</summary>
    LocationPlace? Current { get; }

    /// <summary>最近一次成功定位的时刻；从未定位成功时为 <see langword="null"/>。</summary>
    DateTimeOffset? ResolvedAt { get; }

    /// <summary>状态发生变化时触发，回到 UI 线程由订阅方自行调度。</summary>
    event EventHandler? StateChanged;

    /// <summary>确保已取得位置，必要时执行一次探测。</summary>
    /// <param name="force">为 <see langword="true"/> 时忽略有效期强制重新探测。</param>
    /// <param name="cancellationToken">调用方的取消令牌，只影响本次等待，不中止共享探测。</param>
    /// <returns>可用位置；探测失败时为 <see langword="null"/>。</returns>
    Task<LocationPlace?> EnsureLocatedAsync(bool force = false, CancellationToken cancellationToken = default);

    /// <summary>清除内存与磁盘中的定位结果，并使在途探测的结果不再回写。</summary>
    void Reset();
}
