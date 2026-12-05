namespace Pawland.Core.Capsules;

/// <summary>
/// 模型用量快照的离线缓存内容（ADR-0007）。仅保存每个来源最近一次「成功」的快照，
/// 不保存错误信息与事件日志，避免缓存文件演化为排障日志。
/// </summary>
public sealed class AiQuotaCacheState
{
    private IReadOnlyList<AiQuotaSnapshot> _snapshots = [];

    /// <summary>缓存写入时刻。</summary>
    public DateTimeOffset SavedAt { get; set; }

    /// <summary>各来源最近一次成功的快照；反序列化到 <c>null</c> 时退回空集合。</summary>
    public IReadOnlyList<AiQuotaSnapshot> Snapshots
    {
        get => _snapshots;
        set => _snapshots = value ?? [];
    }

    /// <summary>按来源查找缓存的快照。</summary>
    /// <returns>该来源的快照；缓存中不存在时返回 <see langword="null"/>。</returns>
    public AiQuotaSnapshot? Find(AiQuotaProviderKind provider)
    {
        foreach (AiQuotaSnapshot snapshot in _snapshots)
        {
            if (snapshot is not null && snapshot.Provider == provider)
            {
                return snapshot;
            }
        }

        return null;
    }
}
