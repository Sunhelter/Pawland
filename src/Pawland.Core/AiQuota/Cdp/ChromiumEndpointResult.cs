namespace Pawland.Core.AiQuota.Cdp;

/// <summary>
/// 一次 Chromium 调试端点解析的结果（ADR-0007）。成功时给出可直接连接的 WebSocket 地址，
/// 失败时给出面向用户的中文原因，调用方不需要再翻译状态码。
/// </summary>
/// <remarks>
/// 端点只允许指向本机回环地址：远程调试端口没有任何鉴权，连到非本机地址等于把浏览器会话交给别人。
/// 因此 <see cref="Found"/> 会拒绝非 <c>ws</c> 协议与非回环主机。
/// </remarks>
public sealed class ChromiumEndpointResult
{
    private ChromiumEndpointResult(Uri? webSocketUri, string errorMessage)
    {
        WebSocketUri = webSocketUri;
        ErrorMessage = errorMessage;
    }

    /// <summary>可直接交给 <see cref="IChromiumCdpClient"/> 连接的地址；失败时为 <see langword="null"/>。</summary>
    public Uri? WebSocketUri { get; }

    /// <summary>是否解析成功。</summary>
    public bool Succeeded => WebSocketUri is not null;

    /// <summary>失败原因（中文）；成功时为空串。</summary>
    public string ErrorMessage { get; }

    /// <summary>构造成功结果。</summary>
    /// <param name="webSocketUri">浏览器级调试地址，例如 <c>ws://127.0.0.1:9222/devtools/browser/&lt;UUID&gt;</c>。</param>
    /// <returns>成功结果。</returns>
    /// <exception cref="ArgumentException"><paramref name="webSocketUri"/> 不是本机回环上的 <c>ws</c> 地址。</exception>
    public static ChromiumEndpointResult Found(Uri webSocketUri)
    {
        ArgumentNullException.ThrowIfNull(webSocketUri);

        if (!IsLocalWebSocketUri(webSocketUri))
        {
            throw new ArgumentException(
                "调试端点必须是 ws:// 协议且指向本机回环地址（127.0.0.1 / ::1 / localhost）。",
                nameof(webSocketUri));
        }

        return new ChromiumEndpointResult(webSocketUri, string.Empty);
    }

    /// <summary>构造失败结果。</summary>
    /// <param name="errorMessage">中文失败原因，可直接展示给用户。</param>
    /// <returns>失败结果。</returns>
    public static ChromiumEndpointResult Failure(string errorMessage)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(errorMessage);
        return new ChromiumEndpointResult(null, errorMessage);
    }

    /// <summary>判断地址是否为本机回环上的 WebSocket 地址。</summary>
    /// <param name="uri">待判断的地址，可以为 <see langword="null"/>。</param>
    /// <returns>协议为 <c>ws</c> 或 <c>wss</c> 且主机为本机回环时为 <see langword="true"/>。</returns>
    internal static bool IsLocalWebSocketUri(Uri? uri)
    {
        if (uri is null || !uri.IsAbsoluteUri)
        {
            return false;
        }

        if (uri.Scheme != "ws" && uri.Scheme != "wss")
        {
            return false;
        }

        return uri.IsLoopback;
    }
}
