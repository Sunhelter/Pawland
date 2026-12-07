namespace Pawland.Core.Location;

/// <summary>自动定位的显式状态（ADR-0007）。</summary>
public enum LocationProbeState
{
    /// <summary>尚未定位，或定位结果已被重置。</summary>
    Idle,

    /// <summary>探测进行中。</summary>
    Locating,

    /// <summary>已取得有效位置。</summary>
    Resolved,

    /// <summary>最近一次探测未取得有效位置。</summary>
    Failed,
}
