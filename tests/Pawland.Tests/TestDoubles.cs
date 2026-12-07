using System.Net;
using System.Net.Http.Headers;
using System.Runtime.ExceptionServices;
using System.Text;
using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;
using Pawland.Core.Location;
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
        Dictionary<string, string> headers = request.Headers.ToDictionary(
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

/// <summary>可控的出口 IP 归属地查询桩，用于验证自动定位分支而不访问网络。</summary>
internal sealed class StubIpCityLookup : IIpCityLookup
{
    /// <summary>下一次查询要返回的结果；为 <see langword="null"/> 时模拟查询失败。</summary>
    public IpCityResult? Result { get; set; }

    /// <summary>查询开始时执行的回调，用于构造定位途中被重置的并发场景。</summary>
    public Action? OnLookup { get; set; }

    /// <summary>设置后 <see cref="LookupAsync"/> 会等它完成才返回，用于构造定位途中被重置的场景。</summary>
    public TaskCompletionSource? Gate { get; set; }

    /// <summary>被调用次数。</summary>
    public int CallCount { get; private set; }

    /// <summary>设置后 <see cref="LookupAsync"/> 直接抛出该异常，用于验证单源异常降级。</summary>
    public Exception? Exception { get; set; }

    /// <inheritdoc />
    public async Task<IpCityResult?> LookupAsync(CancellationToken cancellationToken = default)
    {
        CallCount++;
        OnLookup?.Invoke();

        if (Exception is Exception exception)
        {
            throw exception;
        }

        if (Gate is TaskCompletionSource gate)
        {
            await gate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        return Result;
    }
}

/// <summary>可控的行政区划目录桩，用于验证调度层的第一层定位分支而不访问网络。</summary>
internal sealed class StubRegionCatalog : IRegionCatalogService
{
    /// <summary>目录内容。</summary>
    public IReadOnlyList<AdministrativeRegion> Regions { get; } = [];

    /// <summary>自动定位给出的匹配结果；为 <see langword="null"/> 时模拟无匹配。</summary>
    public AdministrativeRegion? MatchResult { get; set; }

    /// <summary>目录载入被调用次数。</summary>
    public int LoadCount { get; private set; }

    /// <summary>最近一次匹配请求的城市名。</summary>
    public string? LastMatchCity { get; private set; }

    /// <inheritdoc />
    public Task<IReadOnlyList<AdministrativeRegion>> GetRegionsAsync(CancellationToken cancellationToken = default)
    {
        LoadCount++;
        return Task.FromResult<IReadOnlyList<AdministrativeRegion>>(Regions);
    }

    /// <inheritdoc />
    public IReadOnlyList<AdministrativeRegion> Search(
        string query,
        int maxResults = IRegionCatalogService.DefaultSearchResults)
    {
        List<AdministrativeRegion> results = [];
        foreach (AdministrativeRegion region in Regions)
        {
            if (results.Count >= maxResults)
            {
                break;
            }

            if (region.FullName.Contains(query, StringComparison.Ordinal))
            {
                results.Add(region);
            }
        }

        return results;
    }

    /// <inheritdoc />
    public AdministrativeRegion? MatchCity(string city, string? province)
    {
        LastMatchCity = city;
        return MatchResult;
    }
}

/// <summary>可控的第二层位置转换桩，用于验证调度层而不访问第三方接口。</summary>
internal sealed class StubWeatherLocationResolver : IWeatherLocationResolver, IPlaceWeatherLocationResolver
{
    /// <inheritdoc />
    public WeatherProviderKind Kind { get; set; } = WeatherProviderKind.OpenMeteo;

    /// <summary>转换结果；为 <see langword="null"/> 时模拟转换失败。</summary>
    public WeatherLocation? Location { get; set; }

    /// <summary>按统一位置模型转换的结果；未预设时按硬失败处理。</summary>
    public WeatherLocationResolution? PlaceResult { get; set; }

    /// <summary>被调用次数，旧区划入口与统一位置入口共用。</summary>
    public int CallCount { get; private set; }

    /// <summary>最近一次转换的区划条目。</summary>
    public AdministrativeRegion? LastRegion { get; private set; }

    /// <summary>最近一次转换的统一位置。</summary>
    public LocationPlace? LastPlace { get; private set; }

    /// <summary>设置后转换会等它完成才返回，用于构造转换途中清除缓存的场景。</summary>
    public TaskCompletionSource? Gate { get; set; }

    /// <inheritdoc />
    public async Task<WeatherLocation?> ResolveAsync(
        AdministrativeRegion region,
        CancellationToken cancellationToken = default)
    {
        CallCount++;
        LastRegion = region;
        await WaitAsync(cancellationToken).ConfigureAwait(false);

        return Location;
    }

    /// <inheritdoc />
    public async Task<WeatherLocationResolution> ResolveAsync(
        LocationPlace place,
        CancellationToken cancellationToken = default)
    {
        CallCount++;
        LastPlace = place;
        await WaitAsync(cancellationToken).ConfigureAwait(false);

        return PlaceResult ?? WeatherLocationResolution.Failed("未预设位置转换结果。");
    }

    /// <summary>等待外部放行，用于构造并发场景。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    private async Task WaitAsync(CancellationToken cancellationToken)
    {
        if (Gate is TaskCompletionSource gate)
        {
            await gate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>可控的独立自动定位桩，用于验证天气调度对定位服务的依赖而不访问网络。</summary>
internal sealed class StubAutoLocationService : IAutoLocationService
{
    /// <inheritdoc />
    public LocationProbeState State { get; set; } = LocationProbeState.Idle;

    /// <inheritdoc />
    public LocationPlace? Current { get; set; }

    /// <inheritdoc />
    public DateTimeOffset? ResolvedAt { get; set; }

    /// <summary>下一次 <see cref="EnsureLocatedAsync"/> 返回的位置；为 <see langword="null"/> 时模拟定位失败。</summary>
    public LocationPlace? Result { get; set; }

    /// <summary><see cref="EnsureLocatedAsync"/> 被调用次数。</summary>
    public int EnsureCallCount { get; private set; }

    /// <summary><see cref="Reset"/> 被调用次数。</summary>
    public int ResetCount { get; private set; }

    /// <summary>最近一次调用是否要求强制重新定位。</summary>
    public bool? LastForce { get; private set; }

    /// <summary>设置后定位会等它完成才返回，用于构造并发场景。</summary>
    public TaskCompletionSource? Gate { get; set; }

    /// <inheritdoc />
    public event EventHandler? StateChanged
    {
        add { }
        remove { }
    }

    /// <inheritdoc />
    public async Task<LocationPlace?> EnsureLocatedAsync(
        bool force = false,
        CancellationToken cancellationToken = default)
    {
        EnsureCallCount++;
        LastForce = force;
        cancellationToken.ThrowIfCancellationRequested();

        if (Gate is TaskCompletionSource gate)
        {
            await gate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        Current = Result;
        return Result;
    }

    /// <inheritdoc />
    public void Reset()
    {
        ResetCount++;
        Current = null;
        ResolvedAt = null;
        State = LocationProbeState.Idle;
    }
}

/// <summary>可编排的 AI 额度来源桩，用于验证调度、隔离与并发合并，不触碰网络。</summary>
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

    /// <summary>
    /// 数据通道：默认按主动 HTTP 拉取，便于直接验证刷新队列；
    /// 需要模拟网页源时改成 <see cref="AiQuotaProviderTransport.BridgePush"/>。
    /// </summary>
    public AiQuotaProviderTransport Transport { get; set; } = AiQuotaProviderTransport.HttpPull;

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

/// <summary>可控的系统区域与语言桩，用于验证定位路径的分流与语言映射而不依赖本机设置。</summary>
internal sealed class StubLocaleProvider : ISystemLocaleProvider
{
    /// <summary>区域格式，默认中国大陆。</summary>
    public string RegionFormat { get; set; } = SystemLocaleProvider.MainlandRegionFormat;

    /// <inheritdoc />
    public bool IsMainlandChinaRegion => string.Equals(
        RegionFormat,
        SystemLocaleProvider.MainlandRegionFormat,
        StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc />
    public string DisplayLanguage { get; set; } = "zh-CN";

    /// <inheritdoc />
    public string IpWhoisLanguage { get; set; } = "zh-CN";

    /// <inheritdoc />
    public string OpenMeteoLanguage { get; set; } = "zh";

    /// <inheritdoc />
    public string QWeatherLanguage { get; set; } = "zh";
}

/// <summary>可控的其他地区地点检索桩，用于验证手动检索的分流而不访问网络。</summary>
internal sealed class StubGlobalPlaceSearch : IGlobalPlaceSearchService
{
    /// <summary>下一次检索返回的候选。</summary>
    public List<LocationPlace> Results { get; } = [];

    /// <summary>被调用次数。</summary>
    public int CallCount { get; private set; }

    /// <summary>最近一次检索的关键词。</summary>
    public string? LastQuery { get; private set; }

    /// <inheritdoc />
    public Task<IReadOnlyList<LocationPlace>> SearchAsync(
        string query,
        int maxResults = IGlobalPlaceSearchService.DefaultSearchResults,
        CancellationToken cancellationToken = default)
    {
        CallCount++;
        LastQuery = query;
        cancellationToken.ThrowIfCancellationRequested();

        IReadOnlyList<LocationPlace> results = maxResults >= Results.Count
            ? Results
            : [.. Results.Take(maxResults)];

        return Task.FromResult(results);
    }
}

/// <summary>可控的出口 IP 归属查询桩，用于验证主备回退而不访问网络。</summary>
internal sealed class StubGlobalIpLocationLookup : IGlobalIpLocationLookup
{
    /// <summary>下一次查询返回的位置；为 <see langword="null"/> 时模拟查询失败。</summary>
    public LocationPlace? Result { get; set; }

    /// <summary>被调用次数。</summary>
    public int CallCount { get; private set; }

    /// <summary>设置后 <see cref="LookupAsync"/> 会等它完成才返回，用于构造并发与重置场景。</summary>
    public TaskCompletionSource? Gate { get; set; }

    /// <summary>设置后 <see cref="LookupAsync"/> 直接抛出该异常，用于验证单源异常降级。</summary>
    public Exception? Exception { get; set; }

    /// <inheritdoc />
    public async Task<LocationPlace?> LookupAsync(CancellationToken cancellationToken = default)
    {
        CallCount++;

        if (Gate is TaskCompletionSource gate)
        {
            await gate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        if (Exception is Exception exception)
        {
            throw exception;
        }

        return Result;
    }
}
