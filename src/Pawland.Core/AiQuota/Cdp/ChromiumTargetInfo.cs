namespace Pawland.Core.AiQuota.Cdp;

/// <summary>
/// 浏览器里的一个调试目标（标签页、Service Worker 等），来自 <c>Target.getTargets</c>。
/// </summary>
/// <param name="TargetId">目标标识，用于 <c>Target.attachToTarget</c>。</param>
/// <param name="Type">目标类型，页面通常是 <c>page</c>。</param>
/// <param name="Url">目标当前地址；部分目标（如某些后台页）可能为空串。</param>
/// <param name="Title">目标标题；拿不到时为空串。</param>
public sealed record ChromiumTargetInfo(string TargetId, string Type, string Url, string Title)
{
    /// <summary>是否为一个可导航的页面目标。</summary>
    public bool IsPage => string.Equals(Type, "page", StringComparison.OrdinalIgnoreCase);

    /// <summary>把目标地址解析成 <see cref="Uri"/>。</summary>
    /// <param name="uri">解析结果；地址为空或不是绝对地址时为 <see langword="null"/>。</param>
    /// <returns>地址可用时为 <see langword="true"/>。</returns>
    public bool TryGetUri(out Uri? uri)
    {
        uri = null;

        return !string.IsNullOrWhiteSpace(Url)
            && Uri.TryCreate(Url, UriKind.Absolute, out Uri? parsed)
            && (uri = parsed) is not null;
    }
}
