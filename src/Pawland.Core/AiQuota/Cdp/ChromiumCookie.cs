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
/// <param name="Expires">
/// 过期时刻的 Unix 秒（CDP 的 <c>expires</c>）。小于等于 0 表示会话 Cookie，
/// 由浏览器关闭时机决定生命周期，不按时间过期。
/// </param>
public sealed record ChromiumCookie(
    string Name,
    string Value,
    string Domain,
    string Path,
    bool Secure,
    bool HttpOnly,
    double Expires = ChromiumCookie.SessionCookieExpires)
{
    /// <summary>会话 Cookie 的 <c>expires</c> 取值（CDP 用负数表示没有过期时刻）。</summary>
    public const double SessionCookieExpires = -1;

    /// <summary>可接受的 Unix 秒上限（9999-12-31），超出视为无意义的时间戳。</summary>
    private const double MaxExpiresSeconds = 253402300799;

    /// <summary>是否为会话 Cookie（没有绝对过期时刻）。</summary>
    public bool IsSessionCookie => !double.IsFinite(Expires) || Expires <= 0;

    /// <summary>判断该 Cookie 在指定时刻是否已过期。</summary>
    /// <param name="now">判定时刻。</param>
    /// <returns>已过期时为 <see langword="true"/>；会话 Cookie 与时间戳不可信的条目一律为 <see langword="false"/>。</returns>
    public bool IsExpiredAt(DateTimeOffset now)
    {
        if (IsSessionCookie || Expires >= MaxExpiresSeconds)
        {
            return false;
        }

        // 用秒级比较：CDP 的 expires 是浮点秒，这里不需要毫秒精度。
        return Expires <= now.ToUnixTimeSeconds();
    }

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

        string normalizedCookieDomain = NormalizeDomain(Domain);
        string normalizedHost = host.Trim();

        if (string.Equals(normalizedCookieDomain, normalizedHost, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return suffixMatch
            && normalizedHost.EndsWith("." + normalizedCookieDomain, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>判断是否是该主机的精确域名 Cookie（而非通配父域）。</summary>
    /// <param name="host">目标站点主机名。</param>
    /// <returns>去掉前导点后的域与主机名完全一致时为 <see langword="true"/>。</returns>
    public bool IsExactHostMatch(string? host)
        => !string.IsNullOrWhiteSpace(host)
            && string.Equals(NormalizeDomain(Domain), host.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>规范化域：去首尾空白与前导点，便于比较。</summary>
    /// <param name="domain">Cookie 域。</param>
    public static string NormalizeDomain(string? domain)
        => string.IsNullOrWhiteSpace(domain) ? string.Empty : domain.Trim().TrimStart('.');
}
