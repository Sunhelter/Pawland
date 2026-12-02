using System.Buffers;
using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;

namespace Pawland.Core.AiQuota.Cdp;

/// <summary>
/// CDP 的 JSON-RPC 帧通道：分配递增 <c>id</c>、按 <c>id</c> 匹配响应、忽略事件通知、
/// 把错误响应翻译成 <see cref="CdpCommandException"/>，并对单条消息做体积上限检查。
/// </summary>
/// <remarks>
/// <para>一条后台读取任务持续消费传输层的消息：带 <c>id</c> 的帧完成对应请求，
/// 不带 <c>id</c> 的帧是浏览器事件（如 <c>Target.targetCreated</c>），直接丢给
/// <see cref="EventReceived"/> 后跳过，不会打断等待中的请求。</para>
/// <para>读取任务失败（连接断开、收到非法 JSON、消息过大）时，所有在途请求都会以同一个异常失败，
/// 之后的新请求直接抛出该异常，避免调用方无限等待。</para>
/// </remarks>
public sealed class CdpJsonRpcChannel : IAsyncDisposable
{
    /// <summary>默认的单条消息体积上限（2 MB）。</summary>
    public const int DefaultMaxMessageBytes = 2 * 1024 * 1024;

    /// <summary>默认的单条指令超时。</summary>
    public static readonly TimeSpan DefaultCommandTimeout = TimeSpan.FromSeconds(20);

    private readonly ICdpTransport _transport;
    private readonly ConcurrentDictionary<long, PendingCommand> _pending = new();
    private readonly SemaphoreSlim _sendGate = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly int _maxMessageBytes;
    private readonly TimeSpan _commandTimeout;

    private Task? _pump;
    private Exception? _fault;
    private long _nextId;
    private bool _disposed;

    /// <param name="transport">文本帧传输，本类负责释放它。</param>
    /// <param name="maxMessageBytes">单条消息体积上限（字节）。</param>
    /// <param name="commandTimeout">
    /// 单条指令超时；传 <see langword="null"/> 时使用 <see cref="DefaultCommandTimeout"/>，
    /// 传零或负数则关闭超时、只依赖调用方的取消令牌。
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxMessageBytes"/> 不是正数。</exception>
    public CdpJsonRpcChannel(
        ICdpTransport transport,
        int maxMessageBytes = DefaultMaxMessageBytes,
        TimeSpan? commandTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxMessageBytes);

        _transport = transport;
        _maxMessageBytes = maxMessageBytes;
        _commandTimeout = commandTimeout ?? DefaultCommandTimeout;
    }

    /// <summary>收到浏览器事件通知时触发；参数是事件的 <c>method</c>，例如 <c>Target.targetCreated</c>。</summary>
    /// <remarks>采集只读数据不依赖事件，这里主要用于排查连接问题。</remarks>
    public event Action<string>? EventReceived;

    /// <summary>单条消息体积上限（字节）。</summary>
    public int MaxMessageBytes => _maxMessageBytes;

    /// <summary>连接传输层并启动读取任务。</summary>
    /// <param name="webSocketUri">浏览器级调试地址。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>启动完成的任务。</returns>
    public async Task StartAsync(Uri webSocketUri, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(webSocketUri);
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_pump is not null)
        {
            throw new InvalidOperationException("CDP 通道已经启动，不能重复连接。");
        }

        await _transport.ConnectAsync(webSocketUri, cancellationToken).ConfigureAwait(false);
        _pump = Task.Run(() => PumpAsync(_shutdown.Token), CancellationToken.None);
    }

    /// <summary>发送一条指令并等待其响应。</summary>
    /// <param name="method">CDP 方法名，例如 <c>Target.getTargets</c>。</param>
    /// <param name="parametersJson">参数对象的 JSON 文本；无参数时为 <see langword="null"/>。</param>
    /// <param name="sessionId">目标会话标识；浏览器级指令为 <see langword="null"/>。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>响应里的 <c>result</c> 对象。</returns>
    /// <exception cref="CdpCommandException">浏览器返回了 <c>error</c> 字段。</exception>
    /// <exception cref="CdpProtocolException">连接已断开、帧非法或消息超限。</exception>
    /// <exception cref="TimeoutException">超过 <see cref="DefaultCommandTimeout"/> 仍无响应。</exception>
    public async Task<JsonElement> SendCommandAsync(
        string method,
        string? parametersJson,
        string? sessionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(method);
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_pump is null)
        {
            throw new InvalidOperationException("CDP 通道尚未启动，请先调用 StartAsync。");
        }

        if (Volatile.Read(ref _fault) is Exception fault)
        {
            throw new CdpProtocolException("CDP 连接已断开，无法继续发送指令。", fault);
        }

        long id = Interlocked.Increment(ref _nextId);
        var pending = new PendingCommand(method);
        if (!_pending.TryAdd(id, pending))
        {
            throw new InvalidOperationException("CDP 指令标识重复，连接状态已损坏。");
        }

        try
        {
            byte[] payload = BuildPayload(id, method, parametersJson, sessionId);

            using var sendSource = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                _shutdown.Token);

            await _sendGate.WaitAsync(sendSource.Token).ConfigureAwait(false);
            try
            {
                await _transport.SendAsync(Encoding.UTF8.GetString(payload), sendSource.Token).ConfigureAwait(false);
            }
            finally
            {
                _sendGate.Release();
            }

            return await WaitForResultAsync(pending, method, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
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
            await _shutdown.CancelAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            // 已经释放过，忽略。
        }

        FailAll(new CdpProtocolException("CDP 通道已关闭。"));

        if (_pump is Task pump)
        {
            try
            {
                await pump.ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or CdpProtocolException)
            {
                // 关闭时的取消与协议错误不需要向上传递。
            }
        }

        await _transport.DisposeAsync().ConfigureAwait(false);

        // 发送锁刻意不在这里释放：并发的发送调用可能刚走到 finally 的 Release，
        // 提前 Dispose 会让它抛 ObjectDisposedException。SemaphoreSlim 不使用
        // AvailableWaitHandle 时不持有需要释放的非托管资源，交给 GC 即可。
        _shutdown.Dispose();
    }

    /// <summary>等待单条指令的结果，并把「调用方取消」与「指令超时」区分开。</summary>
    /// <param name="pending">在途指令。</param>
    /// <param name="method">CDP 方法名，用于错误信息。</param>
    /// <param name="cancellationToken">调用方取消令牌。</param>
    private async Task<JsonElement> WaitForResultAsync(
        PendingCommand pending,
        string method,
        CancellationToken cancellationToken)
    {
        if (_commandTimeout <= TimeSpan.Zero)
        {
            return await pending.Completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(_commandTimeout);

        try
        {
            return await pending.Completion.Task.WaitAsync(timeoutSource.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"CDP 指令 {method} 在 {_commandTimeout.TotalSeconds:F0} 秒内没有响应，浏览器可能已停止响应。");
        }
    }

    /// <summary>持续读取传输层消息并分发。</summary>
    /// <param name="cancellationToken">关闭信号。</param>
    private async Task PumpAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                string? message = await _transport.ReceiveAsync(cancellationToken).ConfigureAwait(false);
                if (message is null)
                {
                    throw new CdpProtocolException("浏览器已关闭调试连接。");
                }

                if (!TryHandleMessage(message))
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 正常关闭。
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Volatile.Write(ref _fault, ex);
            FailAll(ex);
            await CancelShutdownAsync().ConfigureAwait(false);
        }
    }

    /// <summary>处理一条消息：匹配响应，忽略事件通知。</summary>
    /// <param name="message">消息文本。</param>
    /// <returns>通道仍可继续读取时为 <see langword="true"/>。</returns>
    private bool TryHandleMessage(string message)
    {
        if (Encoding.UTF8.GetByteCount(message) > _maxMessageBytes)
        {
            var tooLarge = new CdpProtocolException(
                $"浏览器返回的调试消息超过 {_maxMessageBytes} 字节上限，已中止本次采集。");

            Volatile.Write(ref _fault, tooLarge);
            FailAll(tooLarge);
            _ = CancelShutdownAsync();
            return false;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(message);
        }
        catch (JsonException ex)
        {
            var invalid = new CdpProtocolException("浏览器返回的调试消息不是合法 JSON。", ex);
            Volatile.Write(ref _fault, invalid);
            FailAll(invalid);
            _ = CancelShutdownAsync();
            return false;
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return true;
            }

            if (!root.TryGetProperty("id", out JsonElement idElement)
                || !idElement.TryGetInt64(out long id))
            {
                // 事件通知：带 method 但没有 id，采集不需要，忽略即可。
                if (root.TryGetProperty("method", out JsonElement methodElement)
                    && methodElement.ValueKind == JsonValueKind.String)
                {
                    EventReceived?.Invoke(methodElement.GetString() ?? string.Empty);
                }

                return true;
            }

            if (!_pending.TryRemove(id, out PendingCommand? pending))
            {
                // 超时后迟到的响应，直接丢弃。
                return true;
            }

            if (root.TryGetProperty("error", out JsonElement error) && error.ValueKind == JsonValueKind.Object)
            {
                pending.Completion.TrySetException(new CdpCommandException(
                    pending.Method,
                    error.TryGetProperty("code", out JsonElement code) && code.TryGetInt32(out int codeValue) ? codeValue : 0,
                    error.TryGetProperty("message", out JsonElement text) && text.ValueKind == JsonValueKind.String
                        ? text.GetString() ?? string.Empty
                        : "浏览器未提供错误说明。",
                    error.TryGetProperty("data", out JsonElement data) && data.ValueKind == JsonValueKind.String
                        ? data.GetString() ?? string.Empty
                        : string.Empty));

                return true;
            }

            if (root.TryGetProperty("result", out JsonElement result))
            {
                pending.Completion.TrySetResult(result.Clone());
                return true;
            }

            pending.Completion.TrySetResult(default);
            return true;
        }
    }

    /// <summary>让所有在途指令以同一异常失败，并清空等待表。</summary>
    /// <param name="exception">失败原因。</param>
    private void FailAll(Exception exception)
    {
        foreach (KeyValuePair<long, PendingCommand> entry in _pending)
        {
            if (_pending.TryRemove(entry.Key, out PendingCommand? pending))
            {
                pending.Completion.TrySetException(exception);
            }
        }
    }

    /// <summary>请求读取任务退出，容忍已释放的取消源。</summary>
    private async Task CancelShutdownAsync()
    {
        try
        {
            await _shutdown.CancelAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            // 释放流程已走过，忽略。
        }
    }

    /// <summary>拼装一条 JSON-RPC 指令帧。</summary>
    /// <param name="id">指令标识。</param>
    /// <param name="method">CDP 方法名。</param>
    /// <param name="parametersJson">参数 JSON 文本；为空时不写 <c>params</c>。</param>
    /// <param name="sessionId">会话标识；为空时不写 <c>sessionId</c>。</param>
    private static byte[] BuildPayload(long id, string method, string? parametersJson, string? sessionId)
    {
        var buffer = new ArrayBufferWriter<byte>(256);

        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("id", id);
            writer.WriteString("method", method);

            if (!string.IsNullOrEmpty(sessionId))
            {
                writer.WriteString("sessionId", sessionId);
            }

            if (!string.IsNullOrEmpty(parametersJson))
            {
                writer.WritePropertyName("params");
                writer.WriteRawValue(parametersJson, skipInputValidation: false);
            }

            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>一条在途指令。</summary>
    private sealed class PendingCommand
    {
        public PendingCommand(string method)
        {
            Method = method;
        }

        public string Method { get; }

        public TaskCompletionSource<JsonElement> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
