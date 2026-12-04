using Pawland.Core.Capsules;

namespace Pawland.Core.AiQuota;

/// <summary>
/// 一次外部快照摄入的结论（ADR-0008）：是否真的生效，以及生效后的快照。
/// </summary>
/// <param name="Applied">是否写进了胶囊列表；来源未启用或未注册时为 <see langword="false"/>。</param>
/// <param name="Snapshot">生效后的快照；未生效时是调用方送来的原件，没有被采纳。</param>
/// <param name="Message">未生效时的中文原因；生效时为 <see langword="null"/>。</param>
public readonly record struct AiQuotaIngestResult(bool Applied, AiQuotaSnapshot Snapshot, string? Message)
{
    /// <summary>采纳后的结论。</summary>
    /// <param name="snapshot">已生效的快照。</param>
    internal static AiQuotaIngestResult Accepted(AiQuotaSnapshot snapshot) => new(true, snapshot, null);

    /// <summary>被拒绝时的结论。</summary>
    /// <param name="snapshot">调用方送来的快照。</param>
    /// <param name="message">中文原因。</param>
    internal static AiQuotaIngestResult Ignored(AiQuotaSnapshot snapshot, string message) => new(false, snapshot, message);
}

/// <summary>
/// 外部通道（篡改猴脚本桥接）送入快照并生效后的事件参数，供宿主驱动灵动岛与设置页即时重绘。
/// </summary>
public sealed class AiQuotaSnapshotIngestedEventArgs : EventArgs
{
    /// <param name="snapshot">本次生效后的快照。</param>
    public AiQuotaSnapshotIngestedEventArgs(AiQuotaSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        Snapshot = snapshot;
    }

    /// <summary>本次生效后的快照，可能是失败快照（此时 <see cref="AiQuotaSnapshot.IsStale"/> 为真）。</summary>
    public AiQuotaSnapshot Snapshot { get; }
}
