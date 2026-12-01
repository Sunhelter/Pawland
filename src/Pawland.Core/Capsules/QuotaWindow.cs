using System.Text.Json.Serialization;

namespace Pawland.Core.Capsules;

/// <summary>
/// 单个额度窗口（ADR-0007）。一个来源可能同时给出滚动、周、月等多个窗口，
/// 也可能只给剩余数值而不是百分比，两种形态都用同一个模型表达。
/// </summary>
public sealed class QuotaWindow
{
    /// <summary>所属分组，例如「Gemini Models」；不分组时为 <see langword="null"/>。</summary>
    public string? Group { get; set; }

    /// <summary>窗口标签，例如「5 小时」「每周」。</summary>
    public string Label { get; set; } = string.Empty;

    /// <summary>剩余百分比（0 到 100）；只提供数值额度时为 <see langword="null"/>。</summary>
    public double? RemainingPercent { get; set; }

    /// <summary>剩余数值，配合 <see cref="Unit"/> 使用；只提供百分比时为 <see langword="null"/>。</summary>
    public double? RemainingAmount { get; set; }

    /// <summary>数值额度的单位，例如「次」「积分」；百分比窗口为空串。</summary>
    public string Unit { get; set; } = string.Empty;

    /// <summary>额度重置时刻；未知时为 <see langword="null"/>。</summary>
    public DateTimeOffset? ResetsAt { get; set; }

    /// <summary>重置倒计时文案，例如「2 小时 15 分后重置」；解析不到时为空串。</summary>
    public string ResetInText { get; set; } = string.Empty;

    /// <summary>该窗口是否以百分比表达，聚合器只取这类窗口计算最紧剩余比例。</summary>
    [JsonIgnore]
    public bool IsPercentage => RemainingPercent.HasValue;
}
