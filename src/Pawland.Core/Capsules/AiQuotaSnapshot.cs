namespace Pawland.Core.Capsules;

/// <summary>
/// 单个 AI 额度来源的快照（ADR-0007）。采集失败也必须返回实例，
/// 由 <see cref="Succeeded"/> 与 <see cref="ErrorMessage"/> 说明情况，不能影响其他来源展示。
/// </summary>
public sealed class AiQuotaSnapshot
{
    private IReadOnlyList<QuotaWindow> _windows = [];

    /// <summary>额度来源。</summary>
    public AiQuotaProviderKind Provider { get; set; }

    /// <summary>用于界面展示的来源名称，默认可由采集端填入站点名。</summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>套餐名，例如「Google AI Pro」；未知时为空串。</summary>
    public string PlanName { get; set; } = string.Empty;

    /// <summary>账号标识（脱敏后的邮箱或昵称）；未知时为空串。</summary>
    public string AccountLabel { get; set; } = string.Empty;

    /// <summary>快照生成时刻。</summary>
    public DateTimeOffset FetchedAt { get; set; }

    /// <summary>该来源下的所有额度窗口；反序列化到 <c>null</c> 时自动退回空集合。</summary>
    public IReadOnlyList<QuotaWindow> Windows
    {
        get => _windows;
        set => _windows = value ?? [];
    }

    /// <summary>本次采集是否成功。</summary>
    public bool Succeeded { get; set; } = true;

    /// <summary>采集失败的原因摘要；成功时为 <see langword="null"/>。</summary>
    public string? ErrorMessage { get; set; }

    /// <summary>是否直接取自离线缓存。</summary>
    public bool IsStale { get; set; }

    /// <summary>取该来源中百分比窗口的最紧剩余比例。</summary>
    /// <returns>0 到 100 的百分比；没有可用百分比窗口时为 <see langword="null"/>。</returns>
    public double? TightestRemainingPercent()
    {
        double? tightest = null;

        foreach (QuotaWindow window in _windows)
        {
            if (window?.RemainingPercent is not double percent || !double.IsFinite(percent))
            {
                continue;
            }

            double clamped = Math.Clamp(percent, 0.0, 100.0);
            if (tightest is null || clamped < tightest.Value)
            {
                tightest = clamped;
            }
        }

        return tightest;
    }
}
