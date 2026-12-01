using System.Net;
using System.Net.Http.Headers;
using System.Text;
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
internal sealed record RecordedRequest(HttpMethod Method, Uri Uri, IReadOnlyDictionary<string, string> Headers)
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
    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var headers = request.Headers.ToDictionary(
            header => header.Key,
            header => string.Join(',', header.Value),
            StringComparer.OrdinalIgnoreCase);

        var recorded = new RecordedRequest(request.Method, request.RequestUri!, headers);
        _requests.Add(recorded);

        HttpResponseMessage response = _responder(recorded);
        response.RequestMessage = request;
        return Task.FromResult(response);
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
