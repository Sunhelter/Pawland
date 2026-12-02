using Pawland.Core.Settings;

namespace Pawland.Native.Browser;

/// <summary>
/// 一个可用的 Chromium 远程调试端点（ADR-0007）。只描述如何连上浏览器的调试端口，
/// 不包含任何页面内容或会话信息。
/// </summary>
/// <param name="Browser">端点来自哪个浏览器。</param>
/// <param name="Port">远程调试端口，取自 <c>DevToolsActivePort</c> 第一行。</param>
/// <param name="WebSocketPath">浏览器级调试路径，形如 <c>/devtools/browser/&lt;UUID&gt;</c>。</param>
/// <param name="SourceFilePath">探测命中的 <c>DevToolsActivePort</c> 文件路径，便于界面提示来源。</param>
public sealed record ChromiumDebugEndpoint(
    ChromiumBrowserKind Browser,
    int Port,
    string WebSocketPath,
    string SourceFilePath)
{
    /// <summary>可直接交给 <see cref="System.Net.WebSockets.ClientWebSocket"/> 连接的本机地址。</summary>
    public Uri WebSocketUri => new($"ws://127.0.0.1:{Port}{WebSocketPath}", UriKind.Absolute);

    /// <summary>返回调试端点地址，便于日志与异常信息直接使用。</summary>
    /// <returns>形如 <c>ws://127.0.0.1:9222/devtools/browser/&lt;UUID&gt;</c> 的字符串。</returns>
    public override string ToString() => WebSocketUri.ToString();
}
