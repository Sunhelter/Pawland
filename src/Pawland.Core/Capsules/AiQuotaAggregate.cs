namespace Pawland.Core.Capsules;

/// <summary>
/// 多源 AI 额度的聚合结果（ADR-0007）。收起态胶囊只展示「最紧」的百分比窗口，
/// 展开态再按来源分别展示明细。
/// </summary>
/// <remarks>
/// 调用方只应传入已启用的来源快照；本类型不读取配置，避免 Core 内部出现
/// 「聚合器反向依赖设置模型」的耦合。
/// </remarks>
public sealed class AiQuotaAggregate
{
    /// <summary>没有任何可用窗口或来源时的空聚合结果。</summary>
    public static AiQuotaAggregate Empty { get; } = new();

    /// <summary>最紧窗口所属的来源；没有百分比窗口时为 <see langword="null"/>。</summary>
    public AiQuotaProviderKind? TightestProvider { get; private init; }

    /// <summary>最紧窗口的标签；没有百分比窗口时为 <see langword="null"/>。</summary>
    public string? TightestLabel { get; private init; }

    /// <summary>最紧窗口的剩余百分比（0 到 100）。</summary>
    public double? TightestRemainingPercent { get; private init; }

    /// <summary>最紧窗口的剩余比例（0 到 1），供进度条直接使用。</summary>
    public double? TightestRemainingRatio { get; private init; }

    /// <summary>参与聚合的来源数量（按 <see cref="AiQuotaSnapshot.Provider"/> 去重）。</summary>
    public int ProviderCount { get; private init; }

    /// <summary>其中采集失败的来源数量。</summary>
    public int FailedProviderCount { get; private init; }

    /// <summary>聚合若干来源快照，取出所有百分比窗口中最小的剩余比例。</summary>
    /// <param name="snapshots">已启用来源的快照集合，允许为 <see langword="null"/> 元素。</param>
    /// <returns>聚合结果；没有任何可用百分比窗口时返回空结果，不抛异常。</returns>
    public static AiQuotaAggregate Create(IEnumerable<AiQuotaSnapshot> snapshots)
    {
        ArgumentNullException.ThrowIfNull(snapshots);

        var providers = new HashSet<AiQuotaProviderKind>();
        var failedProviders = new HashSet<AiQuotaProviderKind>();
        double? tightestPercent = null;
        AiQuotaProviderKind? tightestProvider = null;
        string? tightestLabel = null;

        foreach (AiQuotaSnapshot snapshot in snapshots)
        {
            if (snapshot is null)
            {
                continue;
            }

            providers.Add(snapshot.Provider);

            if (!snapshot.Succeeded)
            {
                failedProviders.Add(snapshot.Provider);
                continue;
            }

            foreach (QuotaWindow window in snapshot.Windows)
            {
                if (window?.RemainingPercent is not double percent || !double.IsFinite(percent))
                {
                    continue;
                }

                double clamped = Math.Clamp(percent, 0.0, 100.0);
                if (tightestPercent is null || clamped < tightestPercent.Value)
                {
                    tightestPercent = clamped;
                    tightestProvider = snapshot.Provider;
                    tightestLabel = window.Label;
                }
            }
        }

        return new AiQuotaAggregate
        {
            TightestProvider = tightestProvider,
            TightestLabel = tightestLabel,
            TightestRemainingPercent = tightestPercent,
            TightestRemainingRatio = tightestPercent is null ? null : tightestPercent.Value / 100.0,
            ProviderCount = providers.Count,
            FailedProviderCount = failedProviders.Count,
        };
    }
}
