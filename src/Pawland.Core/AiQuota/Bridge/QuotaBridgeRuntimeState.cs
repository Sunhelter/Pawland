using Pawland.Core.Capsules;

namespace Pawland.Core.AiQuota.Bridge;

/// <summary>
/// 桥接服务的运行态只读快照（ADR-0008）：给 PR 2 的设置页展示「上次同步 / 脚本版本 / 来源」用。
/// </summary>
/// <param name="LastSyncAt">最近一次被接受的同步时刻。</param>
/// <param name="LastScriptVersion">最近一次同步所带的脚本版本，未提供时为 <see langword="null"/>。</param>
/// <param name="LastSyncedProvider">最近一次同步的来源。</param>
public sealed record QuotaBridgeRuntimeState(
    DateTimeOffset? LastSyncAt,
    string? LastScriptVersion,
    AiQuotaProviderKind? LastSyncedProvider)
{
    /// <summary>还没有同步过任何来源。</summary>
    public static QuotaBridgeRuntimeState Empty { get; } = new(null, null, null);

    /// <summary>是否已经同步过。</summary>
    public bool HasSynced => LastSyncAt is not null;
}

/// <summary>桥接服务摄入快照后的事件参数。</summary>
public sealed class QuotaBridgeSnapshotEventArgs : EventArgs
{
    /// <param name="snapshot">本次生效后的快照。</param>
    /// <param name="state">更新后的运行态。</param>
    public QuotaBridgeSnapshotEventArgs(AiQuotaSnapshot snapshot, QuotaBridgeRuntimeState state)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(state);

        Snapshot = snapshot;
        State = state;
    }

    /// <summary>本次生效后的快照，失败时带中文原因且 <see cref="AiQuotaSnapshot.IsStale"/> 为真。</summary>
    public AiQuotaSnapshot Snapshot { get; }

    /// <summary>更新后的运行态。</summary>
    public QuotaBridgeRuntimeState State { get; }
}
