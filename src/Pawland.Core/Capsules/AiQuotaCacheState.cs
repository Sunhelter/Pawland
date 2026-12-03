namespace Pawland.Core.Capsules;

/// <summary>
/// AI 额度快照的离线缓存内容（ADR-0007）。只保存每个来源最近一次**成功**的快照，
/// 不保存错误信息与事件日志，避免缓存文件变成排障日志。
/// </summary>
public sealed class AiQuotaCacheState
{
    private IReadOnlyList<AiQuotaSnapshot> _snapshots = [];

    public DateTimeOffset SavedAt { get; set; }

    /// <summary>各来源最近一次成功的快照；反序列化到 <c>null</c> 时退回空集合。</summary>
    public IReadOnlyList<AiQuotaSnapshot> Snapshots
    {
        get => _snapshots;
        set => _snapshots = value ?? [];
    }

    /// <summary>按来源查找缓存的快照。</summary>
    /// <returns>该来源的快照；缓存里没有时返回 <see langword="null"/>。</returns>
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
