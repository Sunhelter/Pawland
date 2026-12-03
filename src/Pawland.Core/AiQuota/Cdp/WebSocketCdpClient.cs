using System.Globalization;
using System.Text.Json;

namespace Pawland.Core.AiQuota.Cdp;

/// <summary>
/// 默认的只读 CDP 客户端：在 <see cref="CdpJsonRpcChannel"/> 之上封装
/// 「列目标 → 附加 → 读 Cookie / 执行只读脚本 → 断开」这组采集动作。
/// </summary>
/// <remarks>
/// <para>除 <see cref="OpenPageAsync"/> 会新开一个采集页面标签页外，整个类型没有任何写操作入口：
/// 不导航已开页面、不改页面、不结束进程。断开连接只调用 <c>Target.detachFromTarget</c>，标签页会保持原样。</para>
/// <para>所有响应都按字段名容错解析，字段缺失或类型不符时返回空集合或抛出
/// <see cref="CdpProtocolException"/>，由采集方转换成中文提示。</para>
/// </remarks>
public sealed class WebSocketCdpClient : IChromiumCdpClient
{
    /// <summary>单条消息体积上限（2 MB）。</summary>
    public const int MaxMessageBytes = CdpJsonRpcChannel.DefaultMaxMessageBytes;

    private readonly Uri _webSocketUri;
    private readonly CdpJsonRpcChannel _channel;

    private bool _connected;
    private bool _disposed;

    /// <summary>用默认 WebSocket 传输创建客户端。</summary>
    /// <param name="webSocketUri">浏览器级调试地址，必须是本机回环上的 <c>ws</c> 地址。</param>
    /// <exception cref="ArgumentException"><paramref name="webSocketUri"/> 不是本机回环上的 <c>ws</c> 地址。</exception>
    public WebSocketCdpClient(Uri webSocketUri)
        : this(webSocketUri, new WebSocketCdpTransport())
    {
    }

    /// <summary>注入自定义传输（单元测试或自定义连接方式）。</summary>
    /// <param name="webSocketUri">浏览器级调试地址。</param>
    /// <param name="transport">文本帧传输，本类负责释放它。</param>
    /// <exception cref="ArgumentException"><paramref name="webSocketUri"/> 不是本机回环上的 <c>ws</c> 地址。</exception>
    public WebSocketCdpClient(Uri webSocketUri, ICdpTransport transport)
    {
        ArgumentNullException.ThrowIfNull(webSocketUri);
        ArgumentNullException.ThrowIfNull(transport);

        if (!ChromiumEndpointResult.IsLocalWebSocketUri(webSocketUri))
        {
            throw new ArgumentException("调试端点必须是 ws:// 协议且指向本机回环地址。", nameof(webSocketUri));
        }

        _webSocketUri = webSocketUri;
        _channel = new CdpJsonRpcChannel(transport);
    }

    /// <inheritdoc />
    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_connected)
        {
            return;
        }

        await _channel.StartAsync(_webSocketUri, cancellationToken).ConfigureAwait(false);
        _connected = true;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ChromiumTargetInfo>> GetTargetsAsync(
        CancellationToken cancellationToken = default)
    {
        JsonElement result = await _channel
            .SendCommandAsync("Target.getTargets", null, null, cancellationToken)
            .ConfigureAwait(false);

        // 新旧协议分别用 targetInfos / targets 承载列表，两个都认。
        if (!TryGetArray(result, "targetInfos", out JsonElement targets)
            && !TryGetArray(result, "targets", out targets))
        {
            return [];
        }

        var infos = new List<ChromiumTargetInfo>(targets.GetArrayLength());
        foreach (JsonElement item in targets.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("targetId", out JsonElement idElement)
                || idElement.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            string targetId = idElement.GetString() ?? string.Empty;
            if (targetId.Length == 0)
            {
                continue;
            }

            infos.Add(new ChromiumTargetInfo(
                targetId,
                ReadString(item, "type"),
                ReadString(item, "url"),
                ReadString(item, "title")));
        }

        return infos;
    }

    /// <inheritdoc />
    public async Task<bool> OpenPageAsync(string url, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);

        JsonElement result = await _channel
            .SendCommandAsync("Target.createTarget", CdpParams.CreateTarget(url), null, cancellationToken)
            .ConfigureAwait(false);

        return ReadString(result, "targetId").Length > 0;
    }

    /// <inheritdoc />
    public async Task<IChromiumCdpSession> AttachToTargetAsync(
        string targetId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetId);

        JsonElement result = await _channel
            .SendCommandAsync("Target.attachToTarget", CdpParams.AttachToTarget(targetId), null, cancellationToken)
            .ConfigureAwait(false);

        string sessionId = ReadString(result, "sessionId");
        if (sessionId.Length == 0)
        {
            throw new CdpProtocolException("浏览器没有返回会话标识，无法读取该标签页。");
        }

        return new ChromiumCdpSession(sessionId, targetId, string.Empty);
    }

    /// <inheritdoc />
    public async Task DetachFromTargetAsync(
        IChromiumCdpSession session,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);

        await _channel
            .SendCommandAsync("Target.detachFromTarget", CdpParams.DetachFromTarget(session.SessionId), null, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ChromiumCookie>> GetCookiesAsync(
        IChromiumCdpSession session,
        IReadOnlyList<string>? urls = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);

        JsonElement result = await _channel
            .SendCommandAsync("Network.getCookies", CdpParams.GetCookies(urls), session.SessionId, cancellationToken)
            .ConfigureAwait(false);

        if (!TryGetArray(result, "cookies", out JsonElement cookies))
        {
            return [];
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        var list = new List<ChromiumCookie>(cookies.GetArrayLength());
        foreach (JsonElement item in cookies.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            string name = ReadString(item, "name");
            if (name.Length == 0)
            {
                continue;
            }

            var cookie = new ChromiumCookie(
                name,
                ReadString(item, "value"),
                ReadString(item, "domain"),
                ReadString(item, "path"),
                ReadBoolean(item, "secure"),
                ReadBoolean(item, "httpOnly"),
                ReadNumber(item, "expires", ChromiumCookie.SessionCookieExpires));

            // 浏览器不会发送已过期的 Cookie；带着旧会话去打接口只会拿到 401。
            if (cookie.IsExpiredAt(now))
            {
                continue;
            }

            list.Add(cookie);
        }

        return list;
    }

    /// <inheritdoc />
    public async Task<ChromiumEvaluationResult> EvaluateAsync(
        IChromiumCdpSession session,
        string expression,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);

        JsonElement result = await _channel
            .SendCommandAsync("Runtime.evaluate", CdpParams.Evaluate(expression), session.SessionId, cancellationToken)
            .ConfigureAwait(false);

        if (result.ValueKind == JsonValueKind.Object
            && result.TryGetProperty("exceptionDetails", out JsonElement exceptionDetails)
            && exceptionDetails.ValueKind == JsonValueKind.Object)
        {
            string description = ReadString(exceptionDetails, "text");
            if (exceptionDetails.TryGetProperty("exception", out JsonElement exception)
                && exception.ValueKind == JsonValueKind.Object)
            {
                string detail = ReadString(exception, "description");
                if (detail.Length > 0)
                {
                    description = detail;
                }
            }

            return ChromiumEvaluationResult.Failure(description);
        }

        if (result.ValueKind == JsonValueKind.Object
            && result.TryGetProperty("result", out JsonElement value)
            && value.ValueKind == JsonValueKind.Object)
        {
            if (value.TryGetProperty("value", out JsonElement rawValue))
            {
                return ChromiumEvaluationResult.Success(rawValue.GetRawText());
            }

            // 返回 undefined 时拿不到 value，改用描述文本，避免把「没内容」误判成「空对象」。
            string description = ReadString(value, "description");
            return ChromiumEvaluationResult.Success(
                description.Length == 0 ? null : "\"" + JsonEncodedText.Encode(description).ToString() + "\"");
        }

        return ChromiumEvaluationResult.Failure("浏览器没有返回页面脚本的执行结果。");
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await _channel.DisposeAsync().ConfigureAwait(false);
    }

    private static bool TryGetArray(JsonElement parent, string propertyName, out JsonElement array)
    {
        array = default;

        if (parent.ValueKind != JsonValueKind.Object
            || !parent.TryGetProperty(propertyName, out JsonElement element)
            || element.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        array = element;
        return true;
    }

    /// <summary>读取字符串字段，缺失或类型不符时返回空串。</summary>
    private static string ReadString(JsonElement parent, string propertyName)
    {
        if (parent.ValueKind != JsonValueKind.Object
            || !parent.TryGetProperty(propertyName, out JsonElement element)
            || element.ValueKind != JsonValueKind.String)
        {
            return string.Empty;
        }

        return element.GetString() ?? string.Empty;
    }

    /// <summary>读取布尔字段，缺失或类型不符时为 <see langword="false"/>。</summary>
    private static bool ReadBoolean(JsonElement parent, string propertyName)
        => parent.ValueKind == JsonValueKind.Object
            && parent.TryGetProperty(propertyName, out JsonElement element)
            && element.ValueKind == JsonValueKind.True;

    /// <summary>读取数值字段，缺失或类型不符时返回默认值。</summary>
    /// <remarks>CDP 的 <c>expires</c> 是浮点秒，个别实现会给字符串，两种都认。</remarks>
    private static double ReadNumber(JsonElement parent, string propertyName, double fallback)
    {
        if (parent.ValueKind != JsonValueKind.Object
            || !parent.TryGetProperty(propertyName, out JsonElement element))
        {
            return fallback;
        }

        if (element.ValueKind == JsonValueKind.Number && element.TryGetDouble(out double number))
        {
            return number;
        }

        return element.ValueKind == JsonValueKind.String
            && double.TryParse(
                element.GetString(),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out double parsed)
            ? parsed
            : fallback;
    }
}
