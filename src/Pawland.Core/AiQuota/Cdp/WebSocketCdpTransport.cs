using System.Net.WebSockets;
using System.Text;

namespace Pawland.Core.AiQuota.Cdp;

/// <summary>
/// 基于 <see cref="System.Net.WebSockets.ClientWebSocket"/> 的文本帧传输。
/// </summary>
/// <remarks>
/// <para>接收时按分片累积并做体积上限检查：浏览器返回异常大的帧时立即失败，
/// 而不是把内存撑爆。上限默认 2 MB，与 <see cref="CdpJsonRpcChannel"/> 保持一致。</para>
/// <para>发送串行化：<see cref="System.Net.WebSockets.ClientWebSocket"/> 不允许并发 <c>SendAsync</c>。</para>
/// </remarks>
public sealed class WebSocketCdpTransport : ICdpTransport
{
    /// <summary>默认的单条消息体积上限（2 MB）。</summary>
    public const int DefaultMaxMessageBytes = CdpJsonRpcChannel.DefaultMaxMessageBytes;

    private readonly ClientWebSocket _socket = new();
    private readonly SemaphoreSlim _sendGate = new(1, 1);
    private readonly MemoryStream _receiveBuffer = new();
    private readonly byte[] _chunk = new byte[16 * 1024];
    private readonly int _maxMessageBytes;

    private bool _disposed;

    /// <param name="maxMessageBytes">单条消息体积上限（字节），必须为正。</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxMessageBytes"/> 不是正数。</exception>
    public WebSocketCdpTransport(int maxMessageBytes = DefaultMaxMessageBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxMessageBytes);
        _maxMessageBytes = maxMessageBytes;
    }

    /// <inheritdoc />
    public async Task ConnectAsync(Uri webSocketUri, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(webSocketUri);

        if (!ChromiumEndpointResult.IsLocalWebSocketUri(webSocketUri))
        {
            throw new ArgumentException("调试端点必须是 ws:// 协议且指向本机回环地址。", nameof(webSocketUri));
        }

        await _socket.ConnectAsync(webSocketUri, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task SendAsync(string payload, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ObjectDisposedException.ThrowIf(_disposed, this);

        byte[] bytes = Encoding.UTF8.GetBytes(payload);

        await _sendGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            _sendGate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<string?> ReceiveAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        _receiveBuffer.SetLength(0);

        while (true)
        {
            ValueWebSocketReceiveResult result = await _socket.ReceiveAsync(_chunk.AsMemory(), cancellationToken)
                .ConfigureAwait(false);

            if (result.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }

            if (result.MessageType != WebSocketMessageType.Text)
            {
                // CDP 只走文本帧；二进制帧与本实现无关，跳过。
                continue;
            }

            _receiveBuffer.Write(_chunk, 0, result.Count);

            if (_receiveBuffer.Length > _maxMessageBytes)
            {
                throw new CdpProtocolException(
                    $"浏览器返回的调试消息超过 {_maxMessageBytes / 1024 / 1024} MB 上限，已中止本次采集。");
            }

            if (result.EndOfMessage)
            {
                break;
            }
        }

        return Encoding.UTF8.GetString(_receiveBuffer.GetBuffer(), 0, (int)_receiveBuffer.Length);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        try
        {
            if (_socket.State == WebSocketState.Open)
            {
                // 尽力发送关闭帧，失败不影响释放。
                using var closeTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", closeTimeout.Token)
                    .ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
            // 对端已断开时关闭帧发不出去，属正常情况。
        }

        _socket.Dispose();
        _receiveBuffer.Dispose();
        _sendGate.Dispose();
    }
}
