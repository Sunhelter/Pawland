namespace Pawland.Core.Capsules;

/// <summary>
/// 单个模型用量来源的快照（ADR-0007）。同步或拉取失败也须返回实例，
/// 由 <see cref="Succeeded"/> 与 <see cref="ErrorMessage"/> 说明原因，不影响其他来源展示。
/// </summary>
public sealed class AiQuotaSnapshot
{
    private IReadOnlyList<QuotaWindow> _windows = [];

    /// <summary>来源类型标识。</summary>
    public AiQuotaProviderKind Provider { get; set; }

    /// <summary>面向界面的来源展示名称。</summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>套餐名称，例如「Google AI Pro」；未知时为空串。</summary>
    public string PlanName { get; set; } = string.Empty;

    /// <summary>脱敏后的账号标识（邮箱或昵称）；未知时为空串。</summary>
    public string AccountLabel { get; set; } = string.Empty;

    /// <summary>本次快照的数据获取时刻。</summary>
    public DateTimeOffset FetchedAt { get; set; }

    /// <summary>该来源下的所有额度窗口；反序列化到 <see langword="null"/> 时退回空集合。</summary>
    public IReadOnlyList<QuotaWindow> Windows
    {
        get => _windows;
        set => _windows = value ?? [];
    }

    /// <summary>本次同步或拉取是否成功。</summary>
    public bool Succeeded { get; set; } = true;

    /// <summary>失败原因摘要；成功时为 <see langword="null"/>。</summary>
    public string? ErrorMessage { get; set; }

    /// <summary>当前快照是否为失败后回退展示的历史缓存副本。</summary>
    public bool IsStale { get; set; }

    /// <summary>取该来源中百分比窗口的最紧剩余比例。</summary>
    /// <returns>0 到 100 的百分比；无可用百分比窗口时为 <see langword="null"/>。</returns>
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

    /// <summary>将当前快照标记为失败并写入原因，窗口集合清空。</summary>
    /// <param name="message">中文失败原因。</param>
    /// <returns>当前快照实例。</returns>
    internal AiQuotaSnapshot AsFailure(string message)
    {
        Succeeded = false;
        ErrorMessage = message;
        Windows = [];
        return this;
    }

    /// <summary>构造带中文失败原因的快照。</summary>
    /// <param name="provider">来源标识。</param>
    /// <param name="displayName">来源展示名称。</param>
    /// <param name="fetchedAt">快照时刻。</param>
    /// <param name="message">中文失败原因。</param>
    /// <returns>失败状态快照。</returns>
    internal static AiQuotaSnapshot CreateFailure(
        AiQuotaProviderKind provider,
        string displayName,
        DateTimeOffset fetchedAt,
        string message) => new()
        {
            Provider = provider,
            DisplayName = displayName,
            FetchedAt = fetchedAt,
            Succeeded = false,
            ErrorMessage = message,
            Windows = [],
        };
}
