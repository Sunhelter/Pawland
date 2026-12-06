using Pawland.Core.Capsules;

namespace Pawland.Core.AiQuota.Bridge;

/// <summary>
/// 桥接服务的运行态只读快照（ADR-0008）：供设置页展示「上次同步 / 脚本版本 / 来源」，
/// 并记录脚本最近一次询问计划的时刻与其上报的轮询间隔，用于「立即刷新」排队倒计时。
/// </summary>
/// <param name="LastSyncAt">最近一次被接受的同步时刻。</param>
/// <param name="LastScriptVersion">最近一次同步所带的脚本版本，未提供时为 <see langword="null"/>。</param>
/// <param name="LastSyncedProvider">最近一次同步的来源。</param>
/// <param name="LastPlanCheckAt">最近一次通过鉴权的计划检查时刻；从未检查过时为 <see langword="null"/>。</param>
/// <param name="ScriptPollIntervalSeconds">脚本最近经 <c>X-Pawland-Poll-Seconds</c> 上报的有效间隔；未上报时为 <see langword="null"/>。</param>
/// <remarks>
/// 后两个字段仅保存在内存中：桥接重建或应用重启即清空，界面显示「等待浏览器脚本唤醒…」，
/// 避免使用过期的轮询节拍估算倒计时。
/// </remarks>
public sealed record QuotaBridgeRuntimeState(
    DateTimeOffset? LastSyncAt,
    string? LastScriptVersion,
    AiQuotaProviderKind? LastSyncedProvider,
    DateTimeOffset? LastPlanCheckAt = null,
    int? ScriptPollIntervalSeconds = null)
{
    /// <summary>尚未同步过任何来源。</summary>
    public static QuotaBridgeRuntimeState Empty { get; } = new(null, null, null);

    /// <summary>是否已经同步过。</summary>
    public bool HasSynced => LastSyncAt is not null;

    /// <summary>脚本是否已经询问过计划。</summary>
    public bool HasPlanCheck => LastPlanCheckAt is not null;
}

/// <summary>桥接服务摄入快照后的事件参数。</summary>
public sealed class QuotaBridgeSnapshotEventArgs : EventArgs
{
    /// <summary>初始化桥接快照摄入事件参数。</summary>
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
