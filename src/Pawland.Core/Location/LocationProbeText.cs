namespace Pawland.Core.Location;

/// <summary>
/// 自动定位状态的界面文案（ADR-0007）：设置页「自动定位」子区与相关提示共用同一套口径。
/// </summary>
/// <remarks>文案为单行状态摘要，按文案规范不追加句末句号。</remarks>
public static class LocationProbeText
{
    /// <summary>尚未定位时的文案。</summary>
    public const string IdleLabel = "等待定位";

    /// <summary>探测进行中的文案。</summary>
    public const string LocatingLabel = "正在定位…";

    /// <summary>最近一次探测失败时的文案。</summary>
    public const string FailedLabel = "自动定位失败，请手动选择地区";

    /// <summary>按状态给出可展示文案。</summary>
    /// <param name="state">自动定位状态。</param>
    /// <param name="place">当前定位结果，可为 <see langword="null"/>。</param>
    /// <returns>已定位时返回完整展示名，其余状态返回对应的状态文案。</returns>
    public static string Describe(LocationProbeState state, LocationPlace? place)
    {
        if (state == LocationProbeState.Resolved)
        {
            string? fullName = place?.FullName;
            if (!string.IsNullOrWhiteSpace(fullName))
            {
                return fullName;
            }
        }

        return state switch
        {
            LocationProbeState.Locating => LocatingLabel,
            LocationProbeState.Failed => FailedLabel,
            _ => IdleLabel,
        };
    }
}
