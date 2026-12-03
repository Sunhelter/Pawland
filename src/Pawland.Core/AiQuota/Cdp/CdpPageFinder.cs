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

    /// <summary>把 Cookie 列表拼成 <c>Cookie</c> 请求头：按域名与路径筛选，同名只留路径最具体的一条。</summary>
    /// <param name="cookies">浏览器返回的 Cookie。</param>
    /// <param name="host">目标站点主机名。</param>
    /// <param name="suffixMatch">是否允许域后缀匹配。</param>
    /// <param name="requestPath">请求路径；传入时按 Cookie 的 <c>Path</c> 过滤，传 <see langword="null"/> 不过滤。</param>
    /// <returns>形如 <c>a=1; b=2</c> 的请求头值；没有可用 Cookie 时为空串。</returns>
    internal static string BuildCookieHeader(
        IReadOnlyList<ChromiumCookie> cookies,
        string host,
        bool suffixMatch,
        string? requestPath = null)
    {
        ArgumentNullException.ThrowIfNull(cookies);

        var picked = new Dictionary<string, ChromiumCookie>(StringComparer.Ordinal);
        var order = new List<string>(cookies.Count);

        foreach (ChromiumCookie cookie in cookies)
        {
            if (cookie is null
                || string.IsNullOrWhiteSpace(cookie.Name)
                || !cookie.MatchesDomain(host, suffixMatch)
                || (requestPath is not null && !PathMatches(requestPath, cookie.Path)))
            {
                continue;
            }

            if (picked.TryGetValue(cookie.Name, out ChromiumCookie? existing))
            {
                // 同一 Cookie 名可能同时存在于多条路径上：只发路径最具体的一条，和浏览器行为一致。
                if (cookie.Path.Length > existing.Path.Length)
                {
                    picked[cookie.Name] = cookie;
                }

                continue;
            }

            picked[cookie.Name] = cookie;
            order.Add(cookie.Name);
        }

        var builder = new StringBuilder(256);

        foreach (string name in order)
        {
            if (builder.Length > 0)
            {
                builder.Append("; ");
            }

            ChromiumCookie cookie = picked[name];
            builder.Append(cookie.Name).Append('=').Append(cookie.Value);
        }

        return builder.ToString();
    }

    /// <summary>按 RFC 6265 的前缀规则判断 Cookie 的 <c>Path</c> 是否适用于请求路径。</summary>
    /// <param name="requestPath">请求路径，例如 <c>/billing/meter/get-user-resource-summary</c>。</param>
    /// <param name="cookiePath">Cookie 的 Path，可能为空。</param>
    /// <returns>适用时为 <see langword="true"/>。</returns>
    private static bool PathMatches(string requestPath, string cookiePath)
    {
        string path = string.IsNullOrEmpty(cookiePath) ? "/" : cookiePath;

        if (path == "/")
        {
            return true;
        }

        string request = requestPath.StartsWith('/') ? requestPath : "/" + requestPath;

        if (!request.StartsWith(path, StringComparison.Ordinal))
        {
            return false;
        }

        return request.Length == path.Length
            || path.EndsWith('/')
            || request[path.Length] == '/';
    }
}
