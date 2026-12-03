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

    /// <summary>
    /// 挑出该请求应当携带的 Cookie，并按 RFC 6265 §5.4 排序：
    /// 路径更具体的在前，其余同长度条目按「精确主机优先 → 域 → 名称」固定次序，不依赖 CDP 返回顺序。
    /// </summary>
    /// <remarks>
    /// 同名 Cookie 只有在 <c>(Name, Domain, Path)</c> 完全相同时才算重复；
    /// 不同路径或不同域下的同名条目都要保留并全部发送，浏览器就是这么做的。
    /// 丢掉短路径条目会让服务端读到旧值，是 401 的常见来源。
    /// </remarks>
    /// <param name="cookies">浏览器返回的 Cookie。</param>
    /// <param name="host">目标站点主机名。</param>
    /// <param name="suffixMatch">是否允许域后缀匹配。</param>
    /// <param name="requestPath">请求路径；传入时按 Cookie 的 <c>Path</c> 过滤，传 <see langword="null"/> 不过滤。</param>
    /// <param name="now">过期判定时刻；传 <see langword="null"/> 时用当前时刻。</param>
    /// <returns>已去重并排序的 Cookie 列表；没有可用条目时为空。</returns>
    internal static IReadOnlyList<ChromiumCookie> SelectForRequest(
        IReadOnlyList<ChromiumCookie> cookies,
        string host,
        bool suffixMatch,
        string? requestPath = null,
        DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(cookies);

        DateTimeOffset at = now ?? DateTimeOffset.UtcNow;
        var picked = new List<ChromiumCookie>(cookies.Count);
        var seen = new HashSet<(string Name, string Domain, string Path)>(CookieIdentityComparer.Instance);

        foreach (ChromiumCookie cookie in cookies)
        {
            if (cookie is null
                || string.IsNullOrWhiteSpace(cookie.Name)
                || !cookie.MatchesDomain(host, suffixMatch)
                || (requestPath is not null && !PathMatches(requestPath, cookie.Path))
                || cookie.IsExpiredAt(at))
            {
                continue;
            }

            // 只有完全相同的 (Name, Domain, Path) 才是同一条 Cookie，重复的留着也没有意义。
            if (!seen.Add((cookie.Name, cookie.Domain, cookie.Path)))
            {
                continue;
            }

            picked.Add(cookie);
        }

        picked.Sort((left, right) => CompareForRequest(left, right, host));
        return picked;
    }

    /// <summary>把已经排好序的 Cookie 拼成请求头值，不再做筛选与排序。</summary>
    /// <param name="ordered">已排好序的 Cookie。</param>
    /// <returns>形如 <c>a=1; b=2</c> 的请求头值；列表为空时为空串。</returns>
    internal static string FormatCookieHeader(IReadOnlyList<ChromiumCookie> ordered)
    {
        ArgumentNullException.ThrowIfNull(ordered);

        var builder = new StringBuilder(256);

        foreach (ChromiumCookie cookie in ordered)
        {
            if (builder.Length > 0)
            {
                builder.Append("; ");
            }

            builder.Append(cookie.Name).Append('=').Append(cookie.Value);
        }

        return builder.ToString();
    }

    /// <summary>按 RFC 6265 §5.4 决定两条 Cookie 的先后。</summary>
    /// <remarks>
    /// 第一关键字是路径长度降序（更具体的路径更贴近请求，服务端通常读第一条）；
    /// 路径相同时精确主机匹配排在通配父域前面，再按域与名称排序，保证结果与 CDP 返回顺序无关。
    /// </remarks>
    private static int CompareForRequest(ChromiumCookie left, ChromiumCookie right, string host)
    {
        int byPath = EffectivePath(right).Length.CompareTo(EffectivePath(left).Length);
        if (byPath != 0)
        {
            return byPath;
        }

        int byHost = right.IsExactHostMatch(host).CompareTo(left.IsExactHostMatch(host));
        if (byHost != 0)
        {
            return byHost;
        }

        int byDomain = StringComparer.OrdinalIgnoreCase.Compare(
            ChromiumCookie.NormalizeDomain(left.Domain),
            ChromiumCookie.NormalizeDomain(right.Domain));
        if (byDomain != 0)
        {
            return byDomain;
        }

        int byName = StringComparer.Ordinal.Compare(left.Name, right.Name);
        return byName != 0 ? byName : StringComparer.Ordinal.Compare(left.Value, right.Value);
    }

    /// <summary>取 Cookie 的有效路径：空路径按 <c>/</c> 处理。</summary>
    private static string EffectivePath(ChromiumCookie cookie)
        => string.IsNullOrEmpty(cookie.Path) ? "/" : cookie.Path;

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

    /// <summary>按大小写不敏感比较 Cookie 身份：域名在 DNS 语义下不区分大小写，路径区分。</summary>
    private sealed class CookieIdentityComparer : IEqualityComparer<(string Name, string Domain, string Path)>
    {
        /// <summary>共享实例。</summary>
        public static CookieIdentityComparer Instance { get; } = new();

        /// <inheritdoc />
        public bool Equals((string Name, string Domain, string Path) x, (string Name, string Domain, string Path) y)
            => string.Equals(x.Name, y.Name, StringComparison.Ordinal)
                && string.Equals(x.Path, y.Path, StringComparison.Ordinal)
                && string.Equals(
                    ChromiumCookie.NormalizeDomain(x.Domain),
                    ChromiumCookie.NormalizeDomain(y.Domain),
                    StringComparison.OrdinalIgnoreCase);

        /// <inheritdoc />
        public int GetHashCode((string Name, string Domain, string Path) obj)
            => HashCode.Combine(
                StringComparer.Ordinal.GetHashCode(obj.Name),
                StringComparer.Ordinal.GetHashCode(obj.Path),
                StringComparer.OrdinalIgnoreCase.GetHashCode(ChromiumCookie.NormalizeDomain(obj.Domain)));
    }
}
