using System.Globalization;

namespace Pawland.Native.Browser;

/// <summary>
/// Chromium <c>DevToolsActivePort</c> 文件的纯逻辑解析器（ADR-0007）。不触碰文件系统，
/// 便于在没有安装浏览器的环境下直接单测。
/// </summary>
/// <remarks>
/// 标准内容只有两行：
/// <code>
/// 9222
/// /devtools/browser/0f1e2d3c-4b5a-6978-8a9b-0c1d2e3f4a5b
/// </code>
/// 第一行是远程调试端口，第二行是浏览器级 WebSocket 路径。多余行、缺行、非 UUID 的路径
/// 以及越界端口都按无效处理，避免连到错误的本地端口。
/// </remarks>
public static class DevToolsActivePortParser
{
    /// <summary>可接受的最小端口。1024 及以下的端口属于保留/常见服务端口，不能当作调试端口。</summary>
    public const int MinPort = 1025;

    /// <summary>可接受的最大端口。</summary>
    public const int MaxPort = 65535;

    /// <summary>端口文件的大小上限，超过视为异常文件，防止误读大文件。</summary>
    public const int MaxFileBytes = 4 * 1024;

    /// <summary>浏览器级调试路径前缀。</summary>
    private const string BrowserPathPrefix = "/devtools/browser/";

    /// <summary>UUID 的连字符形式长度（含 4 个连字符）。</summary>
    private const int GuidTextLength = 36;

    /// <summary>
    /// 解析 <c>DevToolsActivePort</c> 内容。
    /// </summary>
    /// <param name="raw">文件原始文本，允许以 <c>\r\n</c> 或 <c>\n</c> 换行，允许末尾多一个换行。</param>
    /// <param name="port">解析出的端口；失败时为 0。</param>
    /// <param name="webSocketPath">解析出的调试路径；失败时为空字符串。</param>
    /// <returns>格式合法且端口落在 [<see cref="MinPort"/>, <see cref="MaxPort"/>] 时为 <see langword="true"/>。</returns>
    public static bool TryParse(string? raw, out int port, out string webSocketPath)
    {
        port = 0;
        webSocketPath = string.Empty;

        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string[] lines = raw.Split('\n');
        int count = lines.Length;

        // 只容忍文件末尾的换行（可能是空串或仅剩 \r），中间的空行一律算多余行。
        while (count > 0 && lines[count - 1].AsSpan().TrimEnd('\r').IsWhiteSpace())
        {
            count--;
        }

        if (count != 2)
        {
            return false;
        }

        ReadOnlySpan<char> portLine = lines[0].AsSpan().TrimEnd('\r');
        ReadOnlySpan<char> pathLine = lines[1].AsSpan().TrimEnd('\r');

        if (!IsAsciiDigits(portLine))
        {
            return false;
        }

        if (!int.TryParse(portLine, NumberStyles.None, CultureInfo.InvariantCulture, out int parsedPort)
            || parsedPort < MinPort
            || parsedPort > MaxPort)
        {
            return false;
        }

        if (!IsBrowserPath(pathLine))
        {
            return false;
        }

        port = parsedPort;
        webSocketPath = pathLine.ToString();
        return true;
    }

    /// <summary>判断是否全为 0-9 的 ASCII 数字且非空（拒绝正负号、空白与全角数字）。</summary>
    /// <param name="text">待判断的文本。</param>
    private static bool IsAsciiDigits(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty)
        {
            return false;
        }

        foreach (char character in text)
        {
            if (character is < '0' or > '9')
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>判断是否为 <c>/devtools/browser/&lt;36 位 UUID&gt;</c>。</summary>
    /// <param name="text">第二行内容。</param>
    private static bool IsBrowserPath(ReadOnlySpan<char> text)
    {
        if (!text.StartsWith(BrowserPathPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        ReadOnlySpan<char> identifier = text[BrowserPathPrefix.Length..];
        if (identifier.Length != GuidTextLength)
        {
            return false;
        }

        // "D" 格式即 8-4-4-4-12 的连字符形式，同时拒绝花括号与多余字符。
        return Guid.TryParseExact(identifier, "D", out _);
    }
}
