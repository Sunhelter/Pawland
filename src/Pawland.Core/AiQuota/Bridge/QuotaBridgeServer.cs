using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Pawland.Core.Capsules;
using Pawland.Core.Diagnostics;
using Pawland.Core.Settings;

namespace Pawland.Core.AiQuota.Bridge;

/// <summary>
/// 篡改猴脚本专用的本地回环 HTTP 服务（ADR-0008）：仅绑定 <c>127.0.0.1</c>，提供健康检查、
/// 一次性配对、额度快照摄入、按需刷新计划与已接入账号清单五个业务端点（另附配对引导页与脚本设置壳页）。
/// </summary>
/// <remarks>
/// <para><b>为何不使用 HttpListener</b>：<c>HttpListener</c> 在 Windows 上依赖 URL ACL，普通权限无法运行；
/// 此处使用 <see cref="TcpListener"/> 实现最小 HTTP/1.1，无管理员权限与外部包依赖，
/// 也可在测试中使用 <c>port = 0</c> 由系统分配端口完成环回验证。</para>
/// <para><b>安全边界</b>：仅绑定回环地址；不返回任何 <c>Access-Control-Allow-Origin</c>，普通网页跨站请求
/// 由浏览器同源策略拦截（脚本经扩展后台发起请求，不受此限）；请求头上限 16 KiB、正文上限 256 KiB，
/// 单连接 5 秒超时，限制并发连接数；日志不记录令牌、配对码与响应正文。</para>
/// <para><b>启动失败不阻断应用</b>：端口被占用等绑定失败仅记录 Warning 并暴露 <see cref="FailureReason"/>，
/// 供设置页展示，不抛出未捕获异常。</para>
/// </remarks>
public sealed class QuotaBridgeServer : IAsyncDisposable, IDisposable
{
    /// <summary>单次请求头（含请求行）的字节上限。</summary>
    public const int MaxHeaderBytes = 16 * 1024;

    /// <summary>单次请求正文的字节上限；超出立即返回 413。</summary>
    public const int MaxBodyBytes = 256 * 1024;

    /// <summary>单连接从读取到写完响应的时间上限，防止慢连接长期占用线程。</summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);

    /// <summary>同时处理的连接数上限。</summary>
    public const int MaxConcurrentConnections = 4;

    /// <summary>健康检查端点。</summary>
    public const string HealthPath = "/v1/bridge/health";

    /// <summary>配对引导页端点。</summary>
    public const string PairPagePath = "/pair";

    /// <summary>配对码兑换端点。</summary>
    public const string PairApiPath = "/v1/bridge/pair";

    /// <summary>额度快照摄入端点。</summary>
    public const string IngestPath = "/v1/bridge/ingest";

    /// <summary>按需刷新计划端点：脚本据此决定本轮刷新的来源。</summary>
    public const string PlanPath = "/v1/bridge/plan";

    /// <summary>脚本设置壳页端点：由篡改猴脚本渲染为可视化设置页（ADR-0008）。</summary>
    public const string SettingsPath = "/settings";

    /// <summary>已接入账号只读清单端点，供脚本设置页列出账号。</summary>
    public const string AccountsPath = "/v1/bridge/accounts";

    /// <summary>参与计划与脚本同步的网页源，按展示顺序排列；OpenCode Go 使用 API Key 直连，不在此列。</summary>
    private static readonly AiQuotaProviderKind[] WebProviderKinds =
    [
        AiQuotaProviderKind.GeminiWeb,
        AiQuotaProviderKind.AntigravityWeb,
        AiQuotaProviderKind.StitchWeb,
        AiQuotaProviderKind.WorkBuddy,
        AiQuotaProviderKind.DeepSeekWeb,
    ];

    private const string LogScope = "quota/bridge";

    private const string JsonContentType = "application/json; charset=utf-8";

    private const string HtmlContentType = "text/html; charset=utf-8";

    /// <summary>本地引导页与设置壳页的 CSP：禁用外部资源与内联脚本，且禁止被其他页面嵌入。</summary>
    private const string PageSecurityPolicy =
        "default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";

    /// <summary>页面中展示配对码的最大长度，避免超长参数破坏排版。</summary>
    private const int MaxPairingCodeDisplayLength = 128;

    /// <summary>脚本版本号的最大保留长度。</summary>
    private const int MaxScriptVersionLength = 32;

    /// <summary>单次请求行的最大字符数。</summary>
    private const int MaxRequestLineLength = 2048;

    /// <summary>账号标识的最大保留长度，避免超长文本使计划响应膨胀。</summary>
    private const int MaxAccountIdLength = 64;

    private readonly QuotaBridgeAuth _auth;
    private readonly UserscriptQuotaIngestor _ingestor;
    private readonly AiQuotaCapsuleService _capsules;
    private readonly int _port;
    private readonly Log? _log;
    private readonly string _appVersion;
    private readonly Func<DateTimeOffset> _clock;

    private readonly Lock _lifecycleGate = new();
    private readonly SemaphoreSlim _slots = new(MaxConcurrentConnections, MaxConcurrentConnections);
    private readonly ConcurrentDictionary<Task, byte> _connections = new();

    /// <summary>各来源最近一次被接受的同步时刻与账号标识，计划据此计算到期时间。</summary>
    private readonly ConcurrentDictionary<AiQuotaProviderKind, SyncStamp> _syncStamps = new();

    /// <summary>
    /// 用户在设置页点击「立即刷新」后排队的手动来源，值为入队时刻（按先后顺序追加在常规任务之后）。
    /// 派发时消费；该来源正常摄入时也会清除，避免重复派发已同步任务。
    /// </summary>
    private readonly ConcurrentDictionary<AiQuotaProviderKind, DateTimeOffset> _manualQueue = new();

    /// <summary>
    /// 手动任务已派发但脚本尚未回传结果的时刻，仅用于界面判断等待状态。
    /// 若脚本缺缓存或网络失败而未回传 <c>POST /v1/bridge/ingest</c>，超过
    /// <see cref="ManualDispatchLease"/> 后按钮恢复可点击状态，允许重新发起。
    /// </summary>
    private readonly ConcurrentDictionary<AiQuotaProviderKind, DateTimeOffset> _manualDispatchedAt = new();

    /// <summary>手动任务派发后等待结果的租约：超时后允许用户重新发起。</summary>
    private static readonly TimeSpan ManualDispatchLease = TimeSpan.FromMinutes(3);

    /// <summary>
    /// 各来源最近一次被下发至脚本的时刻，作为队列的轮转位。
    /// </summary>
    /// <remarks>
    /// 脚本在缺缓存、无法计算 <c>SAPISIDHASH</c>、站点请求失败等情况下不会回传 <c>POST /v1/bridge/ingest</c>，
    /// 仅依据摄入时刻排序会使此类来源长期滞留队首，导致其他来源无法获得调度机会。因此排序键取
    /// 「上次同步」与「上次派发」中的较晚者：派发即让位，确保队列轮转推进。
    /// </remarks>
    private readonly ConcurrentDictionary<AiQuotaProviderKind, DateTimeOffset> _lastDispatchedAt = new();

    /// <summary>
    /// 全局最近一次「常规任务」派发时刻（<see cref="DateTimeOffset.UtcTicks"/>，<c>0</c> 表示尚未派发）。
    /// </summary>
    /// <remarks>
    /// 常规任务之间至少间隔一个更新周期（<see cref="AiQuotaCapsuleService.StaggeredInterval"/>）：
    /// 脚本通常按 15 秒轮询，而来源轮转按分钟计算，若无该门控，每次计划请求都会额外派发站点刷新。
    /// 手动队列（用户点击「立即刷新」）不受此门控限制。该状态仅保存在内存中，重启即清空。
    /// </remarks>
    private long _lastRegularDispatchedTicks;

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;
    private string? _failureReason;
    private int _boundPort;
    private bool _disposed;
    private volatile QuotaBridgeRuntimeState _state = QuotaBridgeRuntimeState.Empty;

    /// <summary>
    /// 运行态的读-改-写同步锁：每个连接均在独立任务中处理，计划与摄入会并发更新同一份状态，
    /// 仅依赖 <see langword="volatile"/> 无法避免读旧写回引起的字段丢失。
    /// </summary>
    private readonly Lock _stateGate = new();

    /// <summary>初始化本地回环桥接 HTTP 服务。</summary>
    /// <param name="auth">配对状态机，提供令牌校验与一次性配对码。</param>
    /// <param name="ingestor">原始响应到快照的分发器。</param>
    /// <param name="capsules">胶囊服务，摄入后的快照写入其内存与磁盘缓存。</param>
    /// <param name="port">监听端口；<c>0</c> 表示由系统分配临时端口（仅测试使用）。</param>
    /// <param name="log">诊断日志；为 <see langword="null"/> 时静默。</param>
    /// <param name="appVersion">配对响应中返回给脚本的应用版本；为 <see langword="null"/> 时取程序集版本。</param>
    /// <param name="clock">取当前时间的委托，便于测试。</param>
    /// <exception cref="ArgumentNullException">任一必需依赖为 <see langword="null"/>。</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="port"/> 不在 0 或 [1024, 65535] 范围内。</exception>
    public QuotaBridgeServer(
        QuotaBridgeAuth auth,
        UserscriptQuotaIngestor ingestor,
        AiQuotaCapsuleService capsules,
        int port = AiQuotaSettings.DefaultBridgePort,
        Log? log = null,
        string? appVersion = null,
        Func<DateTimeOffset>? clock = null)
    {
        ArgumentNullException.ThrowIfNull(auth);
        ArgumentNullException.ThrowIfNull(ingestor);
        ArgumentNullException.ThrowIfNull(capsules);

        if (port != 0 && port is < AiQuotaSettings.MinBridgePort or > AiQuotaSettings.MaxBridgePort)
        {
            throw new ArgumentOutOfRangeException(
                nameof(port),
                port,
                $"桥接端口只能是 0（由系统分配）或 {AiQuotaSettings.MinBridgePort} 到 {AiQuotaSettings.MaxBridgePort} 之间的整数。");
        }

        _auth = auth;
        _ingestor = ingestor;
        _capsules = capsules;
        _port = port;
        _log = log;
        _appVersion = string.IsNullOrWhiteSpace(appVersion) ? DefaultAppVersion() : appVersion.Trim();
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    /// <summary>快照摄入事件：请求被接受且写入胶囊服务后触发，供宿主即时重绘与设置页展示。</summary>
    public event EventHandler<QuotaBridgeSnapshotEventArgs>? SnapshotIngested;

    /// <summary>
    /// 脚本成功兑换配对令牌后触发，供设置页把「未配对」状态刷新成「已配对」。
    /// </summary>
    /// <remarks>在桥接请求线程上触发，订阅方需要自行切回 UI 线程（宿主统一走它自己的调度器）。</remarks>
    public event EventHandler? Paired;

    /// <summary>
    /// 脚本每一次通过鉴权的计划检查后触发，供设置页刷新「最近计划检查」与排队倒计时。
    /// </summary>
    /// <remarks>在桥接请求线程上触发，订阅方需要自行切回 UI 线程；订阅方抛异常不影响计划响应。</remarks>
    public event EventHandler? PlanChecked;

    /// <summary>服务是否已经绑定端口并在接受连接。</summary>
    public bool IsRunning => Volatile.Read(ref _listener) is not null;

    /// <summary>实际监听端口；未启动或端口为 <c>0</c> 且尚未绑定时为 <c>0</c>。</summary>
    public int BoundPort => Volatile.Read(ref _boundPort);

    /// <summary>启动失败的中文原因；成功启动后为 <see langword="null"/>。</summary>
    public string? FailureReason => Volatile.Read(ref _failureReason);

    /// <summary>最近一次被接受的同步时刻。</summary>
    public DateTimeOffset? LastSyncAt => _state.LastSyncAt;

    /// <summary>最近一次被接受的同步所带的脚本版本。</summary>
    public string? LastScriptVersion => _state.LastScriptVersion;

    /// <summary>最近一次被接受的同步所属来源。</summary>
    public AiQuotaProviderKind? LastSyncedProvider => _state.LastSyncedProvider;

    /// <summary>最近一次通过鉴权的脚本计划检查时刻；从未检查过时为 <see langword="null"/>。</summary>
    /// <remarks>只存在内存里，桥接重建或应用重启即清空。</remarks>
    public DateTimeOffset? LastPlanCheckAt => _state.LastPlanCheckAt;

    /// <summary>脚本最近经 <c>X-Pawland-Poll-Seconds</c> 上报的有效轮询间隔（秒）；未上报时为 <see langword="null"/>。</summary>
    public int? ScriptPollIntervalSeconds => _state.ScriptPollIntervalSeconds;

    /// <summary>运行态快照，一次性取到全部字段的同一份状态。</summary>
    public QuotaBridgeRuntimeState SyncState => _state;

    /// <summary>脚本设置壳页地址，供设置页「脚本设置」按钮用默认浏览器打开。</summary>
    /// <returns>形如 <c>http://127.0.0.1:19820/settings</c>；桥接未运行时为 <see langword="null"/>。</returns>
    public Uri? BuildSettingsUri()
    {
        int port = BoundPort;

        return IsRunning && port > 0
            ? new Uri(string.Concat(
                "http://127.0.0.1:",
                port.ToString(CultureInfo.InvariantCulture),
                SettingsPath))
            : null;
    }

    /// <summary>
    /// 把来源加入「手动更新队列」，让已配对的脚本在下一次计划请求里带上它。
    /// </summary>
    /// <param name="kind">要排队的来源；为 <see langword="null"/> 时把全部已启用的网页源一起排队。</param>
    /// <remarks>
    /// <para>供设置页卡片的「立即刷新」与灵动岛的「全部刷新」使用：应用自身不再替网页源发请求，
    /// 只排队，真正采集仍由脚本在浏览器里完成。</para>
    /// <para>手动任务追加在常规任务之后，不抢占队列；同一来源重复点击只保留一条。
    /// 标记只存在于内存，派发一次即消费；该来源被正常摄入时同样清除。未定义的来源忽略。</para>
    /// <para>排队与派发后的等待状态都可以用 <see cref="IsRefreshQueued"/> 查询，设置页据此给按钮置灰。</para>
    /// </remarks>
    public void RequestRefresh(AiQuotaProviderKind? kind = null)
    {
        DateTimeOffset now = _clock();

        if (kind is AiQuotaProviderKind single)
        {
            if (IsWebProvider(single))
            {
                _manualQueue[single] = now;
            }

            return;
        }

        foreach (AiQuotaProviderKind candidate in WebProviderKinds)
        {
            if (_capsules.IsEnabled(candidate))
            {
                _manualQueue[candidate] = now;
            }
        }
    }

    /// <summary>清空手动更新队列与在途等待状态；重置配对后脚本暂时连不上，排队已经没有意义。</summary>
    public void ClearRefreshQueue()
    {
        _manualQueue.Clear();
        _manualDispatchedAt.Clear();
    }

    /// <summary>
    /// 某个网页源是否尚未返回结果：位于手动队列中，或已派发尚在等待结果租约内。
    /// </summary>
    /// <param name="kind">要查询的来源。</param>
    /// <returns>桥接运行中且该来源处于排队或等待结果状态时为 <see langword="true"/>；否则为 <see langword="false"/>。</returns>
    /// <remarks>设置页据此提供「立即刷新」按钮的超时重置保护：脚本长期未回传结果时，租约到期后按钮恢复可重试。</remarks>
    public bool IsRefreshQueued(AiQuotaProviderKind kind)
    {
        if (!IsRunning || !IsWebProvider(kind))
        {
            return false;
        }

        if (_manualQueue.ContainsKey(kind))
        {
            return true;
        }

        if (!_manualDispatchedAt.TryGetValue(kind, out DateTimeOffset dispatchedAt))
        {
            return false;
        }

        if (_clock() - dispatchedAt <= ManualDispatchLease)
        {
            return true;
        }

        _manualDispatchedAt.TryRemove(kind, out _);
        return false;
    }

    /// <summary>
    /// 某个网页源是否仍在手动队列中等待脚本下一次计划请求取走（尚未派发）。
    /// </summary>
    /// <param name="kind">要查询的来源。</param>
    /// <returns>桥接运行中且该来源仍在手动队列里时为 <see langword="true"/>。</returns>
    /// <remarks>
    /// 与 <see cref="IsRefreshQueued"/> 的差别在于：任务已被 <c>/v1/bridge/plan</c> 取走、
    /// 处于等待结果租约内时返回 <see langword="false"/>，避免设置页按钮重新从满周期倒计时。
    /// </remarks>
    public bool IsRefreshAwaitingPlan(AiQuotaProviderKind kind)
        => IsRunning && IsWebProvider(kind) && _manualQueue.ContainsKey(kind);

    /// <summary>
    /// 绑定回环端口并开始接受连接。失败只记录原因，不抛异常。
    /// </summary>
    /// <returns>已处于运行状态（含此前已启动）时为 <see langword="true"/>。</returns>
    public bool Start()
    {
        lock (_lifecycleGate)
        {
            if (_disposed)
            {
                return false;
            }

            if (_listener is not null)
            {
                return true;
            }

            var listener = new TcpListener(IPAddress.Loopback, _port);

            try
            {
                // 独占绑定：端口被占用时明确失败，而不是与另一个进程共享同一个端口。
                listener.ExclusiveAddressUse = true;
                listener.Start();
            }
            catch (SocketException ex)
            {
                listener.Dispose();
                string detail = DescribeSocketError(ex.SocketErrorCode);
                Volatile.Write(
                    ref _failureReason,
                    $"端口 {_port} 绑定失败（{detail}），额度同步桥接未启动。");
                _log?.Write(
                    _clock(),
                    LogLevel.Warning,
                    LogScope,
                    $"端口 {_port} 绑定失败（{ex.SocketErrorCode}），额度同步桥接未启动。");
                return false;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                listener.Dispose();
                Volatile.Write(ref _failureReason, $"端口 {_port} 启动失败，额度同步桥接未启动。");
                _log?.Write(
                    _clock(),
                    LogLevel.Warning,
                    LogScope,
                    $"端口 {_port} 绑定失败（{ex.GetType().Name}），额度同步桥接未启动。");
                return false;
            }

            Volatile.Write(ref _boundPort, ((IPEndPoint)listener.LocalEndpoint).Port);
            _cts = new CancellationTokenSource();
            Volatile.Write(ref _failureReason, null);
            _listener = listener;
            _acceptTask = AcceptLoopAsync(listener, _cts.Token);

            return true;
        }
    }

    /// <summary>停止服务并释放端口；未启动时不执行任何操作。</summary>
    /// <returns>停止流程完成的任务。</returns>
    public async ValueTask StopAsync()
    {
        Task? accept;
        TcpListener? listener;
        CancellationTokenSource? cancellation;

        lock (_lifecycleGate)
        {
            accept = _acceptTask;
            listener = _listener;
            cancellation = _cts;

            _acceptTask = null;
            _listener = null;
            _cts = null;
        }

        if (cancellation is not null)
        {
            try
            {
                await cancellation.CancelAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                // 已释放，忽略。
            }
        }

        // 先停止监听器，立即释放端口，避免后续到达的连接被接收。
        listener?.Stop();

        if (accept is not null)
        {
            await IgnoreAsync(accept).ConfigureAwait(false);
        }

        Task[] pending = [.. _connections.Keys];
        if (pending.Length > 0)
        {
            await IgnoreAsync(Task.WhenAll(pending)).ConfigureAwait(false);
        }

        cancellation?.Dispose();

        // 与 BoundPort 的 Volatile.Read 对称，避免停止后仍读取到旧端口。
        Volatile.Write(ref _boundPort, 0);
    }

    /// <summary>释放服务；可重复调用。</summary>
    public async ValueTask DisposeAsync()
    {
        lock (_lifecycleGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        await StopAsync().ConfigureAwait(false);

        // 停止后不再接收新连接；待现有连接任务全部释放信号量后再释放实例。
        if (_connections.IsEmpty)
        {
            _slots.Dispose();
        }
    }

    /// <summary>同步释放；内部等待停止流程完成，供 <c>using</c> 与宿主关闭路径使用。</summary>
    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    /// <summary>默认的应用版本，取程序集版本的前三段。</summary>
    private static string DefaultAppVersion()
        => typeof(QuotaBridgeServer).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    /// <summary>将套接字错误码映射为面向用户的中文原因，避免暴露底层枚举名。</summary>
    /// <param name="error">套接字错误码。</param>
    private static string DescribeSocketError(SocketError error) => error switch
    {
        SocketError.AddressAlreadyInUse => "端口已被其他程序占用",
        SocketError.AccessDenied => "访问受系统策略限制",
        SocketError.AddressNotAvailable => "本机回环地址不可用",
        _ => "本地监听端口绑定失败",
    };

    /// <summary>等待任务结束，同时吞掉停止流程里预期会出现的取消与套接字异常。</summary>
    /// <param name="task">要等待的任务。</param>
    private static async Task IgnoreAsync(Task task)
    {
        try
        {
            await task.WaitAsync(RequestTimeout).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or SocketException or ObjectDisposedException)
        {
            // 停止阶段不接受也不上报这类异常：端口已经释放，剩余任务会自行退出。
        }
    }

    /// <summary>接受连接的主循环；取消或监听器停止即退出。</summary>
    /// <param name="listener">已绑定的监听器。</param>
    /// <param name="token">停止令牌。</param>
    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient client;

            try
            {
                client = await listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException or InvalidOperationException)
            {
                // 停止服务或套接字已关闭，正常退出。
                break;
            }

            Task connection = Task.Run(() => HandleClientAsync(client, token), CancellationToken.None);
            _connections[connection] = 0;
            _ = connection.ContinueWith(
                completed => _connections.TryRemove(completed, out _),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
    }

    /// <summary>处理单个连接：限制并发与超时、读取请求、路由并写回响应，最后关闭连接。</summary>
    /// <param name="client">已接受的连接。</param>
    /// <param name="token">服务停止令牌。</param>
    private async Task HandleClientAsync(TcpClient client, CancellationToken token)
    {
        using (client)
        {
            bool slotHeld = false;

            try
            {
                slotHeld = await _slots.WaitAsync(TimeSpan.Zero, token).ConfigureAwait(false);

                using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(RequestTimeout);

                client.NoDelay = true;
                client.SendTimeout = (int)RequestTimeout.TotalMilliseconds;
                client.ReceiveTimeout = (int)RequestTimeout.TotalMilliseconds;

                NetworkStream stream = client.GetStream();

                BridgeResponse response;
                if (!slotHeld)
                {
                    response = Error(503, "并发连接过多，请稍后重试。");
                }
                else
                {
                    try
                    {
                        BridgeRequest request = await ReadRequestAsync(stream, deadline.Token).ConfigureAwait(false);
                        response = Route(request);
                    }
                    catch (BridgeRequestException ex)
                    {
                        response = Error(ex.StatusCode, ex.Message);
                    }
                }

                await WriteResponseAsync(stream, response, deadline.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 读写超时或服务关闭：直接断开，防止慢连接占用资源。
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
            {
                // 客户端提前断开，属正常情况。
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _log?.Write(_clock(), LogLevel.Warning, LogScope, $"桥接连接处理失败：{ex.GetType().Name}。");
            }
            finally
            {
                if (slotHeld)
                {
                    _slots.Release();
                }
            }
        }
    }

    /// <summary>读取并解析一个 HTTP/1.1 请求；超出上限时抛出 <see cref="BridgeRequestException"/>。</summary>
    /// <param name="stream">连接的数据流。</param>
    /// <param name="token">带超时的取消令牌。</param>
    /// <exception cref="BridgeRequestException">请求格式错误、超出上限或提前断开。</exception>
    private static async Task<BridgeRequest> ReadRequestAsync(NetworkStream stream, CancellationToken token)
    {
        byte[] buffer = new byte[4096];
        using MemoryStream received = new(4096);
        int headerEnd = -1;
        int scanned = 0;

        while (headerEnd < 0)
        {
            int read = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
            if (read <= 0)
            {
                throw new BridgeRequestException(400, "连接在请求读取完成前关闭。");
            }

            received.Write(buffer, 0, read);
            headerEnd = FindHeaderEnd(received.GetBuffer(), (int)received.Length, ref scanned);

            // 先查找结束标记再校验上限：单次读取可能包含部分正文，不能将正文计入请求头长度。
            if (headerEnd < 0 && received.Length > MaxHeaderBytes)
            {
                throw new BridgeRequestException(413, $"请求头超出 {MaxHeaderBytes / 1024} KiB 上限。");
            }
        }

        if (headerEnd + 4 > MaxHeaderBytes)
        {
            throw new BridgeRequestException(413, $"请求头超出 {MaxHeaderBytes / 1024} KiB 上限。");
        }

        byte[] headerBytes = received.GetBuffer();
        string headerText = Encoding.UTF8.GetString(headerBytes, 0, headerEnd);
        string[] lines = headerText.Split("\r\n", StringSplitOptions.None);

        if (lines.Length == 0 || lines[0].Length == 0)
        {
            throw new BridgeRequestException(400, "请求行缺失。");
        }

        if (lines[0].Length > MaxRequestLineLength)
        {
            throw new BridgeRequestException(400, "请求行过长。");
        }

        (string method, string target) = ParseRequestLine(lines[0]);
        Dictionary<string, string> headers = ParseHeaders(lines);

        int bodyStart = headerEnd + 4;
        int contentLength = ReadContentLength(headers);

        while (received.Length < bodyStart + contentLength)
        {
            int read = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
            if (read <= 0)
            {
                throw new BridgeRequestException(400, "请求正文不完整。");
            }

            received.Write(buffer, 0, read);
        }

        byte[] body = new byte[contentLength];
        if (contentLength > 0)
        {
            // 读取正文期间 MemoryStream 可能扩容，需在此后重新获取底层缓冲区引用。
            Buffer.BlockCopy(received.GetBuffer(), bodyStart, body, 0, contentLength);
        }

        int separator = target.IndexOf('?', StringComparison.Ordinal);
        string path = separator < 0 ? target : target[..separator];
        string query = separator < 0 ? string.Empty : target[(separator + 1)..];

        if (!path.StartsWith('/'))
        {
            throw new BridgeRequestException(400, "请求目标必须是绝对路径。");
        }

        return new BridgeRequest(method, path, query, headers, body);
    }

    /// <summary>在已读取字节中查找请求头结束标记（<c>\r\n\r\n</c>），仅扫描新增部分。</summary>
    /// <param name="buffer">已读缓冲区。</param>
    /// <param name="length">有效长度。</param>
    /// <param name="scanned">上次扫描到的位置，调用后更新。</param>
    /// <returns>头结束位置（不含结束标记）；未找到时为 <c>-1</c>。</returns>
    private static int FindHeaderEnd(byte[] buffer, int length, ref int scanned)
    {
        int start = Math.Max(0, scanned - 3);

        for (int index = start; index + 3 < length; index++)
        {
            if (buffer[index] == '\r'
                && buffer[index + 1] == '\n'
                && buffer[index + 2] == '\r'
                && buffer[index + 3] == '\n')
            {
                scanned = length;
                return index;
            }
        }

        scanned = length;
        return -1;
    }

    /// <summary>解析请求行，提取方法与请求目标。</summary>
    /// <param name="line">请求行。</param>
    /// <exception cref="BridgeRequestException">格式不符合 <c>METHOD SP TARGET SP HTTP/1.x</c>。</exception>
    private static (string Method, string Target) ParseRequestLine(string line)
    {
        string[] parts = line.Split(' ');

        if (parts.Length != 3 || parts[0].Length == 0 || parts[1].Length == 0)
        {
            throw new BridgeRequestException(400, "请求行格式不正确。");
        }

        if (!parts[2].StartsWith("HTTP/1.", StringComparison.Ordinal))
        {
            throw new BridgeRequestException(400, "仅支持 HTTP/1.x 请求。");
        }

        return (parts[0], parts[1]);
    }

    /// <summary>解析请求头，同名字段保留首个值。</summary>
    /// <param name="lines">按 <c>\r\n</c> 拆分的请求文本，第 0 行为请求行。</param>
    /// <exception cref="BridgeRequestException">头部格式不正确。</exception>
    private static Dictionary<string, string> ParseHeaders(string[] lines)
    {
        Dictionary<string, string> headers = new(StringComparer.OrdinalIgnoreCase);

        for (int index = 1; index < lines.Length; index++)
        {
            string line = lines[index];
            if (line.Length == 0)
            {
                continue;
            }

            int colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0)
            {
                throw new BridgeRequestException(400, "请求头格式不正确。");
            }

            string name = line[..colon].Trim();
            if (name.Length == 0)
            {
                throw new BridgeRequestException(400, "请求头格式不正确。");
            }

            headers.TryAdd(name, line[(colon + 1)..].Trim());
        }

        return headers;
    }

    /// <summary>获取正文长度并校验上限；分块传输直接拒绝。</summary>
    /// <param name="headers">请求头。</param>
    /// <exception cref="BridgeRequestException">分块传输、长度非法或超出上限。</exception>
    private static int ReadContentLength(Dictionary<string, string> headers)
    {
        if (headers.TryGetValue("Transfer-Encoding", out string? encoding)
            && encoding.Length > 0
            && !string.Equals(encoding, "identity", StringComparison.OrdinalIgnoreCase))
        {
            throw new BridgeRequestException(411, "不支持分块传输，请提供 Content-Length。");
        }

        if (!headers.TryGetValue("Content-Length", out string? raw))
        {
            return 0;
        }

        if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out int length) || length < 0)
        {
            throw new BridgeRequestException(400, "Content-Length 不合法。");
        }

        if (length > MaxBodyBytes)
        {
            throw new BridgeRequestException(413, $"请求正文超出 {MaxBodyBytes / 1024} KiB 上限。");
        }

        return length;
    }

    /// <summary>按路径与方法分派；未知路径返回 404，方法不匹配返回 405。</summary>
    /// <param name="request">已解析的请求。</param>
    private BridgeResponse Route(BridgeRequest request)
    {
        bool isGet = string.Equals(request.Method, "GET", StringComparison.Ordinal);
        bool isPost = string.Equals(request.Method, "POST", StringComparison.Ordinal);

        return request.Path switch
        {
            HealthPath => isGet ? HandleHealth() : MethodNotAllowed("GET"),
            PairPagePath => isGet ? HandlePairPage(request.Query) : MethodNotAllowed("GET"),
            PairApiPath => isPost ? HandlePair(request.Body) : MethodNotAllowed("POST"),
            IngestPath => isPost ? HandleIngest(request) : MethodNotAllowed("POST"),
            PlanPath => isGet ? HandlePlan(request) : MethodNotAllowed("GET"),
            SettingsPath => isGet ? HandleSettings() : MethodNotAllowed("GET"),
            AccountsPath => isGet ? HandleAccounts(request) : MethodNotAllowed("GET"),
            _ => Error(404, "请求的接口不存在。"),
        };
    }

    /// <summary>健康检查：仅返回非敏感状态，不需要令牌。</summary>
    private BridgeResponse HandleHealth()
    {
        QuotaBridgeHealthResponse payload = new()
        {
            App = QuotaBridgeProtocol.AppId,
            Protocol = QuotaBridgeProtocol.Version,
            Paired = _auth.IsPaired,
        };

        return Json(200, payload, BridgeJsonContext.Default.QuotaBridgeHealthResponse);
    }

    /// <summary>配对引导页：将 query 中的配对码作为纯文本展示，脚本从同一地址读取。</summary>
    /// <param name="query">原始 query 串。</param>
    private BridgeResponse HandlePairPage(string query)
    {
        string? raw = QueryValue(query, "code");
        string code = (raw ?? string.Empty).Trim();

        if (code.Length > MaxPairingCodeDisplayLength)
        {
            code = code[..MaxPairingCodeDisplayLength];
        }

        bool hasCode = code.Length > 0;
        string html = QuotaBridgePairPage.Build(code, hasCode, hasCode && _auth.IsActivePairingCode(code));
        return new BridgeResponse(200, HtmlContentType, html, PageSecurityPolicy);
    }

    /// <summary>使用一次性配对码换取持久令牌。</summary>
    /// <param name="body">请求正文。</param>
    private BridgeResponse HandlePair(byte[] body)
    {
        QuotaBridgePairRequest? request;
        try
        {
            request = JsonSerializer.Deserialize(body, BridgeJsonContext.Default.QuotaBridgePairRequest);
        }
        catch (JsonException)
        {
            return Error(400, "请求正文不是合法的 JSON。");
        }

        if (request is null)
        {
            return Error(400, "请求正文为空。");
        }

        if (!_auth.TryExchangePairingCode(request.Code, out string token))
        {
            _log?.Write(_clock(), LogLevel.Warning, LogScope, "脚本配对失败：配对码无效或已过期。");
            return Error(401, "配对码无效或已过期，请在 Pawland 设置页重新生成。");
        }

        QuotaBridgePairResponse response = new()
        {
            Token = token,
            Port = BoundPort,
            AppVersion = _appVersion,
        };

        _log?.Write(
            _clock(),
            LogLevel.Information,
            LogScope,
            $"脚本配对成功：端口 {BoundPort}，应用版本 {_appVersion}。");

        // 配对发生在脚本侧，界面通过该事件将「未配对」刷新为「已配对」。
        RaisePaired();

        return Json(200, response, BridgeJsonContext.Default.QuotaBridgePairResponse);
    }

    /// <summary>触发 <see cref="Paired"/>；订阅方抛出异常时忽略，不影响配对结果。</summary>
    private void RaisePaired()
    {
        EventHandler? handler = Paired;
        if (handler is null)
        {
            return;
        }

        try
        {
            handler(this, EventArgs.Empty);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 订阅方（界面刷新）异常不应导致配对请求返回 500，令牌已生效。
        }
    }

    /// <summary>脚本设置壳页：静态中文 HTML，不含任何账号、额度、日志或令牌数据。</summary>
    private BridgeResponse HandleSettings()
        => new(
            200,
            HtmlContentType,
            QuotaBridgeSettingsPage.Build(BoundPort),
            PageSecurityPolicy,
            FrameOptions: "DENY");

    /// <summary>已接入账号只读清单，供脚本设置页列出卡片；需要令牌，不返回任何凭据。</summary>
    /// <param name="request">已解析的请求，用于读取 <c>X-Pawland-Token</c>。</param>
    /// <remarks>
    /// 仅列出已接入（已添加账号）的网页源，顺序与计划轮转一致；暂停更新的来源仍返回但标记
    /// <see cref="QuotaBridgeAccountItem.Enabled"/> 为 <see langword="false"/>，
    /// 使脚本将其显示为「已暂停」。OpenCode Go 使用 API Key 直连，不在此列。
    /// </remarks>
    private BridgeResponse HandleAccounts(BridgeRequest request)
    {
        if (!_auth.TryValidateToken(request.Header(QuotaBridgeProtocol.TokenHeaderName)))
        {
            _log?.Write(_clock(), LogLevel.Warning, LogScope, "账号清单请求被拒：配对令牌无效或已失效，脚本需要重新配对。");
            return Error(401, "配对令牌无效或已失效，请重新配对。");
        }

        // 脚本修改轮询间隔后通过此处上报：账号清单为只读端点，不触发计划检查的派发逻辑。
        if (RememberScriptPoll(request.Header(QuotaBridgeProtocol.PollSecondsHeaderName)))
        {
            RaisePlanChecked();
        }

        List<QuotaBridgeAccountItem> accounts = new(WebProviderKinds.Length);

        foreach (AiQuotaProviderKind kind in WebProviderKinds)
        {
            if (!_capsules.IsAttached(kind))
            {
                continue;
            }

            AiQuotaSnapshot? snapshot = _capsules.FindSnapshot(kind);
            string errorMessage = ResolveSnapshotError(snapshot);

            accounts.Add(new QuotaBridgeAccountItem
            {
                AccountId = QuotaBridgeProtocol.DefaultAccountId,
                Provider = QuotaBridgeProtocol.ProviderName(kind),
                DisplayName = QuotaBridgeProtocol.DisplayName(kind),
                Label = _capsules.GetAccountLabel(kind),
                Enabled = _capsules.IsEnabled(kind),
                LastSyncAt = ResolveSnapshotTime(snapshot),

                // 失败后保留的历史快照 Succeeded 仍为真：此处应表示最近一次同步是否成功，
                // 因此存在失败原因即按失败处理。
                Succeeded = snapshot is null ? null : snapshot.Succeeded && errorMessage.Length == 0,
                Summary = AiQuotaSettingsText.FormatWindowSummary(snapshot),
                ErrorMessage = errorMessage,
            });
        }

        QuotaBridgeAccountsResponse response = new()
        {
            Protocol = QuotaBridgeProtocol.Version,
            ServerTime = _clock(),
            UpdateIntervalMinutes = (int)_capsules.StaggeredInterval.TotalMinutes,
            Accounts = accounts,
        };

        return Json(200, response, BridgeJsonContext.Default.QuotaBridgeAccountsResponse);
    }

    /// <summary>获取快照的采集时刻；无快照或时刻缺失时返回 <see langword="null"/>。</summary>
    /// <param name="snapshot">来源快照，可以为 <see langword="null"/>。</param>
    private static DateTimeOffset? ResolveSnapshotTime(AiQuotaSnapshot? snapshot)
        => snapshot is null || snapshot.FetchedAt == default ? null : snapshot.FetchedAt;

    /// <summary>获取快照的中文失败原因：仅失败或回退为缓存时返回，正常数据返回空串。</summary>
    /// <param name="snapshot">来源快照，可以为 <see langword="null"/>。</param>
    /// <remarks>
    /// 失败后保留历史窗口时，快照的 <see cref="AiQuotaSnapshot.Succeeded"/> 仍为真，失败原因保存在
    /// <see cref="AiQuotaSnapshot.ErrorMessage"/>；因此需一并检查过期状态，避免将失效账号显示为正常。
    /// </remarks>
    private static string ResolveSnapshotError(AiQuotaSnapshot? snapshot)
        => snapshot is not null && (!snapshot.Succeeded || snapshot.IsStale)
            ? snapshot.ErrorMessage ?? string.Empty
            : string.Empty;

    /// <summary>校验令牌，按「更新间隔」的错峰门控决定本轮需刷新的来源。</summary>
    /// <param name="request">已解析的请求，用于读取 <c>X-Pawland-Token</c> 与轮询间隔上报头。</param>
    /// <remarks>
    /// <para>响应包含「至多一条常规任务 + 手动任务若干条」。常规任务的节奏由「模型用量」里的更新间隔
    /// （<see cref="AiQuotaCapsuleService.StaggeredInterval"/>，默认 2 分钟）决定：距上次常规派发未满该间隔时
    /// 本轮不派发常规任务，到期后在已启用且已过冷却期的来源中按轮转位选一条，排序依据为
    /// 「上次同步 / 上次派发」中的较晚者从早到晚（未记录者最先），派发即让位。</para>
    /// <para>手动任务源自用户在设置页点击「立即刷新」，按入队顺序追加在常规任务之后，不受上述门控限制，
    /// 同一来源不重复派发；脚本按序完成这批任务。响应不含凭据与额度数据，未启用来源与
    /// OpenCode Go 均不出现。</para>
    /// </remarks>
    private BridgeResponse HandlePlan(BridgeRequest request)
    {
        if (!_auth.TryValidateToken(request.Header(QuotaBridgeProtocol.TokenHeaderName)))
        {
            _log?.Write(_clock(), LogLevel.Warning, LogScope, "计划请求被拒：配对令牌无效或已失效，脚本需要重新配对。");
            return Error(401, "配对令牌无效或已失效，请重新配对。");
        }

        DateTimeOffset now = _clock();
        RememberScriptPoll(request.Header(QuotaBridgeProtocol.PollSecondsHeaderName));

        // 计划检查时刻是「立即刷新」排队倒计时的锚点，须在本轮队列实际下发后再记录（见下方）。
        TimeSpan updateInterval = _capsules.StaggeredInterval;
        int refreshIntervalSeconds = Math.Max(1, (int)updateInterval.TotalSeconds);

        long lastRegularTicks = Interlocked.Read(ref _lastRegularDispatchedTicks);
        bool regularAllowed = lastRegularTicks == 0 || now.UtcTicks - lastRegularTicks >= updateInterval.Ticks;

        QuotaBridgePlanTask? regular = null;
        AiQuotaProviderKind regularKind = default;
        DateTimeOffset regularRank = DateTimeOffset.MinValue;
        bool regularServed = false;
        int enabledCount = 0;
        int dueCount = 0;

        // 常规任务：仅在门控开放且来源已过冷却期时选取。手动队列不参与此处优先级，仅追加在常规任务之后。
        foreach (AiQuotaProviderKind kind in WebProviderKinds)
        {
            if (!_capsules.IsEnabled(kind))
            {
                continue;
            }

            enabledCount++;

            SyncStamp? stamp = _syncStamps.TryGetValue(kind, out SyncStamp? recorded) ? recorded : null;
            DateTimeOffset? lastSyncAt = ResolveLastSyncAt(kind, stamp);

            if (lastSyncAt is DateTimeOffset synced && now < synced.Add(updateInterval))
            {
                continue;
            }

            dueCount++;

            if (!regularAllowed)
            {
                continue;
            }

            DateTimeOffset rank = QueueRank(kind, lastSyncAt);
            bool served = _lastDispatchedAt.ContainsKey(kind);

            if (regular is not null
                && (rank > regularRank || (rank == regularRank && (served || !regularServed))))
            {
                continue;
            }

            regular = BuildPlanTask(kind, stamp, lastSyncAt, refreshIntervalSeconds, now, manual: false);
            regularKind = kind;
            regularRank = rank;
            regularServed = served;
        }

        List<QuotaBridgePlanTask> tasks = new(1 + WebProviderKinds.Length);
        bool regularLostRace = false;

        if (regular is not null)
        {
            if (TryClaimRegularSlot(lastRegularTicks, now, updateInterval))
            {
                // 派发即记账：无论脚本是否回传，都不影响下一轮轮转其他来源，也不影响下次门控计算。
                tasks.Add(regular);
                _lastDispatchedAt[regularKind] = now;
            }
            else
            {
                // 并发请求抢先派发常规任务：本轮让位，避免同一间隔内派发多条任务。
                regular = null;
                regularLostRace = true;
            }
        }

        // 手动任务按入队顺序追加在常规任务之后。常规任务已覆盖同一来源时不再重复派发，但仍消费标记。
        int manualCount = 0;
        foreach (AiQuotaProviderKind kind in PendingManualKinds())
        {
            _manualQueue.TryRemove(kind, out _);
            _manualDispatchedAt.TryRemove(kind, out _);

            if (!_capsules.IsEnabled(kind))
            {
                continue;
            }

            // 常规任务已覆盖时不再重复下发，仍视作本轮已响应，界面继续等待结果。
            if (regular is not null && kind == regularKind)
            {
                _manualDispatchedAt[kind] = now;
                continue;
            }

            SyncStamp? stamp = _syncStamps.TryGetValue(kind, out SyncStamp? recorded) ? recorded : null;
            DateTimeOffset? lastSyncAt = ResolveLastSyncAt(kind, stamp);

            tasks.Add(BuildPlanTask(kind, stamp, lastSyncAt, refreshIntervalSeconds, now, manual: true));
            _lastDispatchedAt[kind] = now;
            _manualDispatchedAt[kind] = now;
            manualCount++;
        }

        // 计划检查时刻与事件放在任务组装与手动队列消费之后，确保订阅方读取到下发后的最新排队状态。
        RecordPlanCheck(now);
        RaisePlanChecked();

        QuotaBridgePlanResponse response = new()
        {
            Protocol = QuotaBridgeProtocol.Version,
            PollIntervalSeconds = _state.ScriptPollIntervalSeconds ?? QuotaBridgeProtocol.DefaultPollIntervalSeconds,
            ServerTime = now,
            Tasks = tasks,
        };

        // 每分钟记录一行 Debug 日志，便于排查脚本轮询状态与派发结果。
        string detail = regular is not null
            ? manualCount == 0
                ? $"{regular.Provider}（常规）"
                : $"{regular.Provider}（常规）+ 手动 {manualCount} 条"
            : manualCount == 0
                ? regularLostRace
                    ? "常规任务已被并发请求派发"
                    : regularAllowed
                        ? "无可下发来源"
                        : "常规门控未到期"
                : $"仅手动 {manualCount} 条";

        _log?.Write(
            now,
            LogLevel.Debug,
            LogScope,
            $"计划下发：{detail}（已启用 {enabledCount} 个，到期 {dueCount} 个）。");

        return Json(200, response, BridgeJsonContext.Default.QuotaBridgePlanResponse);
    }

    /// <summary>记录脚本上报的轮询间隔；非法或非正整数值忽略并保留上次有效值。</summary>
    /// <param name="raw">请求头 <c>X-Pawland-Poll-Seconds</c> 的原文。</param>
    /// <returns>间隔发生变化时为 <see langword="true"/>，调用方据此通知界面刷新。</returns>
    private bool RememberScriptPoll(string? raw)
    {
        if (!QuotaBridgeProtocol.TryParsePollIntervalSeconds(raw, out int seconds))
        {
            return false;
        }

        lock (_stateGate)
        {
            if (_state.ScriptPollIntervalSeconds == seconds)
            {
                return false;
            }

            _state = _state with { ScriptPollIntervalSeconds = seconds };
            return true;
        }
    }

    /// <summary>记录本次计划检查时刻。</summary>
    /// <param name="now">本次请求的处理时刻。</param>
    private void RecordPlanCheck(DateTimeOffset now)
    {
        lock (_stateGate)
        {
            _state = _state with { LastPlanCheckAt = now };
        }
    }

    /// <summary>
    /// 记录一次被接受的摄入：同步时刻、脚本版本与来源，并同步更新脚本上报的轮询间隔。
    /// </summary>
    /// <param name="pollSecondsRaw">请求头 <c>X-Pawland-Poll-Seconds</c> 的原文。</param>
    /// <param name="now">本次摄入时刻。</param>
    /// <param name="scriptVersion">脚本上报的版本，可为 <see langword="null"/>。</param>
    /// <param name="provider">本次生效的来源。</param>
    /// <remarks>计划检查时刻与轮询间隔共同参与同一份运行态的原子迁移，避免互相覆盖。</remarks>
    private void RecordIngest(
        string? pollSecondsRaw,
        DateTimeOffset now,
        string? scriptVersion,
        AiQuotaProviderKind provider)
    {
        bool hasPoll = QuotaBridgeProtocol.TryParsePollIntervalSeconds(pollSecondsRaw, out int pollSeconds);

        lock (_stateGate)
        {
            QuotaBridgeRuntimeState state = _state;

            if (hasPoll && state.ScriptPollIntervalSeconds != pollSeconds)
            {
                state = state with { ScriptPollIntervalSeconds = pollSeconds };
            }

            _state = state with
            {
                LastSyncAt = now,
                LastScriptVersion = scriptVersion,
                LastSyncedProvider = provider,
            };
        }
    }

    /// <summary>使用 CAS 抢占本轮「常规任务」的名额，成功抢占后才允许派发。</summary>
    /// <param name="observedTicks">判定门控时读到的上一次常规派发时刻，<c>0</c> 表示尚未派发。</param>
    /// <param name="now">本轮时刻。</param>
    /// <param name="interval">两次常规派发之间至少间隔的时长。</param>
    /// <returns>
    /// 抢占成功时为 <see langword="true"/>；期间已被其他请求派发（或仍不足间隔）时为
    /// <see langword="false"/>，本轮不再派发常规任务。
    /// </returns>
    /// <remarks>
    /// 判定与提交之间跨越候选遍历，多标签页并发轮询时可能同时读到「门控开放」；
    /// 仅先读后写会导致并发请求各自派发一个来源，破坏更新间隔限制。
    /// </remarks>
    private bool TryClaimRegularSlot(long observedTicks, DateTimeOffset now, TimeSpan interval)
    {
        long claimed = now.UtcTicks;

        if (observedTicks != 0 && claimed - observedTicks < interval.Ticks)
        {
            return false;
        }

        return Interlocked.CompareExchange(ref _lastRegularDispatchedTicks, claimed, observedTicks) == observedTicks;
    }

    /// <summary>触发 <see cref="PlanChecked"/>；订阅方抛出异常时忽略，不影响计划响应。</summary>
    private void RaisePlanChecked()
    {
        EventHandler? handler = PlanChecked;
        if (handler is null)
        {
            return;
        }

        try
        {
            handler(this, EventArgs.Empty);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 订阅方（界面刷新）异常不应导致计划请求返回 500。
        }
    }

    /// <summary>按入队顺序返回仍排在手动队列中的来源；同一时刻入队时按来源固定顺序排列。</summary>
    private AiQuotaProviderKind[] PendingManualKinds()
        => [.. _manualQueue
            .OrderBy(pair => pair.Value)
            .ThenBy(pair => Array.IndexOf(WebProviderKinds, pair.Key))
            .Select(pair => pair.Key)];

    /// <summary>构造一条计划任务；手动任务与常规任务的唯一差异在于 <see cref="QuotaBridgePlanTask.Manual"/>。</summary>
    private static QuotaBridgePlanTask BuildPlanTask(
        AiQuotaProviderKind kind,
        SyncStamp? stamp,
        DateTimeOffset? lastSyncAt,
        int refreshIntervalSeconds,
        DateTimeOffset now,
        bool manual) => new()
        {
            AccountId = stamp?.AccountId ?? QuotaBridgeProtocol.DefaultAccountId,
            Provider = QuotaBridgeProtocol.ProviderName(kind),
            RefreshIntervalSeconds = refreshIntervalSeconds,
            LastSyncAt = lastSyncAt,
            NextRefreshAt = lastSyncAt is DateTimeOffset last ? last.AddSeconds(refreshIntervalSeconds) : now,
            Due = true,
            Manual = manual,
        };

    /// <summary>队列排序键：上次同步与上次派发中的较晚者；均无记录时按最久远处理。</summary>
    /// <param name="kind">来源。</param>
    /// <param name="lastSyncAt">上次同步时刻，可能为 <see langword="null"/>。</param>
    private DateTimeOffset QueueRank(AiQuotaProviderKind kind, DateTimeOffset? lastSyncAt)
    {
        DateTimeOffset rank = lastSyncAt ?? DateTimeOffset.MinValue;

        if (_lastDispatchedAt.TryGetValue(kind, out DateTimeOffset dispatched) && dispatched > rank)
        {
            rank = dispatched;
        }

        return rank;
    }

    /// <summary>获取某来源最近一次同步时刻：优先桥接摄入记录，其次胶囊中上次成功的采集时刻。</summary>
    /// <param name="kind">来源。</param>
    /// <param name="stamp">桥接摄入记录，可能为 <see langword="null"/>。</param>
    /// <remarks>
    /// 网页源通过篡改猴脚本经本地回环桥接同步，胶囊中的成功快照即源自摄入；此处取两者较晚者，
    /// 以兼容磁盘缓存预填及其他采集通道。失败快照不计入同步时间，避免 401 来源长期处于「未到期」状态；
    /// 重启后恢复的旧快照带有 <see cref="AiQuotaSnapshot.IsStale"/>，也不应阻碍脚本首轮刷新。
    /// </remarks>
    private DateTimeOffset? ResolveLastSyncAt(AiQuotaProviderKind kind, SyncStamp? stamp)
    {
        DateTimeOffset? ingested = stamp?.At;
        AiQuotaSnapshot? snapshot = _capsules.FindSnapshot(kind);
        DateTimeOffset? applied = snapshot is { Succeeded: true, IsStale: false } ? snapshot.FetchedAt : null;

        return (ingested, applied) switch
        {
            (DateTimeOffset left, DateTimeOffset right) => left > right ? left : right,
            (DateTimeOffset left, null) => left,
            (null, DateTimeOffset right) => right,
            _ => null,
        };
    }

    /// <summary>校验令牌、解析请求并摄入快照。</summary>
    /// <param name="request">已解析的请求。</param>
    private BridgeResponse HandleIngest(BridgeRequest request)
    {
        if (!_auth.TryValidateToken(request.Header(QuotaBridgeProtocol.TokenHeaderName)))
        {
            _log?.Write(_clock(), LogLevel.Warning, LogScope, "摄入请求被拒：配对令牌无效或已失效，脚本需要重新配对。");
            return Error(401, "配对令牌无效或已失效，请重新配对。");
        }

        QuotaBridgeIngestRequest? ingest;
        try
        {
            ingest = JsonSerializer.Deserialize(request.Body, BridgeJsonContext.Default.QuotaBridgeIngestRequest);
        }
        catch (JsonException)
        {
            return Error(400, "请求正文不是合法的 JSON。");
        }

        if (ingest is null)
        {
            return Error(400, "请求正文为空。");
        }

        DateTimeOffset now = _clock();
        string? scriptVersion = SanitizeScriptVersion(ingest.ScriptVersion);
        UserscriptQuotaIngestResult result = _ingestor.Dispatch(ingest, now);

        if (!result.Accepted || result.Snapshot is null)
        {
            _log?.Write(
                now,
                LogLevel.Warning,
                LogScope,
                $"摄入未接受：{result.Provider}，脚本 {scriptVersion ?? "未知"}，原因：{result.Message ?? "未说明"}。");

            return Json(
                400,
                new QuotaBridgeIngestResponse
                {
                    Accepted = false,
                    Provider = result.Provider,
                    Succeeded = false,
                    Message = result.Message ?? string.Empty,
                },
                BridgeJsonContext.Default.QuotaBridgeIngestResponse);
        }

        AiQuotaSnapshot snapshot = result.Snapshot;
        AiQuotaIngestResult applied = _capsules.IngestSnapshot(snapshot);

        if (!applied.Applied)
        {
            _log?.Write(
                now,
                LogLevel.Warning,
                LogScope,
                $"摄入未生效：{result.Provider}，脚本 {scriptVersion ?? "未知"}，原因：{applied.Message ?? result.Message ?? "未说明"}。");

            return Json(
                200,
                new QuotaBridgeIngestResponse
                {
                    Accepted = true,
                    Provider = result.Provider,
                    Succeeded = false,
                    Message = applied.Message ?? result.Message ?? string.Empty,
                },
                BridgeJsonContext.Default.QuotaBridgeIngestResponse);
        }

        // 计划侧记账：仅记录真正生效的摄入（含生效的失败快照）。
        // 未生效（来源已关闭）的请求若记账，重新启用后将被误判为「未到期」；
        // 失败快照同样记账并清除强制刷新标记，避免 401 来源高频重试。
        RecordSync(result.Provider, ingest.AccountId, now);

        // 计划检查时刻与轮询间隔共同迁移，确保摄入响应头不会覆盖计划侧状态。
        RecordIngest(
            request.Header(QuotaBridgeProtocol.PollSecondsHeaderName),
            now,
            scriptVersion,
            applied.Snapshot.Provider);

        // 在同一条日志中记录 HTTP 状态码与解析层给出的中文原因，便于排查问题。
        _log?.Write(
            now,
            result.Succeeded ? LogLevel.Information : LogLevel.Warning,
            LogScope,
            string.Concat(
                "摄入完成：",
                result.Provider,
                "，状态码 ",
                ingest.StatusCode?.ToString(CultureInfo.InvariantCulture) ?? "未提供",
                "，窗口 ",
                applied.Snapshot.Windows.Count.ToString(CultureInfo.InvariantCulture),
                " 个，脚本 ",
                scriptVersion ?? "未知",
                result.Succeeded ? "。" : string.Concat("，原因：", result.Message ?? "未说明", "。")));

        // 对外派发合并后的生效快照：失败时保留历史窗口与 IsStale，与胶囊服务事件保持一致。
        RaiseSnapshotIngested(applied.Snapshot, _state);

        return Json(
            200,
            new QuotaBridgeIngestResponse
            {
                Accepted = true,
                Provider = result.Provider,
                Succeeded = result.Succeeded,
                Message = result.Message ?? string.Empty,
            },
            BridgeJsonContext.Default.QuotaBridgeIngestResponse);
    }

    /// <summary>触发摄入事件；订阅方抛出异常时忽略，不影响返回给脚本的结果。</summary>
    /// <param name="snapshot">本次生效后的快照。</param>
    /// <param name="state">更新后的运行态。</param>
    private void RaiseSnapshotIngested(AiQuotaSnapshot snapshot, QuotaBridgeRuntimeState state)
    {
        EventHandler<QuotaBridgeSnapshotEventArgs>? handler = SnapshotIngested;
        if (handler is null)
        {
            return;
        }

        try
        {
            handler(this, new QuotaBridgeSnapshotEventArgs(snapshot, state));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log?.Write(_clock(), LogLevel.Warning, LogScope, $"快照摄入事件处理失败：{ex.GetType().Name}。");
        }
    }

    /// <summary>记录一次被接受的同步，并清除该来源的强制到期标记。</summary>
    /// <param name="providerName">协议中的来源名；未知或非网页源直接忽略。</param>
    /// <param name="accountId">请求提交的账号标识，缺省归并至 <see cref="QuotaBridgeProtocol.DefaultAccountId"/>。</param>
    /// <param name="now">本次摄入的服务端时刻。</param>
    private void RecordSync(string providerName, string? accountId, DateTimeOffset now)
    {
        if (!QuotaBridgeProtocol.TryParseProvider(providerName, out AiQuotaProviderKind kind) || !IsWebProvider(kind))
        {
            return;
        }

        _syncStamps[kind] = new SyncStamp(now, NormalizeAccountId(accountId));
        _manualQueue.TryRemove(kind, out _);
        _manualDispatchedAt.TryRemove(kind, out _);
    }

    /// <summary>判断来源是否属于参与脚本同步的网页源。</summary>
    /// <param name="kind">来源。</param>
    private static bool IsWebProvider(AiQuotaProviderKind kind) => Array.IndexOf(WebProviderKinds, kind) >= 0;

    /// <summary>规范化账号标识：空白回落至默认值，超长截断以控制计划响应体体积。</summary>
    /// <param name="accountId">请求中的账号标识，可以为 <see langword="null"/>。</param>
    private static string NormalizeAccountId(string? accountId)
    {
        string trimmed = accountId?.Trim() ?? string.Empty;

        if (trimmed.Length == 0)
        {
            return QuotaBridgeProtocol.DefaultAccountId;
        }

        return trimmed.Length > MaxAccountIdLength ? trimmed[..MaxAccountIdLength] : trimmed;
    }

    /// <summary>清理脚本版本字符串：去除控制字符并截断，避免异常字符进入状态展示。</summary>
    /// <param name="value">请求提交的版本字符串。</param>
    /// <returns>可展示的版本字符串；为空时返回 <see langword="null"/>。</returns>
    private static string? SanitizeScriptVersion(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        StringBuilder builder = new(MaxScriptVersionLength);
        foreach (char character in value.Trim())
        {
            if (builder.Length >= MaxScriptVersionLength)
            {
                break;
            }

            if (!char.IsControl(character))
            {
                builder.Append(character);
            }
        }

        return builder.Length == 0 ? null : builder.ToString();
    }

    /// <summary>从 query 里取一个参数的解码值。</summary>
    /// <param name="query">原始 query 串。</param>
    /// <param name="name">参数名，区分大小写。</param>
    /// <returns>解码后的值；没有该参数或无法解码时为 <see langword="null"/>。</returns>
    private static string? QueryValue(string query, string name)
    {
        if (query.Length == 0)
        {
            return null;
        }

        foreach (string pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int separator = pair.IndexOf('=', StringComparison.Ordinal);
            string key = separator < 0 ? pair : pair[..separator];

            if (!string.Equals(key, name, StringComparison.Ordinal))
            {
                continue;
            }

            string raw = separator < 0 ? string.Empty : pair[(separator + 1)..];

            try
            {
                return Uri.UnescapeDataString(raw.Replace('+', ' '));
            }
            catch (UriFormatException)
            {
                return null;
            }
        }

        return null;
    }

    /// <summary>写出一个响应并结束本次连接。</summary>
    /// <param name="stream">连接的数据流。</param>
    /// <param name="response">响应内容。</param>
    /// <param name="token">带超时的取消令牌。</param>
    private static async Task WriteResponseAsync(NetworkStream stream, BridgeResponse response, CancellationToken token)
    {
        byte[] body = Encoding.UTF8.GetBytes(response.Body);

        StringBuilder head = new(256);
        head.Append("HTTP/1.1 ")
            .Append(response.StatusCode.ToString(CultureInfo.InvariantCulture))
            .Append(' ')
            .Append(StatusText(response.StatusCode))
            .Append("\r\n");
        head.Append("Content-Type: ").Append(response.ContentType).Append("\r\n");
        head.Append("Content-Length: ").Append(body.Length.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
        head.Append("Cache-Control: no-store\r\n");
        head.Append("X-Content-Type-Options: nosniff\r\n");
        head.Append("Referrer-Policy: no-referrer\r\n");

        if (response.ContentSecurityPolicy is string policy)
        {
            head.Append("Content-Security-Policy: ").Append(policy).Append("\r\n");
        }

        if (response.FrameOptions is string frameOptions)
        {
            head.Append("X-Frame-Options: ").Append(frameOptions).Append("\r\n");
        }

        if (response.Allow is string allow)
        {
            head.Append("Allow: ").Append(allow).Append("\r\n");
        }

        head.Append("Connection: close\r\n\r\n");

        byte[] headBytes = Encoding.ASCII.GetBytes(head.ToString());
        await stream.WriteAsync(headBytes, token).ConfigureAwait(false);

        if (body.Length > 0)
        {
            await stream.WriteAsync(body, token).ConfigureAwait(false);
        }

        await stream.FlushAsync(token).ConfigureAwait(false);
    }

    /// <summary>HTTP 状态码对应的原因短语。</summary>
    /// <param name="status">状态码。</param>
    private static string StatusText(int status) => status switch
    {
        200 => "OK",
        400 => "Bad Request",
        401 => "Unauthorized",
        404 => "Not Found",
        405 => "Method Not Allowed",
        411 => "Length Required",
        413 => "Payload Too Large",
        500 => "Internal Server Error",
        503 => "Service Unavailable",
        _ => "Unknown",
    };

    /// <summary>构造 JSON 响应，序列化使用源生成元数据。</summary>
    /// <typeparam name="TPayload">响应模型类型。</typeparam>
    /// <param name="status">状态码。</param>
    /// <param name="payload">响应模型。</param>
    /// <param name="typeInfo">该模型的源生成元数据。</param>
    private static BridgeResponse Json<TPayload>(
        int status,
        TPayload payload,
        JsonTypeInfo<TPayload> typeInfo)
        => new(status, JsonContentType, JsonSerializer.Serialize(payload, typeInfo));

    /// <summary>构造错误响应。</summary>
    /// <param name="status">状态码。</param>
    /// <param name="message">中文错误说明。</param>
    private static BridgeResponse Error(int status, string message)
        => Json(
            status,
            new QuotaBridgeErrorResponse { Error = message },
            BridgeJsonContext.Default.QuotaBridgeErrorResponse);

    /// <summary>构造 405 响应，并给出该路径允许的方法。</summary>
    /// <param name="allow">允许的方法。</param>
    private static BridgeResponse MethodNotAllowed(string allow)
        => new(
            405,
            JsonContentType,
            JsonSerializer.Serialize(
                new QuotaBridgeErrorResponse { Error = $"该接口只接受 {allow} 请求。" },
                BridgeJsonContext.Default.QuotaBridgeErrorResponse),
            null,
            allow);

    /// <summary>某个来源最近一次被接受的同步记录。</summary>
    /// <param name="At">同步时刻。</param>
    /// <param name="AccountId">同步时脚本提交的账号标识，计划原样回填。</param>
    private sealed record SyncStamp(DateTimeOffset At, string AccountId);

    /// <summary>一次可回传的 HTTP 响应。</summary>
    /// <param name="StatusCode">状态码。</param>
    /// <param name="ContentType">内容类型。</param>
    /// <param name="Body">响应正文。</param>
    /// <param name="ContentSecurityPolicy">需要附加的 CSP 头。</param>
    /// <param name="Allow">405 时允许的方法。</param>
    /// <param name="FrameOptions">需要附加的 <c>X-Frame-Options</c> 头，仅设置壳页使用。</param>
    private sealed record BridgeResponse(
        int StatusCode,
        string ContentType,
        string Body,
        string? ContentSecurityPolicy = null,
        string? Allow = null,
        string? FrameOptions = null);

    /// <summary>已解析的请求。</summary>
    /// <param name="Method">HTTP 方法。</param>
    /// <param name="Path">去掉 query 的路径。</param>
    /// <param name="Query">原始 query 串。</param>
    /// <param name="Headers">请求头，键忽略大小写。</param>
    /// <param name="Body">请求正文。</param>
    private sealed record BridgeRequest(
        string Method,
        string Path,
        string Query,
        Dictionary<string, string> Headers,
        byte[] Body)
    {
        /// <summary>取一个请求头的值。</summary>
        /// <param name="name">头名。</param>
        /// <returns>头值；不存在时为 <see langword="null"/>。</returns>
        public string? Header(string name) => Headers.TryGetValue(name, out string? value) ? value : null;
    }

    /// <summary>请求层面的可返回错误：附带状态码与中文说明。</summary>
    private sealed class BridgeRequestException : Exception
    {
        /// <summary>初始化可返回给客户端的请求异常。</summary>
        /// <param name="statusCode">要返回的 HTTP 状态码。</param>
        /// <param name="message">中文说明。</param>
        public BridgeRequestException(int statusCode, string message)
            : base(message)
        {
            StatusCode = statusCode;
        }

        /// <summary>要返回的 HTTP 状态码。</summary>
        public int StatusCode { get; }
    }
}
