using System.Text.RegularExpressions;

namespace Pawland.Core.AiQuota;

/// <summary>
/// 把网页 HTML 转成可解析的纯文本。仅用于「已有缓存会话时后台拉取页面」这条路径：
/// 页面本身是前端渲染的，HTML 里通常只有骨架，拿不到额度就按「请打开页面」引导。
/// </summary>
internal static partial class AiQuotaHtml
{
    /// <summary>单页最多解析的字符数，避免异常大的响应占用内存。</summary>
    private const int MaxTextLength = 200_000;

    /// <summary>匹配 <c>script</c> 与 <c>style</c> 整块内容。</summary>
    [GeneratedRegex(@"<(script|style)[^>]*>.*?</\1>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex EmbeddedBlockPattern();

    /// <summary>匹配所有标签。</summary>
    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex TagPattern();

    /// <summary>把 HTML 压成纯文本，标签转换成换行，实体做最小解码。</summary>
    /// <param name="html">网页 HTML，可以为 <see langword="null"/>。</param>
    /// <returns>纯文本；入参为空时为空串。</returns>
    internal static string ToPlainText(string? html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return string.Empty;
        }

        string input = html.Length > MaxTextLength ? html[..MaxTextLength] : html;
        string withoutBlocks = EmbeddedBlockPattern().Replace(input, "\n");
        string text = TagPattern().Replace(withoutBlocks, "\n");

        return text
            .Replace("&nbsp;", " ", StringComparison.OrdinalIgnoreCase)
            .Replace("&amp;", "&", StringComparison.OrdinalIgnoreCase)
            .Replace("&lt;", "<", StringComparison.OrdinalIgnoreCase)
            .Replace("&gt;", ">", StringComparison.OrdinalIgnoreCase)
            .Replace("&quot;", "\"", StringComparison.OrdinalIgnoreCase)
            .Replace("&#39;", "'", StringComparison.OrdinalIgnoreCase);
    }
}
