namespace Pawland.Core.AiQuota.Cdp;

/// <summary>
/// 一个浏览器 Cookie（来自 <c>Network.getCookies</c>）。只用于拼接 <c>Cookie</c> 请求头，
/// 不写入任何明文文件，落盘一律经 <see cref="Security.ISecretStore"/>。
/// </summary>
/// <param name="Name">Cookie 名。</param>
/// <param name="Value">Cookie 值。</param>
/// <param name="Domain">生效域，可能带前导点。</param>
/// <param name="Path">生效路径。</param>
/// <param name="Secure">是否仅 HTTPS 发送。</param>
/// <param name="HttpOnly">是否仅服务端可读；读取网页 Cookie 时该字段通常为 <see langword="false"/>。</param>
public sealed record ChromiumCookie(
    string Name,
    string Value,
    string Domain,
    string Path,
    bool Secure,
    bool HttpOnly)
{
    /// <summary>是否可用于该域名。</summary>
    /// <param name="host">目标站点主机名，例如 <c>gemini.google.com</c>。</param>
    /// <param name="suffixMatch">
    /// 为 <see langword="true"/> 时允许域后缀匹配（<c>.google.com</c> 覆盖 <c>gemini.google.com</c>）；
    /// 为 <see langword="false"/> 时要求完全相等。
    /// </param>
    /// <returns>域匹配时为 <see langword="true"/>。</returns>
    public bool MatchesDomain(string? host, bool suffixMatch)
    {
        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(Domain))
        {
            return false;
        }

        string normalizedCookieDomain = Domain.Trim().TrimStart('.');
        string normalizedHost = host.Trim();

        if (string.Equals(normalizedCookieDomain, normalizedHost, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return suffixMatch
            && normalizedHost.EndsWith("." + normalizedCookieDomain, StringComparison.OrdinalIgnoreCase);
    }
}
