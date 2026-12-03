using System.Net;
using System.Net.Http.Headers;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading.Channels;
using Pawland.Core.AiQuota.Cdp;
using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;
using Pawland.Core.Security;
using Pawland.Core.Settings;
using Pawland.Core.Weather;

namespace Pawland.Tests;

/// <summary>测试运行期上下文，统一取 xUnit 的取消令牌。</summary>
internal static class TestRuntime
{
    /// <summary>当前测试的取消令牌，传给被测 API 以便测试被中止时能及时退出。</summary>
    public static CancellationToken Token => TestContext.Current.CancellationToken;
}

/// <summary>
/// 首次异常捕获器：验证「虽然被 catch 住、但根本不该抛」的异常没有发生。
/// </summary>
/// <remarks>只看当前线程：被测代码是同步调用，别的测试线程抛出的同名异常不该算到本次调用头上。</remarks>
internal static class FirstChanceWatcher
{
    /// <summary>执行一段同步代码，返回它在当前线程上抛出的指定类型首次异常。</summary>
    /// <typeparam name="TException">要观察的异常类型。</typeparam>
    /// <param name="action">要执行的代码。</param>
    /// <returns>捕获到的异常列表，正常情况下应为空。</returns>
    public static IReadOnlyList<Exception> Capture<TException>(Action action)
        where TException : Exception
    {
        int threadId = Environment.CurrentManagedThreadId;
        var captured = new List<Exception>();

        EventHandler<FirstChanceExceptionEventArgs> handler = (_, e) =>
        {
            if (e.Exception is TException && Environment.CurrentManagedThreadId == threadId)
            {
                captured.Add(e.Exception);
            }
        };

        AppDomain.CurrentDomain.FirstChanceException += handler;

        try
        {
            action();
        }
        finally
        {
            AppDomain.CurrentDomain.FirstChanceException -= handler;
        }

        return captured;
    }
}

/// <summary>可手动推进的时钟，用于刷新间隔、跨月计数与熔断冷却的测试。</summary>
internal sealed class FakeClock
{
    /// <summary>固定起点：2026-12-02 08:00 +08:00。</summary>
    public DateTimeOffset Now { get; set; } = new(2026, 12, 2, 8, 0, 0, TimeSpan.FromHours(8));

    /// <summary>把时钟向前推进。</summary>
    /// <param name="delta">推进的时间跨度。</param>
    public void Advance(TimeSpan delta) => Now += delta;

    /// <summary>取当前时刻，可直接当作构造参数里的 <c>Func&lt;DateTimeOffset&gt;</c>。</summary>
    public DateTimeOffset Read() => Now;
}

/// <summary>被记录下来的请求特征，避免测试持有已释放的 <see cref="HttpRequestMessage"/>。</summary>
/// <param name="Method">HTTP 方法。</param>
/// <param name="Uri">完整地址。</param>
/// <param name="Headers">请求头快照，键忽略大小写。</param>
/// <param name="ContentType">内容头的 <c>Content-Type</c> 原样文本；没有内容时为 <see langword="null"/>。</param>
/// <param name="ContentLength">内容长度；长度未知（分块）时为 <see langword="null"/>。</param>
/// <param name="Body">请求正文；没有内容时为 <see langword="null"/>。</param>
internal sealed record RecordedRequest(
    HttpMethod Method,
    Uri Uri,
    IReadOnlyDictionary<string, string> Headers,
    string? ContentType = null,
    long? ContentLength = null,
    string? Body = null)
{
    /// <summary>取某个请求头的值；不存在时返回 <see langword="null"/>。</summary>
    /// <param name="name">请求头名。</param>
    public string? Header(string name) => Headers.TryGetValue(name, out string? value) ? value : null;
}

/// <summary>离线 HTTP 桩：按请求返回预设响应，并记录每次调用，确保测试不发真实外网请求。</summary>
internal sealed class RecordingHttpMessageHandler : HttpMessageHandler
{
    private readonly Func<RecordedRequest, HttpResponseMessage> _responder;
    private readonly List<RecordedRequest> _requests = [];

    /// <param name="responder">根据请求生成响应的回调。</param>
    public RecordingHttpMessageHandler(Func<RecordedRequest, HttpResponseMessage> responder)
    {
        ArgumentNullException.ThrowIfNull(responder);
        _responder = responder;
    }

    /// <summary>按调用顺序记录的请求。</summary>
    public IReadOnlyList<RecordedRequest> Requests => _requests;

    /// <summary>已发生的请求次数。</summary>
    public int CallCount => _requests.Count;

    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var headers = request.Headers.ToDictionary(
            header => header.Key,
            header => string.Equals(header.Key, "User-Agent", StringComparison.OrdinalIgnoreCase)
                ? string.Join(' ', header.Value)
                : string.Join(',', header.Value),
            StringComparer.OrdinalIgnoreCase);

        string? body = request.Content is null
            ? null
            : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        var recorded = new RecordedRequest(
            request.Method,
            request.RequestUri!,
            headers,
            request.Content?.Headers.ContentType?.ToString(),
            request.Content?.Headers.ContentLength,
            body);
        _requests.Add(recorded);

        HttpResponseMessage response = _responder(recorded);
        response.RequestMessage = request;
        return response;
    }
}

/// <summary>构造 JSON 响应的便捷方法。</summary>
internal static class HttpResponses
{
    /// <summary>生成指定状态码的 JSON 响应。</summary>
    /// <param name="body">响应正文。</param>
    /// <param name="status">HTTP 状态码，默认 200。</param>
    /// <param name="retryAfter">写入 Retry-After 头的秒数。</param>
    /// <param name="retryAfterDate">以 HTTP-date 形式写入 Retry-After 头。</param>
    public static HttpResponseMessage Json(
        string body,
        HttpStatusCode status = HttpStatusCode.OK,
        int? retryAfter = null,
        DateTimeOffset? retryAfterDate = null)
    {
        var response = new HttpResponseMessage(status)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };

        if (retryAfter is int seconds)
        {
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds));
        }
        else if (retryAfterDate is DateTimeOffset date)
        {
            response.Headers.RetryAfter = new RetryConditionHeaderValue(date);
        }

        return response;
    }
}

/// <summary>内存版凭据存储，用来验证「不落 settings.json」这条红线之外的读写契约。</summary>
internal sealed class InMemorySecretStore : ISecretStore
{
    private readonly Dictionary<string, byte[]> _values = new(StringComparer.Ordinal);

    /// <summary>已写入的槽位数量。</summary>
    public int Count => _values.Count;

    /// <inheritdoc />
    public byte[]? Read(string slot)
    {
        SecretSlots.EnsureValid(slot, nameof(slot));
        return _values.TryGetValue(slot, out byte[]? value) ? value.ToArray() : null;
    }

    /// <inheritdoc />
    public void Write(string slot, byte[] value)
    {
        SecretSlots.EnsureValid(slot, nameof(slot));
        ArgumentNullException.ThrowIfNull(value);
        _values[slot] = value.ToArray();
    }

    /// <inheritdoc />
    public bool Delete(string slot)
    {
        SecretSlots.EnsureValid(slot, nameof(slot));
        return _values.Remove(slot);
    }
}

/// <summary>写入一律失败的凭据存储，用来验证「凭据落盘失败」时必须留下可诊断的痕迹。</summary>
internal sealed class WriteFailingSecretStore : ISecretStore
{
    private readonly Dictionary<string, byte[]> _values = new(StringComparer.Ordinal);

    /// <summary>是否被尝试写过。</summary>
    public bool WriteAttempted { get; private set; }

    /// <inheritdoc />
    public byte[]? Read(string slot)
    {
        SecretSlots.EnsureValid(slot, nameof(slot));
        return _values.TryGetValue(slot, out byte[]? value) ? value.ToArray() : null;
    }

    /// <inheritdoc />
    public void Write(string slot, byte[] value)
    {
        WriteAttempted = true;
        throw new IOException("凭据目录不可写。");
    }

    /// <inheritdoc />
    public bool Delete(string slot)
    {
        SecretSlots.EnsureValid(slot, nameof(slot));
        return _values.Remove(slot);
    }
}

/// <summary>可控的天气数据源桩，用于验证调度、退避与缓存回退，不触碰网络。</summary>
internal sealed class StubWeatherProvider : IWeatherProvider
{
    /// <inheritdoc />
    public WeatherProviderKind Kind { get; set; } = WeatherProviderKind.OpenMeteo;

    /// <inheritdoc />
    public bool IsPaused { get; set; }

    /// <inheritdoc />
    public DateTimeOffset? PausedUntil { get; set; }

    /// <summary>被调用次数。</summary>
    public int CallCount { get; private set; }

    /// <summary>最近一次请求的位置。</summary>
    public WeatherLocation? LastLocation { get; private set; }

    /// <summary>下一次调用要返回的结果。</summary>
    public WeatherFetchResult Result { get; set; } =
        WeatherFetchResult.Failure(WeatherFailureKind.Network, "未预设响应。");

    /// <summary>设置后 <see cref="FetchAsync"/> 会等它完成才返回，用于构造并发场景。</summary>
    public TaskCompletionSource? Gate { get; set; }

    /// <summary>设置后，当 <see cref="FetchAsync"/> 因传入取消令牌中止时会完成该信号。</summary>
    public TaskCompletionSource? CanceledSignal { get; set; }

    /// <inheritdoc />
    public async Task<WeatherFetchResult> FetchAsync(
        WeatherLocation location,
        CancellationToken cancellationToken = default)
    {
        CallCount++;
        LastLocation = location;

        if (Gate is TaskCompletionSource gate)
        {
            try
            {
                await gate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                CanceledSignal?.TrySetResult();
                throw;
            }
        }

        return Result;
    }
}

/// <summary>可控的地理编码桩，用于验证自动定位分支而不访问网络。</summary>
internal sealed class StubGeocodingService : IGeocodingService
{
    /// <summary>定位结果；为 <see langword="null"/> 时模拟定位失败。</summary>
    public WeatherLocation? Location { get; set; }

    /// <summary>被调用次数。</summary>
    public int CallCount { get; private set; }

    /// <inheritdoc />
    public Task<IReadOnlyList<WeatherLocation>> SearchAsync(
        string query,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<WeatherLocation> results = Location is null ? [] : [Location];
        return Task.FromResult(results);
    }

    /// <inheritdoc />
    public Task<WeatherLocation?> LocateAsync(CancellationToken cancellationToken = default)
    {
        CallCount++;
        return Task.FromResult(Location);
    }
}

/// <summary>可编排的 AI 额度来源桩，用于验证调度、隔离与并发合并，不触碰浏览器与网络。</summary>
internal sealed class FakeAiQuotaProvider : IAiQuotaProvider
{
    /// <summary>构造一个来源桩。</summary>
    /// <param name="kind">来源标识。</param>
    /// <param name="displayName">展示名称。</param>
    public FakeAiQuotaProvider(AiQuotaProviderKind kind, string displayName)
    {
        Kind = kind;
        DisplayName = displayName;
        Result = new AiQuotaSnapshot
        {
            Provider = kind,
            DisplayName = displayName,
            Succeeded = false,
            ErrorMessage = "未预设响应。",
        };
    }

    /// <inheritdoc />
    public AiQuotaProviderKind Kind { get; }

    /// <inheritdoc />
    public string DisplayName { get; }

    /// <inheritdoc />
    public bool RequiresBrowser { get; set; } = true;

    /// <inheritdoc />
    public bool BrowserOnly { get; set; }

    /// <summary>下一次调用要返回的快照。</summary>
    public AiQuotaSnapshot Result { get; set; }

    /// <summary>为 <see langword="true"/> 时 <see cref="FetchAsync"/> 直接抛异常。</summary>
    public bool Throw { get; set; }

    /// <summary>抛出的异常实例。</summary>
    public Exception Exception { get; set; } = new InvalidOperationException("采集失败。");

    /// <summary>被调用次数。</summary>
    public int CallCount { get; private set; }

    /// <summary>最近一次的采集上下文。</summary>
    public AiQuotaFetchContext? LastContext { get; private set; }

    /// <summary>设置后 <see cref="FetchAsync"/> 会等它完成才返回，用于构造并发场景。</summary>
    public TaskCompletionSource? Gate { get; set; }

    /// <summary>因取消令牌中止时完成该信号。</summary>
    public TaskCompletionSource? CanceledSignal { get; set; }

    /// <inheritdoc />
    public async Task<AiQuotaSnapshot> FetchAsync(
        AiQuotaFetchContext context,
        CancellationToken cancellationToken)
    {
        CallCount++;
        LastContext = context;

        // 与真实来源保持一致：需要浏览器的来源会按需申请连接，SDK 不预先连接。
        if (RequiresBrowser)
        {
            _ = await context.GetCdpAsync(cancellationToken).ConfigureAwait(false);
        }

        if (Gate is TaskCompletionSource gate)
        {
            try
            {
                await gate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                CanceledSignal?.TrySetResult();
                throw;
            }
        }

        if (Throw)
        {
            throw Exception;
        }

        return Result;
    }
}

/// <summary>固定返回某个结果的端点解析桩。</summary>
internal sealed class StubChromiumEndpointResolver : IChromiumEndpointResolver
{
    /// <summary>解析结果，默认是「没找到端口文件」。</summary>
    public ChromiumEndpointResult Result { get; set; } =
        ChromiumEndpointResult.Failure("未找到浏览器的远程调试端口文件，请先开启远程调试。");

    /// <summary>设置后 <see cref="Resolve"/> 直接抛异常，用于验证解析器的异常隔离。</summary>
    public Exception? Throw { get; set; }

    /// <summary>被调用次数，用于验证「不需要浏览器时不探测」。</summary>
    public int ResolveCount { get; private set; }

    /// <inheritdoc />
    public ChromiumEndpointResult Resolve()
    {
        ResolveCount++;

        if (Throw is Exception exception)
        {
            throw exception;
        }

        return Result;
    }
}

/// <summary>可编排的 CDP 客户端桩，实现采集所需的只读操作与补开页面的入口。</summary>
internal sealed class FakeCdpClient : IChromiumCdpClient
{
    /// <summary>浏览器返回的目标列表。</summary>
    public List<ChromiumTargetInfo> Targets { get; } = [];

    /// <summary>通过 <see cref="OpenPageAsync"/> 打开过的地址。</summary>
    public List<string> OpenedUrls { get; } = [];

    /// <summary>浏览器返回的 Cookie。</summary>
    public List<ChromiumCookie> Cookies { get; } = [];

    /// <summary>按表达式返回脚本结果；为 <see langword="null"/> 时返回 <see cref="EvaluationResult"/>。</summary>
    public Func<string, ChromiumEvaluationResult>? EvaluateHandler { get; set; }

    /// <summary>默认的脚本执行结果。</summary>
    public ChromiumEvaluationResult EvaluationResult { get; set; } = ChromiumEvaluationResult.Failure("未预设脚本结果。");

    /// <summary>设置后连接直接抛异常。</summary>
    public Exception? ConnectFailure { get; set; }

    /// <summary>连接次数。</summary>
    public int ConnectCount { get; private set; }

    /// <summary>附加次数。</summary>
    public int AttachCount { get; private set; }

    /// <summary>断开次数。</summary>
    public int DetachCount { get; private set; }

    /// <summary>释放次数。</summary>
    public int DisposeCount { get; private set; }

    /// <summary>设置后 <see cref="ConnectAsync"/> 会等它完成，用于构造握手卡住的场景。</summary>
    public TaskCompletionSource? ConnectGate { get; set; }

    /// <inheritdoc />
    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        ConnectCount++;

        if (ConnectGate is TaskCompletionSource gate)
        {
            await gate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        if (ConnectFailure is Exception failure)
        {
            throw failure;
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ChromiumTargetInfo>> GetTargetsAsync(CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<ChromiumTargetInfo>>(Targets);

    /// <inheritdoc />
    public Task<bool> OpenPageAsync(string url, CancellationToken cancellationToken = default)
    {
        OpenedUrls.Add(url);
        Targets.Add(new ChromiumTargetInfo($"opened-{Targets.Count}", "page", url, "Opened"));
        return Task.FromResult(true);
    }

    /// <inheritdoc />
    public Task<IChromiumCdpSession> AttachToTargetAsync(string targetId, CancellationToken cancellationToken = default)
    {
        AttachCount++;
        return Task.FromResult<IChromiumCdpSession>(new ChromiumCdpSession("session-1", targetId, string.Empty));
    }

    /// <inheritdoc />
    public Task DetachFromTargetAsync(IChromiumCdpSession session, CancellationToken cancellationToken = default)
    {
        DetachCount++;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ChromiumCookie>> GetCookiesAsync(
        IChromiumCdpSession session,
        IReadOnlyList<string>? urls = null,
        CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<ChromiumCookie>>(Cookies);

    /// <inheritdoc />
    public Task<ChromiumEvaluationResult> EvaluateAsync(
        IChromiumCdpSession session,
        string expression,
        CancellationToken cancellationToken = default)
        => Task.FromResult(EvaluateHandler is null ? EvaluationResult : EvaluateHandler(expression));

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        DisposeCount++;
        return ValueTask.CompletedTask;
    }
}

/// <summary>脚本化的 CDP 文本传输，按需把帧塞进接收队列，避免测试真的连浏览器。</summary>
internal sealed class FakeCdpTransport : ICdpTransport
{
    private readonly Channel<string> _incoming = Channel.CreateUnbounded<string>();

    /// <summary>已发送的消息，按顺序排列。</summary>
    public List<string> Sent { get; } = [];

    /// <summary>每次发送后的回调，可用于按 id 拼装响应帧。</summary>
    public Func<string, Task>? OnSend { get; set; }

    /// <summary>连接时使用的地址。</summary>
    public Uri? ConnectedUri { get; private set; }

    /// <summary>是否已释放。</summary>
    public bool Disposed { get; private set; }

    /// <inheritdoc />
    public Task ConnectAsync(Uri webSocketUri, CancellationToken cancellationToken = default)
    {
        ConnectedUri = webSocketUri;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task SendAsync(string payload, CancellationToken cancellationToken = default)
    {
        Sent.Add(payload);

        if (OnSend is not null)
        {
            await OnSend(payload).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task<string?> ReceiveAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await _incoming.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (ChannelClosedException)
        {
            return null;
        }
    }

    /// <summary>把一条帧排进接收队列。</summary>
    /// <param name="frame">完整的 JSON 文本。</param>
    public void Enqueue(string frame) => _incoming.Writer.TryWrite(frame);

    /// <summary>关闭接收队列，模拟浏览器断开连接。</summary>
    public void Complete() => _incoming.Writer.TryComplete();

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        Disposed = true;
        _incoming.Writer.TryComplete();
        return ValueTask.CompletedTask;
    }
}
