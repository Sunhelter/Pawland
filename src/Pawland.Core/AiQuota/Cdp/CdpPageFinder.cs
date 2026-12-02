using System.Text;

namespace Pawland.Core.AiQuota.Cdp;

/// <summary>
/// 在目标列表里挑出第一个地址符合规则的页面。四个额度源共用同一套匹配逻辑，
/// 只有「什么算目标页面」不同。
/// </summary>
internal static class CdpPageFinder
{
    /// <summary>在目标列表里找第一个匹配的页面目标。</summary>
    /// <param name="targets">浏览器返回的目标列表。</param>
    /// <param name="matches">地址匹配规则。</param>
    /// <returns>匹配到的页面；没有匹配时返回 <see langword="null"/>。</returns>
    internal static ChromiumTargetInfo? FindPage(IReadOnlyList<ChromiumTargetInfo> targets, Func<Uri, bool> matches)
    {
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(matches);

        foreach (ChromiumTargetInfo target in targets)
        {
            if (target is null || !target.IsPage || !target.TryGetUri(out Uri? uri) || uri is null)
            {
                continue;
            }

            if (matches(uri))
            {
                return target;
            }
        }

        return null;
    }

    /// <summary>把 Cookie 列表拼成 <c>Cookie</c> 请求头，只保留域匹配的条目。</summary>
    /// <param name="cookies">浏览器返回的 Cookie。</param>
    /// <param name="host">目标站点主机名。</param>
    /// <param name="suffixMatch">是否允许域后缀匹配。</param>
    /// <returns>形如 <c>a=1; b=2</c> 的请求头值；没有可用 Cookie 时为空串。</returns>
    internal static string BuildCookieHeader(
        IReadOnlyList<ChromiumCookie> cookies,
        string host,
        bool suffixMatch)
    {
        ArgumentNullException.ThrowIfNull(cookies);

        var builder = new StringBuilder(256);

        foreach (ChromiumCookie cookie in cookies)
        {
            if (cookie is null
                || string.IsNullOrWhiteSpace(cookie.Name)
                || !cookie.MatchesDomain(host, suffixMatch))
            {
                continue;
            }

            if (builder.Length > 0)
            {
                builder.Append("; ");
            }

            builder.Append(cookie.Name).Append('=').Append(cookie.Value);
        }

        return builder.ToString();
    }
}
