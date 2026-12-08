namespace Pawland.Core.Location;

/// <summary>
/// 自动定位服务的契约（ADR-0007）。城市本身由 <see cref="ICurrentPlaceService"/> 持有，
/// 本接口只暴露探测状态与触发入口，探测成功后写入当前城市。
/// </summary>
public interface IAutoLocationService
{
    /// <summary>本次探测的状态。</summary>
    LocationProbeState State { get; }

    /// <summary>状态发生变化时触发，回到界面线程由订阅方自行调度。</summary>
    event EventHandler? StateChanged;

    /// <summary>确保当前城市可用，必要时执行一次探测。</summary>
    /// <param name="force">为 <see langword="true"/> 时忽略有效期强制重新探测。</param>
    /// <param name="cancellationToken">调用方的取消令牌，只影响本次等待，不中止共享探测。</param>
    /// <returns>可用位置；探测失败时为 <see langword="null"/>，此时当前城市保持不变。</returns>
    Task<LocationPlace?> EnsureLocatedAsync(bool force = false, CancellationToken cancellationToken = default);

    /// <summary>让自动定位结果失效并使在途探测的结果不再回写；由手动选择确定的城市保留。</summary>
    void Reset();
}
