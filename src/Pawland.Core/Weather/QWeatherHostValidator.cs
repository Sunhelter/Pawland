using System.Text;

namespace Pawland.Core.Weather;

/// <summary>
/// 和风天气专属 Host 的标准化与校验（ADR-0007）。
/// </summary>
/// <remarks>
/// 只接受官方分配的 <c>*.qweatherapi.com</c> 主机名：可以带 <c>https://</c> 前缀或只写裸域名，
/// 大小写不敏感；带路径、端口、查询参数、用户信息、<c>http://</c> 前缀或任何非法字符一律拒绝。
/// 校验通过后返回小写裸域名，供拼装请求地址使用。
/// </remarks>
public static class QWeatherHostValidator
{
    /// <summary>官方专属 Host 必须以该后缀结尾。</summary>
    public const string RequiredSuffix = ".qweatherapi.com";

    /// <summary>主机名允许的最大长度（DNS 规范）。</summary>
    public const int MaxHostLength = 253;

    /// <summary>单个域名标签允许的最大长度。</summary>
    public const int MaxLabelLength = 63;

    private const string HttpsPrefix = "https://";

    /// <summary>校验并标准化 Host。</summary>
    /// <param name="input">用户填写的 Host，可以带 <c>https://</c> 前缀，也可以为空或 <see langword="null"/>。</param>
    /// <param name="host">校验通过时的小写裸域名；失败时为空串。</param>
    /// <returns>属于官方 <c>*.qweatherapi.com</c> 主机时为 <see langword="true"/>。</returns>
    public static bool TryNormalize(string? input, out string host)
    {
        host = string.Empty;

        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        string text = input.Trim();
        if (text.StartsWith(HttpsPrefix, StringComparison.OrdinalIgnoreCase))
        {
            text = text[HttpsPrefix.Length..];
        }

        if (text.Length == 0 || text.Length > MaxHostLength)
        {
            return false;
        }

        // 逐字符只允许 DNS 主机名合法字符并统一小写：斜杠、冒号、问号、@、空格、非 ASCII 都会在这里被拒。
        var builder = new StringBuilder(text.Length);
        foreach (char character in text)
        {
            char lower = char.ToLowerInvariant(character);
            if (lower is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '.' or '-')
            {
                builder.Append(lower);
                continue;
            }

            return false;
        }

        string normalized = builder.ToString();
        if (!normalized.EndsWith(RequiredSuffix, StringComparison.Ordinal))
        {
            return false;
        }

        string prefix = normalized[..^RequiredSuffix.Length];
        if (prefix.Length == 0 || prefix.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (string label in prefix.Split('.'))
        {
            if (label.Length == 0
                || label.Length > MaxLabelLength
                || label[0] == '-'
                || label[^1] == '-')
            {
                return false;
            }
        }

        host = normalized;
        return true;
    }
}
