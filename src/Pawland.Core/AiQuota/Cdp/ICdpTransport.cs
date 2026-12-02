namespace Pawland.Core.AiQuota.Cdp;

/// <summary>
/// CDP 的文本帧传输抽象。默认实现是 <see cref="WebSocketCdpTransport"/>（基于 .NET 内置
/// <see cref="System.Net.WebSockets.ClientWebSocket"/>，零第三方依赖），
/// 单独抽出来是为了让帧收发逻辑能在不连真实浏览器的情况下单测。
/// </summary>
/// <remarks>
/// 传输层只搬运整条文本消息，不解析 JSON，也不关心消息里的 <c>id</c>。
/// <see cref="ReceiveAsync"/> 返回 <see langword="null"/> 表示对端正常关闭了连接。
/// </remarks>
public interface ICdpTransport : IAsyncDisposable
{
    /// <summary>连接到调试端点。</summary>
    /// <param name="webSocketUri">浏览器级调试地址，必须是本机回环上的 <c>ws</c> 地址。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>连接完成的任务。</returns>
    Task ConnectAsync(Uri webSocketUri, CancellationToken cancellationToken = default);

    /// <summary>发送一条完整的文本消息。</summary>
    /// <param name="payload">已序列化的 JSON 文本。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>发送完成的任务。</returns>
    Task SendAsync(string payload, CancellationToken cancellationToken = default);

    /// <summary>接收下一条完整的文本消息，自动拼接分片帧。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>消息文本；连接被对端关闭时为 <see langword="null"/>。</returns>
    Task<string?> ReceiveAsync(CancellationToken cancellationToken = default);
}
