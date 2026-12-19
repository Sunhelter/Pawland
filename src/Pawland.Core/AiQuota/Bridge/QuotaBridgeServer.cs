using System.Collections.Concurrent;
using System.Diagnostics;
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
/// 本地回环桥接 HTTP 服务
/// </summary>
public sealed class QuotaBridgeServer : IAsyncDisposable, IDisposable
{
    public const int MaxHeaderBytes = 16 * 1024;

    public const int MaxBodyBytes = 256 * 1024;

    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);

    public const int MaxConcurrentConnections = 4;

    public const string HealthPath = "/v1/bridge/health";

    public const string PairPagePath = "/pair";

    public const string PairApiPath = "/v1/bridge/pair";

    public const string IngestPath = "/v1/bridge/ingest";

    public const string PlanPath = "/v1/bridge/plan";

    public const string SettingsPath = "/settings";

    public const string AccountsPath = "/v1/bridge/accounts";

    private static readonly AiQuotaProviderKind[] WebProviderKinds =
    [
        AiQuotaProviderKind.GeminiWeb,
        AiQuotaProviderKind.AntigravityWeb,
        AiQuotaProviderKind.StitchWeb,
        AiQuotaProviderKind.GoogleFlowWeb,
        AiQuotaProviderKind.AiStudioBillingWeb,
        AiQuotaProviderKind.WorkBuddy,
        AiQuotaProviderKind.DeepSeekWeb,
    ];

    private const string LogScope = "quota/bridge";

    private const string JsonContentType = "application/json; charset=utf-8";

    private const string HtmlContentType = "text/html; charset=utf-8";

    private const string PageSecurityPolicy =
        "default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";

    private const string SettingsPageSecurityPolicy =
        "default-src 'none'; style-src 'unsafe-inline'; img-src https://*.googleusercontent.com https://*.ggpht.com; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";

    private const int MaxPairingCodeDisplayLength = 128;

    private const int MaxScriptVersionLength = 32;

    private const int MaxRequestLineLength = 2048;

    private static readonly TimeSpan ManualDispatchLease = TimeSpan.FromMinutes(3);

    private readonly QuotaBridgeAuth _auth;
    private readonly UserscriptQuotaIngestor _ingestor;
    private readonly AiQuotaCapsuleService _capsules;
    private readonly int _port;
    private readonly Log? _log;
    private readonly string _appVersion;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Func<IReadOnlyList<QuotaAccountConfig>, QuotaBridgeAccountsSyncSummary> _syncBridgeAccounts;

    private readonly Lock _lifecycleGate = new();
    private readonly SemaphoreSlim _slots = new(MaxConcurrentConnections, MaxConcurrentConnections);
    private readonly ConcurrentDictionary<Task, byte> _connections = new();

    private readonly ConcurrentDictionary<QuotaEntryKey, DateTimeOffset> _syncStamps = new();

    // 「立即刷新」排队的手动条目与入队时刻；派发时消费，正常摄入时同样清除。
    private readonly ConcurrentDictionary<QuotaEntryKey, DateTimeOffset> _manualQueue = new();

    // 已派发、客户端尚未回传结果的时刻，仅用于界面判断等待状态。
    private readonly ConcurrentDictionary<QuotaEntryKey, DateTimeOffset> _manualDispatchedAt = new();

    // 队列轮转位：排序键取「上次同步」与「上次派发」中的较晚者。客户端未回传时派发即让位，队列才能继续轮转。
    private readonly ConcurrentDictionary<QuotaEntryKey, DateTimeOffset> _lastDispatchedAt = new();

    // 全局最近一次常规任务派发时刻（UtcTicks，0 表示尚未派发）：常规任务之间至少间隔一个更新周期，
    // 否则客户端高频轮询都会额外派发站点刷新；手动队列不受此门控。
    private long _lastRegularDispatchedTicks;

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;
    private string? _failureReason;
    private int _boundPort;
    private bool _disposed;
    private volatile QuotaBridgeRuntimeState _state = QuotaBridgeRuntimeState.Empty;

    // 运行态的读-改-写锁：连接任务并发更新同一份状态，仅靠 volatile 无法避免读旧写回导致的字段丢失。
    private readonly Lock _stateGate = new();

    public QuotaBridgeServer(
        QuotaBridgeAuth auth,
        UserscriptQuotaIngestor ingestor,
        AiQuotaCapsuleService capsules,
        int? port = null,
        Log? log = null,
        string? appVersion = null,
        Func<DateTimeOffset>? clock = null,
        Func<IReadOnlyList<QuotaAccountConfig>, QuotaBridgeAccountsSyncSummary>? syncBridgeAccounts = null)
    {
        ArgumentNullException.ThrowIfNull(auth);
        ArgumentNullException.ThrowIfNull(ingestor);
        ArgumentNullException.ThrowIfNull(capsules);

        int resolvedPort = port ?? AiQuotaSettings.DefaultBridgePort;

        if (resolvedPort != 0 && resolvedPort is < AiQuotaSettings.MinBridgePort or > AiQuotaSettings.MaxBridgePort)
        {
            throw new ArgumentOutOfRangeException(
                nameof(port),
                resolvedPort,
                $"桥接端口只能是 0（由系统分配）或 {AiQuotaSettings.MinBridgePort} 到 {AiQuotaSettings.MaxBridgePort} 之间的整数。");
        }

        _auth = auth;
        _ingestor = ingestor;
        _capsules = capsules;
        _port = resolvedPort;
        _log = log;
        _appVersion = string.IsNullOrWhiteSpace(appVersion) ? DefaultAppVersion() : appVersion.Trim();
        _clock = clock ?? (() => DateTimeOffset.Now);
        _syncBridgeAccounts = syncBridgeAccounts ?? capsules.SyncBridgeAccounts;
    }

    public event EventHandler<QuotaBridgeSnapshotEventArgs>? SnapshotIngested;

    public event EventHandler? Paired;

    public event EventHandler? PlanChecked;

    public event EventHandler? AccountsSynced;

    public bool IsRunning => Volatile.Read(ref _listener) is not null;

    public int BoundPort => Volatile.Read(ref _boundPort);

    public string? FailureReason => Volatile.Read(ref _failureReason);

    public DateTimeOffset? LastSyncAt => _state.LastSyncAt;

    public string? LastScriptVersion => _state.LastScriptVersion;

    public AiQuotaProviderKind? LastSyncedProvider => _state.LastSyncedProvider;

    public DateTimeOffset? LastPlanCheckAt => _state.LastPlanCheckAt;

    public int? ScriptPollIntervalSeconds => _state.ScriptPollIntervalSeconds;

    public string? ClientKind => _state.ClientKind;

    public QuotaBridgeRuntimeState SyncState => _state;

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
    /// 将单个网页条目加入手动刷新队列
    /// </summary>
    public void RequestRefresh(QuotaEntryKey entry)
    {
        if (!Enum.IsDefined(entry.Provider) || !IsWebProvider(entry.Provider))
        {
            return;
        }

        QuotaEntryKey normalized = QuotaEntryKey.Create(entry.AccountId, entry.Provider);
        DateTimeOffset now = _clock();
        _manualQueue[normalized] = now;

        if (_log?.IsEnabled(LogLevel.Debug) == true)
        {
            _log.Write(
                now,
                LogLevel.Debug,
                LogScope,
                $"手动刷新入队：{normalized.Provider}:{normalized.AccountId}（当前队列 {_manualQueue.Count} 项）。");
        }
    }

    /// <summary>
    /// 将指定账号下全部已启用网页条目加入手动刷新队列
    /// </summary>
    public void RequestRefreshAccount(string accountId)
    {
        if (string.IsNullOrWhiteSpace(accountId))
        {
            return;
        }

        string normalized = QuotaEntryKey.NormalizeAccountId(accountId);
        DateTimeOffset now = _clock();
        int queuedCount = 0;

        foreach (QuotaEntryKey entry in _capsules.GetOrderedWebEntries(enabledOnly: true))
        {
            if (string.Equals(entry.AccountId, normalized, StringComparison.Ordinal))
            {
                _manualQueue[entry] = now;
                queuedCount++;
            }
        }

        if (_log?.IsEnabled(LogLevel.Debug) == true)
        {
            _log.Write(
                now,
                LogLevel.Debug,
                LogScope,
                $"手动刷新入队（账号 {normalized}）：加入 {queuedCount} 项（当前队列 {_manualQueue.Count} 项）。");
        }
    }

    public void RequestRefresh(AiQuotaProviderKind? kind = null)
    {
        if (kind is AiQuotaProviderKind single)
        {
            RequestRefresh(QuotaEntryKey.Create(QuotaBridgeProtocol.DefaultAccountId, single));
            return;
        }

        DateTimeOffset now = _clock();
        int queuedCount = 0;

        foreach (QuotaEntryKey entry in _capsules.GetOrderedWebEntries(enabledOnly: true))
        {
            _manualQueue[entry] = now;
            queuedCount++;
        }

        if (_log?.IsEnabled(LogLevel.Debug) == true)
        {
            _log.Write(
                now,
                LogLevel.Debug,
                LogScope,
                $"手动刷新入队（全部已启用网页源）：加入 {queuedCount} 项（当前队列 {_manualQueue.Count} 项）。");
        }
    }

    public void ClearRefreshQueue()
    {
        int queuedCount = _manualQueue.Count;
        int dispatchedCount = _manualDispatchedAt.Count;
        _manualQueue.Clear();
        _manualDispatchedAt.Clear();

        if (_log?.IsEnabled(LogLevel.Debug) == true)
        {
            _log.Write(
                _clock(),
                LogLevel.Debug,
                LogScope,
                $"清空手动刷新队列：清除待派发 {queuedCount} 项、等待回传 {dispatchedCount} 项。");
        }
    }

    public bool IsRefreshQueued(QuotaEntryKey entry)
    {
        if (!IsRunning || !Enum.IsDefined(entry.Provider) || !IsWebProvider(entry.Provider))
        {
            return false;
        }

        QuotaEntryKey normalized = QuotaEntryKey.Create(entry.AccountId, entry.Provider);

        if (_manualQueue.ContainsKey(normalized))
        {
            return true;
        }

        if (!_manualDispatchedAt.TryGetValue(normalized, out DateTimeOffset dispatchedAt))
        {
            return false;
        }

        if (_clock() - dispatchedAt <= ManualDispatchLease)
        {
            return true;
        }

        _manualDispatchedAt.TryRemove(normalized, out _);
        return false;
    }

    public bool IsRefreshQueued(AiQuotaProviderKind kind)
        => IsRefreshQueued(QuotaEntryKey.Create(QuotaBridgeProtocol.DefaultAccountId, kind));

    public bool IsRefreshAwaitingPlan(QuotaEntryKey entry)
        => IsRunning
            && Enum.IsDefined(entry.Provider)
            && IsWebProvider(entry.Provider)
            && _manualQueue.ContainsKey(QuotaEntryKey.Create(entry.AccountId, entry.Provider));

    public bool IsRefreshAwaitingPlan(AiQuotaProviderKind kind)
        => IsRefreshAwaitingPlan(QuotaEntryKey.Create(QuotaBridgeProtocol.DefaultAccountId, kind));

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
                Volatile.Write(ref _failureReason, $"端口 {_port} 绑定失败（{detail}），额度同步桥接未启动。");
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

        // 先停止监听器立即释放端口，避免后续到达的连接被接收。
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

        Volatile.Write(ref _boundPort, 0);
    }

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

        // 待现有连接任务全部释放信号量后再释放实例。
        if (_connections.IsEmpty)
        {
            _slots.Dispose();
        }
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    private static string DefaultAppVersion()
        => typeof(QuotaBridgeServer).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    private static string DescribeSocketError(SocketError error) => error switch
    {
        SocketError.AddressAlreadyInUse => "端口已被其他程序占用",
        SocketError.AccessDenied => "访问受系统策略限制",
        SocketError.AddressNotAvailable => "本机回环地址不可用",
        _ => "本地监听端口绑定失败",
    };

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

    private async Task HandleClientAsync(TcpClient client, CancellationToken token)
    {
        using (client)
        {
            bool debugEnabled = _log?.IsEnabled(LogLevel.Debug) == true;
            long startedAt = debugEnabled ? Stopwatch.GetTimestamp() : 0;
            RequestTrace? trace = debugEnabled ? new RequestTrace() : null;
            bool accessLogged = false;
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
                        BridgeRequest request = await ReadRequestAsync(stream, trace, deadline.Token).ConfigureAwait(false);
                        response = Route(request);
                    }
                    catch (BridgeRequestException ex)
                    {
                        response = Error(ex.StatusCode, ex.Message);
                    }
                }

                if (debugEnabled && trace is not null)
                {
                    WriteHttpAccessLog(trace, response.StatusCode.ToString(CultureInfo.InvariantCulture), startedAt);
                    accessLogged = true;
                }

                await WriteResponseAsync(stream, response, deadline.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 读写超时或服务关闭：直接断开，防止慢连接占用资源。
                if (debugEnabled && trace is not null && !accessLogged)
                {
                    WriteHttpAccessLog(trace, token.IsCancellationRequested ? "canceled" : "timeout", startedAt);
                }
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
            {
                // 客户端提前断开，属正常情况。
                if (debugEnabled && trace is not null && !accessLogged)
                {
                    WriteHttpAccessLog(trace, $"disconnected({ex.GetType().Name})", startedAt);
                }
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

    private static async Task<BridgeRequest> ReadRequestAsync(
        NetworkStream stream,
        RequestTrace? trace,
        CancellationToken token)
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
        int separator = target.IndexOf('?', StringComparison.Ordinal);
        string path = separator < 0 ? target : target[..separator];
        string query = separator < 0 ? string.Empty : target[(separator + 1)..];

        if (trace is not null)
        {
            trace.Method = SanitizeText(method, 16) ?? "-";
            int hashIndex = path.IndexOf('#', StringComparison.Ordinal);
            string pathOnly = hashIndex < 0 ? path : path[..hashIndex];
            trace.Path = SanitizeText(pathOnly, 128) ?? "-";
        }

        Dictionary<string, string> headers = ParseHeaders(lines);

        if (trace is not null)
        {
            trace.ClientLabel = FormatClientLabel(headers);
        }

        int bodyStart = headerEnd + 4;
        int contentLength = ReadContentLength(headers);

        if (trace is not null)
        {
            trace.BodyBytes = contentLength;
        }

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

        if (!path.StartsWith('/'))
        {
            throw new BridgeRequestException(400, "请求目标必须是绝对路径。");
        }

        return new BridgeRequest(method, path, query, headers, body);
    }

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

    private BridgeResponse Route(BridgeRequest request)
    {
        bool isGet = string.Equals(request.Method, "GET", StringComparison.Ordinal);
        bool isPost = string.Equals(request.Method, "POST", StringComparison.Ordinal);
        bool isPut = string.Equals(request.Method, "PUT", StringComparison.Ordinal);

        return request.Path switch
        {
            HealthPath => isGet ? HandleHealth() : MethodNotAllowed("GET"),
            PairPagePath => isGet ? HandlePairPage(request.Query) : MethodNotAllowed("GET"),
            PairApiPath => isPost ? HandlePair(request.Body) : MethodNotAllowed("POST"),
            IngestPath => isPost ? HandleIngest(request) : MethodNotAllowed("POST"),
            PlanPath => isGet ? HandlePlan(request) : MethodNotAllowed("GET"),
            SettingsPath => isGet ? HandleSettings() : MethodNotAllowed("GET"),
            AccountsPath => isGet
                ? HandleAccounts(request)
                : isPut
                    ? HandleSyncAccounts(request)
                    : MethodNotAllowed("GET, PUT"),
            _ => Error(404, "请求的接口不存在。"),
        };
    }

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

    private BridgeResponse HandlePairPage(string query)
    {
        string? raw = QueryValue(query, "code");
        string code = (raw ?? string.Empty).Trim();

        if (code.Length > MaxPairingCodeDisplayLength)
        {
            code = code[..MaxPairingCodeDisplayLength];
        }

        bool hasCode = code.Length > 0;
        string html = QuotaBridgePages.BuildPair(code, hasCode, hasCode && _auth.IsActivePairingCode(code));
        return new BridgeResponse(200, HtmlContentType, html, PageSecurityPolicy);
    }

    private BridgeResponse HandlePair(byte[] body)
    {
        QuotaBridgePairRequest pair = DeserializeOrThrow(body, BridgeJsonContext.Default.QuotaBridgePairRequest);

        if (!_auth.TryExchangePairingCode(pair.Code, out string token))
        {
            _log?.Write(_clock(), LogLevel.Warning, LogScope, "客户端配对失败：配对码无效或已过期。");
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
            $"客户端配对成功：端口 {BoundPort}，应用版本 {_appVersion}。");

        // 配对发生在浏览器侧，界面通过该事件将「未配对」刷新为「已配对」。
        Raise(Paired);

        return Json(200, response, BridgeJsonContext.Default.QuotaBridgePairResponse);
    }

    private BridgeResponse HandleSettings()
        => new(
            200,
            HtmlContentType,
            QuotaBridgePages.BuildSettings(BoundPort),
            SettingsPageSecurityPolicy,
            FrameOptions: "DENY");

    private BridgeResponse HandleAccounts(BridgeRequest request)
    {
        if (RejectUnauthorized(request, "账号清单") is BridgeResponse unauthorized)
        {
            return unauthorized;
        }

        // 客户端修改轮询间隔、版本或类型后经此处上报：账号清单为只读端点，不触发计划检查的派发逻辑。
        if (RememberClient(
            request.Header(QuotaBridgeProtocol.PollSecondsHeaderName),
            request.Header(QuotaBridgeProtocol.ScriptVersionHeaderName),
            request.Header(QuotaBridgeProtocol.ClientKindHeaderName)))
        {
            Raise(PlanChecked);
        }

        IReadOnlyList<QuotaEntryKey> ordered = _capsules.GetOrderedWebEntries(enabledOnly: false);
        var entries = new List<QuotaEntryKey>(ordered.Count);
        var seen = new HashSet<QuotaEntryKey>();

        foreach (QuotaEntryKey key in ordered)
        {
            if (!IsEntryAttachedForAccounts(key) || !seen.Add(key))
            {
                continue;
            }

            entries.Add(key);
        }

        // 兼容仅写入 AttachedProviders 列表的旧单账号配置，补全尚未创建绑定对象的默认条目。
        foreach (AiQuotaProviderKind kind in WebProviderKinds)
        {
            QuotaEntryKey fallback = QuotaEntryKey.Create(QuotaBridgeProtocol.DefaultAccountId, kind);
            if (_capsules.IsAttached(kind) && seen.Add(fallback))
            {
                entries.Add(fallback);
            }
        }

        var accounts = new List<QuotaBridgeAccountItem>(entries.Count);

        foreach (QuotaEntryKey key in entries)
        {
            QuotaAccountConfig? account = _capsules.FindAccountForEntry(key);
            AiQuotaSnapshot? snapshot = _capsules.FindSnapshot(key);
            string errorMessage = ResolveSnapshotError(snapshot);

            accounts.Add(new QuotaBridgeAccountItem
            {
                AccountId = key.AccountId,
                Provider = QuotaBridgeProtocol.ProviderName(key.Provider),
                DisplayName = QuotaBridgeProtocol.DisplayName(key.Provider),
                Family = (account?.Family ?? AiQuotaSettings.FamilyOf(key.Provider)).ToString(),
                Label = _capsules.GetAccountLabel(key),
                AccountHint = account?.GoogleEmail,
                AuthUser = account?.GoogleAuthUser,
                AvatarUrl = account?.Family == QuotaAccountFamily.Google
                    ? QuotaAccountConfig.NormalizeAvatarUrl(account.AvatarUrl)
                    : null,
                PlanName = string.IsNullOrWhiteSpace(snapshot?.PlanName)
                    ? null
                    : snapshot.PlanName.Trim(),
                Enabled = _capsules.IsEnabled(key),
                LastSyncAt = ResolveSnapshotTime(snapshot),

                // 失败后保留的历史快照 Succeeded 仍为真，此处表示最近一次同步是否成功。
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

    private BridgeResponse HandleSyncAccounts(BridgeRequest request)
    {
        if (RejectUnauthorized(request, "账号同步") is BridgeResponse unauthorized)
        {
            return unauthorized;
        }

        if (RememberClient(
            request.Header(QuotaBridgeProtocol.PollSecondsHeaderName),
            request.Header(QuotaBridgeProtocol.ScriptVersionHeaderName),
            request.Header(QuotaBridgeProtocol.ClientKindHeaderName)))
        {
            Raise(PlanChecked);
        }

        QuotaBridgeSyncAccountsRequest payload = DeserializeOrThrow(
            request.Body,
            BridgeJsonContext.Default.QuotaBridgeSyncAccountsRequest);

        if (payload.Accounts is null)
        {
            return Error(400, "请求正文中缺少 accounts 数组。");
        }

        if (payload.Accounts.Count > AiQuotaSettings.MaxBridgeAccounts)
        {
            return Error(400, $"浏览器账号数量不能超过 {AiQuotaSettings.MaxBridgeAccounts} 个。");
        }

        var accounts = new List<QuotaAccountConfig>(payload.Accounts.Count);
        var seenAccounts = new HashSet<(QuotaAccountFamily Family, string Id)>();

        foreach (QuotaBridgeSyncAccountItem? item in payload.Accounts)
        {
            if (item is null)
            {
                return Error(400, "账号列表不能包含空项。");
            }

            if (!TryParseBridgeFamily(item.Family, out QuotaAccountFamily family))
            {
                return Error(400, "账号家族无效或不支持通过浏览器同步。");
            }

            string accountId = QuotaEntryKey.NormalizeAccountId(item.AccountId);
            if (!seenAccounts.Add((family, accountId)))
            {
                return Error(400, $"存在重复的账号标识「{accountId}」。");
            }

            if (item.Providers is null || item.Providers.Count == 0)
            {
                return Error(400, $"账号「{accountId}」未包含任何有效来源。");
            }

            var bindings = new List<QuotaProviderBinding>(item.Providers.Count);
            var seenProviders = new HashSet<AiQuotaProviderKind>();

            foreach (QuotaBridgeSyncProviderItem? providerItem in item.Providers)
            {
                if (providerItem is null || !QuotaBridgeProtocol.TryParseProvider(providerItem.Provider, out AiQuotaProviderKind providerKind))
                {
                    return Error(400, "存在未知的模型用量来源。");
                }

                if (AiQuotaSettings.FamilyOf(providerKind) != family)
                {
                    return Error(400, $"来源「{providerItem.Provider}」不属于指定账号家族。");
                }

                if (seenProviders.Add(providerKind))
                {
                    bindings.Add(new QuotaProviderBinding
                    {
                        Provider = providerKind,
                        Enabled = providerItem.Enabled,
                    });
                }
            }

            if (bindings.Count == 0)
            {
                return Error(400, $"账号「{accountId}」未包含任何有效来源。");
            }

            string label = SanitizeText(item.Label, AiQuotaSettings.MaxAccountLabelLength) ?? string.Empty;
            bool isGoogle = family == QuotaAccountFamily.Google;
            string? email = isGoogle ? SanitizeText(item.AccountHint, QuotaAccountConfig.MaxGoogleEmailLength) : null;
            int? authUser = isGoogle && item.AuthUser is >= QuotaAccountConfig.MinGoogleAuthUser and <= QuotaAccountConfig.MaxGoogleAuthUser
                ? item.AuthUser
                : null;
            string? avatarUrl = isGoogle ? QuotaAccountConfig.NormalizeAvatarUrl(item.AvatarUrl) : null;

            accounts.Add(new QuotaAccountConfig
            {
                Id = accountId,
                Family = family,
                Label = label,
                GoogleEmail = email,
                GoogleAuthUser = authUser,
                AvatarUrl = avatarUrl,
                Providers = bindings,
            });
        }

        QuotaBridgeAccountsSyncSummary summary = _syncBridgeAccounts(accounts);

        foreach (QuotaEntryKey removedKey in summary.RemovedEntries)
        {
            _syncStamps.TryRemove(removedKey, out _);
            _manualQueue.TryRemove(removedKey, out _);
            _manualDispatchedAt.TryRemove(removedKey, out _);
            _lastDispatchedAt.TryRemove(removedKey, out _);
        }

        _log?.Write(
            _clock(),
            LogLevel.Information,
            LogScope,
            $"浏览器账号已同步：保留 {summary.AccountCount.ToString(CultureInfo.InvariantCulture)} 个账号（{summary.EntryCount.ToString(CultureInfo.InvariantCulture)} 个条目），移除 {summary.RemovedEntries.Count.ToString(CultureInfo.InvariantCulture)} 个旧条目。");

        Raise(AccountsSynced);

        QuotaBridgeSyncAccountsResponse response = new()
        {
            Accepted = true,
            AccountCount = summary.AccountCount,
            EntryCount = summary.EntryCount,
        };

        return Json(200, response, BridgeJsonContext.Default.QuotaBridgeSyncAccountsResponse);
    }

    private BridgeResponse HandlePlan(BridgeRequest request)
    {
        if (RejectUnauthorized(request, "计划") is BridgeResponse unauthorized)
        {
            return unauthorized;
        }

        DateTimeOffset now = _clock();
        RememberClient(
            request.Header(QuotaBridgeProtocol.PollSecondsHeaderName),
            request.Header(QuotaBridgeProtocol.ScriptVersionHeaderName),
            request.Header(QuotaBridgeProtocol.ClientKindHeaderName));

        TimeSpan updateInterval = _capsules.StaggeredInterval;
        int refreshIntervalSeconds = Math.Max(1, (int)updateInterval.TotalSeconds);

        long lastRegularTicks = Interlocked.Read(ref _lastRegularDispatchedTicks);
        long remainingCooldownTicks = lastRegularTicks == 0
            ? 0
            : Math.Max(0, (lastRegularTicks + updateInterval.Ticks) - now.UtcTicks);
        bool regularAllowed = remainingCooldownTicks == 0;

        IReadOnlyList<QuotaEntryKey> enabledEntries = _capsules.GetOrderedWebEntries(enabledOnly: true);

        QuotaBridgePlanTask? regular = null;
        QuotaEntryKey regularEntry = default;
        DateTimeOffset regularRank = DateTimeOffset.MinValue;
        bool regularServed = false;
        int enabledCount = enabledEntries.Count;
        int dueCount = 0;

        // 常规任务：仅在门控开放且条目已过冷却期时选取；手动队列不参与此处优先级，只在后段追加。
        foreach (QuotaEntryKey entry in enabledEntries)
        {
            DateTimeOffset? lastSyncAt = ResolveLastSyncAt(entry);

            if (lastSyncAt is DateTimeOffset synced && now < synced.Add(updateInterval))
            {
                continue;
            }

            dueCount++;

            if (!regularAllowed)
            {
                continue;
            }

            DateTimeOffset rank = QueueRank(entry, lastSyncAt);
            bool served = _lastDispatchedAt.ContainsKey(entry);

            if (regular is not null
                && (rank > regularRank || (rank == regularRank && (served || !regularServed))))
            {
                continue;
            }

            regular = BuildPlanTask(entry, lastSyncAt, refreshIntervalSeconds, now, manual: false);
            regularEntry = entry;
            regularRank = rank;
            regularServed = served;
        }

        var tasks = new List<QuotaBridgePlanTask>(1 + enabledEntries.Count);
        bool regularLostRace = false;

        if (regular is not null)
        {
            if (TryClaimRegularSlot(lastRegularTicks, now, updateInterval))
            {
                // 派发即记账：无论客户端是否回传，都不影响下一轮轮转与下次门控计算。
                tasks.Add(regular);
                _lastDispatchedAt[regularEntry] = now;
            }
            else
            {
                // 并发请求抢先派发常规任务：本轮让位，避免同一间隔内派发多条。
                regular = null;
                regularLostRace = true;
            }
        }

        // 手动任务按入队顺序追加。常规任务已覆盖同一条目时跳过下发，但仍消费标记。
        int manualCount = 0;
        List<string>? manualDetails = null;
        foreach (QuotaEntryKey entry in PendingManualEntries(enabledEntries))
        {
            _manualQueue.TryRemove(entry, out _);
            _manualDispatchedAt.TryRemove(entry, out _);

            if (!_capsules.IsEnabled(entry))
            {
                continue;
            }

            if (regular is not null && entry == regularEntry)
            {
                _manualDispatchedAt[entry] = now;
                continue;
            }

            DateTimeOffset? lastSyncAt = ResolveLastSyncAt(entry);
            tasks.Add(BuildPlanTask(entry, lastSyncAt, refreshIntervalSeconds, now, manual: true));
            _lastDispatchedAt[entry] = now;
            _manualDispatchedAt[entry] = now;
            manualCount++;

            if (_log?.IsEnabled(LogLevel.Debug) == true)
            {
                manualDetails ??= [];
                manualDetails.Add(string.Concat(QuotaBridgeProtocol.ProviderName(entry.Provider), ":", entry.AccountId));
            }
        }

        // 计划检查时刻与事件放在队列消费之后，确保订阅方读到下发后的最新排队状态。
        RecordPlanCheck(now);
        Raise(PlanChecked);

        QuotaBridgePlanResponse response = new()
        {
            Protocol = QuotaBridgeProtocol.Version,
            PollIntervalSeconds = _state.ScriptPollIntervalSeconds ?? QuotaBridgeProtocol.DefaultPollIntervalSeconds,
            ServerTime = now,
            Tasks = tasks,
        };

        if (_log?.IsEnabled(LogLevel.Debug) == true)
        {
            string detail = regular is not null
                ? manualCount == 0
                    ? $"{regular.Provider}（{regular.AccountId}，自动轮询）"
                    : $"{regular.Provider}（{regular.AccountId}，自动轮询）+ 手动 {manualCount} 条"
                : manualCount == 0
                    ? regularLostRace
                        ? "自动轮询任务已被并发请求派发"
                        : regularAllowed
                            ? "无可下发来源"
                            : $"自动轮询间隔未到（约 {Math.Max(1, (int)Math.Ceiling(TimeSpan.FromTicks(remainingCooldownTicks).TotalSeconds))} 秒后可派发）"
                    : $"仅手动 {manualCount} 条";

            string manualSuffix = manualDetails is { Count: > 0 }
                ? string.Concat(" [", string.Join(", ", manualDetails), "]")
                : string.Empty;

            string? clientKind = QuotaBridgeProtocol.NormalizeClientKind(
                request.Header(QuotaBridgeProtocol.ClientKindHeaderName)) ?? _state.ClientKind;
            string? scriptVersion = SanitizeScriptVersion(
                request.Header(QuotaBridgeProtocol.ScriptVersionHeaderName)) ?? _state.LastScriptVersion;
            string clientLabel = FormatClientLabel(clientKind, scriptVersion) ?? "未知";

            _log.Write(
                now,
                LogLevel.Debug,
                LogScope,
                $"计划下发：{detail}{manualSuffix}（已启用 {enabledCount} 个，到期 {dueCount} 个，客户端 {clientLabel}）。");
        }

        return Json(200, response, BridgeJsonContext.Default.QuotaBridgePlanResponse);
    }

    private BridgeResponse HandleIngest(BridgeRequest request)
    {
        if (RejectUnauthorized(request, "摄入") is BridgeResponse unauthorized)
        {
            return unauthorized;
        }

        QuotaBridgeIngestRequest ingest = DeserializeOrThrow(request.Body, BridgeJsonContext.Default.QuotaBridgeIngestRequest);

        DateTimeOffset now = _clock();
        string? scriptVersion = SanitizeScriptVersion(
            ingest.ScriptVersion ?? request.Header(QuotaBridgeProtocol.ScriptVersionHeaderName));
        string? clientKind = QuotaBridgeProtocol.NormalizeClientKind(
            request.Header(QuotaBridgeProtocol.ClientKindHeaderName));
        UserscriptQuotaIngestResult result = _ingestor.Dispatch(ingest, now);

        if (!result.Accepted || result.Snapshot is null)
        {
            _log?.Write(
                now,
                LogLevel.Warning,
                LogScope,
                $"摄入未接受：{result.Provider}（账号 {result.AccountId}），客户端 {scriptVersion ?? "未知"}，原因：{result.Message ?? "未说明"}。");

            if (_log?.IsEnabled(LogLevel.Debug) == true)
            {
                WriteIngestDiagnosticLog(
                    now,
                    result.Provider,
                    result.AccountId,
                    trigger: "auto",
                    ingest,
                    request.Body.Length,
                    clientKind,
                    scriptVersion,
                    succeeded: false);
            }

            return Json(
                400,
                new QuotaBridgeIngestResponse
                {
                    Accepted = false,
                    AccountId = result.AccountId,
                    Provider = result.Provider,
                    Succeeded = false,
                    Message = result.Message ?? string.Empty,
                },
                BridgeJsonContext.Default.QuotaBridgeIngestResponse);
        }

        AiQuotaIngestResult applied = _capsules.IngestSnapshot(result.Snapshot);

        if (!applied.Applied)
        {
            _log?.Write(
                now,
                LogLevel.Warning,
                LogScope,
                $"摄入未生效：{result.Provider}（账号 {result.AccountId}），客户端 {scriptVersion ?? "未知"}，原因：{applied.Message ?? result.Message ?? "未说明"}。");

            if (_log?.IsEnabled(LogLevel.Debug) == true)
            {
                WriteIngestDiagnosticLog(
                    now,
                    result.Provider,
                    result.AccountId,
                    trigger: "auto",
                    ingest,
                    request.Body.Length,
                    clientKind,
                    scriptVersion,
                    succeeded: false);
            }

            return Json(
                200,
                new QuotaBridgeIngestResponse
                {
                    Accepted = true,
                    AccountId = result.AccountId,
                    Provider = result.Provider,
                    Succeeded = false,
                    Message = applied.Message ?? result.Message ?? string.Empty,
                },
                BridgeJsonContext.Default.QuotaBridgeIngestResponse);
        }

        bool isManual = IsManualRefreshPending(applied.Snapshot.EntryKey, now);

        // 仅记录真正生效的摄入（含生效的失败快照）：未生效（来源已关闭）若记账，重新启用后会被误判为未到期；
        // 失败快照同样记账并清除强制刷新标记，避免 401 来源高频重试。
        RecordSync(applied.Snapshot.EntryKey, now);

        RecordIngest(
            request.Header(QuotaBridgeProtocol.PollSecondsHeaderName),
            now,
            scriptVersion,
            clientKind,
            applied.Snapshot.Provider);

        _log?.Write(
            now,
            result.Succeeded ? LogLevel.Information : LogLevel.Warning,
            LogScope,
            string.Concat(
                "摄入完成：",
                result.Provider,
                "（账号 ",
                applied.Snapshot.AccountId,
                "），状态码 ",
                ingest.StatusCode?.ToString(CultureInfo.InvariantCulture) ?? "未提供",
                "，窗口 ",
                applied.Snapshot.Windows.Count.ToString(CultureInfo.InvariantCulture),
                " 个，客户端 ",
                scriptVersion ?? "未知",
                result.Succeeded ? "。" : string.Concat("，原因：", result.Message ?? "未说明", "。")));

        if (_log?.IsEnabled(LogLevel.Debug) == true)
        {
            WriteIngestDiagnosticLog(
                now,
                result.Provider,
                applied.Snapshot.AccountId,
                isManual ? "manual" : "auto",
                ingest,
                request.Body.Length,
                clientKind ?? _state.ClientKind,
                scriptVersion ?? _state.LastScriptVersion,
                result.Succeeded);
        }

        // 对外派发合并后的生效快照：失败时保留历史窗口与 IsStale，与胶囊服务事件保持一致。
        RaiseSnapshotIngested(applied.Snapshot, _state);

        return Json(
            200,
            new QuotaBridgeIngestResponse
            {
                Accepted = true,
                AccountId = applied.Snapshot.AccountId,
                Provider = result.Provider,
                Succeeded = result.Succeeded,
                Message = result.Message ?? string.Empty,
            },
            BridgeJsonContext.Default.QuotaBridgeIngestResponse);
    }

    private BridgeResponse? RejectUnauthorized(BridgeRequest request, string subject)
    {
        if (_auth.TryValidateToken(request.Header(QuotaBridgeProtocol.TokenHeaderName)))
        {
            return null;
        }

        _log?.Write(_clock(), LogLevel.Warning, LogScope, $"{subject}请求被拒：配对令牌无效或已失效，客户端需要重新配对。");
        return Error(401, "配对令牌无效或已失效，请重新配对。");
    }

    private bool RememberClient(string? pollSecondsRaw, string? scriptVersionRaw, string? clientKindRaw)
    {
        bool hasPoll = QuotaBridgeProtocol.TryParsePollIntervalSeconds(pollSecondsRaw, out int seconds);
        string? scriptVersion = SanitizeScriptVersion(scriptVersionRaw);
        string? clientKind = QuotaBridgeProtocol.NormalizeClientKind(clientKindRaw);

        if (!hasPoll && scriptVersion is null && clientKind is null)
        {
            return false;
        }

        lock (_stateGate)
        {
            bool changed = false;
            QuotaBridgeRuntimeState updated = _state;

            if (hasPoll && updated.ScriptPollIntervalSeconds != seconds)
            {
                updated = updated with { ScriptPollIntervalSeconds = seconds };
                changed = true;
            }

            if (scriptVersion is not null && !string.Equals(updated.LastScriptVersion, scriptVersion, StringComparison.Ordinal))
            {
                updated = updated with { LastScriptVersion = scriptVersion };
                changed = true;
            }

            if (clientKind is not null && !string.Equals(updated.ClientKind, clientKind, StringComparison.Ordinal))
            {
                updated = updated with { ClientKind = clientKind };
                changed = true;
            }

            if (changed)
            {
                _state = updated;
            }

            return changed;
        }
    }

    private void RecordPlanCheck(DateTimeOffset now)
    {
        lock (_stateGate)
        {
            _state = _state with { LastPlanCheckAt = now };
        }
    }

    private void RecordIngest(
        string? pollSecondsRaw,
        DateTimeOffset now,
        string? scriptVersion,
        string? clientKind,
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
                LastScriptVersion = scriptVersion ?? state.LastScriptVersion,
                LastSyncedProvider = provider,
                ClientKind = clientKind ?? state.ClientKind,
            };
        }
    }

    private bool TryClaimRegularSlot(long observedTicks, DateTimeOffset now, TimeSpan interval)
    {
        long claimed = now.UtcTicks;

        if (observedTicks != 0 && claimed - observedTicks < interval.Ticks)
        {
            return false;
        }

        return Interlocked.CompareExchange(ref _lastRegularDispatchedTicks, claimed, observedTicks) == observedTicks;
    }

    private QuotaEntryKey[] PendingManualEntries(IReadOnlyList<QuotaEntryKey> orderedEntries)
    {
        if (_manualQueue.IsEmpty)
        {
            return [];
        }

        var orderLookup = new Dictionary<QuotaEntryKey, int>(orderedEntries.Count);
        for (int index = 0; index < orderedEntries.Count; index++)
        {
            orderLookup.TryAdd(orderedEntries[index], index);
        }

        return
        [
            .. _manualQueue
                .OrderBy(pair => pair.Value)
                .ThenBy(pair => orderLookup.GetValueOrDefault(pair.Key, int.MaxValue))
                .ThenBy(pair => pair.Key.AccountId, StringComparer.Ordinal)
                .ThenBy(pair => Array.IndexOf(WebProviderKinds, pair.Key.Provider))
                .Select(pair => pair.Key),
        ];
    }

    private QuotaBridgePlanTask BuildPlanTask(
        QuotaEntryKey entry,
        DateTimeOffset? lastSyncAt,
        int refreshIntervalSeconds,
        DateTimeOffset now,
        bool manual)
    {
        QuotaAccountConfig? account = _capsules.FindAccountForEntry(entry);

        return new QuotaBridgePlanTask
        {
            AccountId = entry.AccountId,
            Provider = QuotaBridgeProtocol.ProviderName(entry.Provider),
            AccountHint = account?.GoogleEmail,
            AuthUser = account?.GoogleAuthUser,
            RefreshIntervalSeconds = refreshIntervalSeconds,
            LastSyncAt = lastSyncAt,
            NextRefreshAt = lastSyncAt is DateTimeOffset last ? last.AddSeconds(refreshIntervalSeconds) : now,
            Due = true,
            Manual = manual,
        };
    }

    private DateTimeOffset QueueRank(QuotaEntryKey entry, DateTimeOffset? lastSyncAt)
    {
        DateTimeOffset rank = lastSyncAt ?? DateTimeOffset.MinValue;

        if (_lastDispatchedAt.TryGetValue(entry, out DateTimeOffset dispatched) && dispatched > rank)
        {
            rank = dispatched;
        }

        return rank;
    }

    private DateTimeOffset? ResolveLastSyncAt(QuotaEntryKey entry)
    {
        DateTimeOffset? ingested = _syncStamps.TryGetValue(entry, out DateTimeOffset stamped) ? stamped : null;
        AiQuotaSnapshot? snapshot = _capsules.FindSnapshot(entry);
        DateTimeOffset? applied = snapshot is { Succeeded: true, IsStale: false } ? snapshot.FetchedAt : null;

        return (ingested, applied) switch
        {
            (DateTimeOffset left, DateTimeOffset right) => left > right ? left : right,
            (DateTimeOffset left, null) => left,
            (null, DateTimeOffset right) => right,
            _ => null,
        };
    }

    private bool IsEntryAttachedForAccounts(QuotaEntryKey key)
        => string.Equals(key.AccountId, QuotaBridgeProtocol.DefaultAccountId, StringComparison.Ordinal)
            ? _capsules.IsAttached(key.Provider)
            : _capsules.IsAttached(key);

    private static DateTimeOffset? ResolveSnapshotTime(AiQuotaSnapshot? snapshot)
        => snapshot is null || snapshot.FetchedAt == default ? null : snapshot.FetchedAt;

    private static string ResolveSnapshotError(AiQuotaSnapshot? snapshot)
        => snapshot is not null && (!snapshot.Succeeded || snapshot.IsStale)
            ? snapshot.ErrorMessage ?? string.Empty
            : string.Empty;

    private void Raise(EventHandler? handler)
    {
        try
        {
            handler?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 界面刷新异常不应导致桥接请求返回 500。
        }
    }

    private void RaiseSnapshotIngested(AiQuotaSnapshot snapshot, QuotaBridgeRuntimeState state)
    {
        try
        {
            SnapshotIngested?.Invoke(this, new QuotaBridgeSnapshotEventArgs(snapshot, state));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log?.Write(_clock(), LogLevel.Warning, LogScope, $"快照摄入事件处理失败：{ex.GetType().Name}。");
        }
    }

    private void WriteHttpAccessLog(RequestTrace trace, string outcome, long startedAt)
    {
        if (_log?.IsEnabled(LogLevel.Debug) != true)
        {
            return;
        }

        long elapsedMs = (long)Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;
        string clientPart = trace.ClientLabel is not null ? string.Concat("，client=", trace.ClientLabel) : string.Empty;

        _log.Write(
            _clock(),
            LogLevel.Debug,
            LogScope,
            $"HTTP {trace.Method} {trace.Path} -> {outcome}，body={trace.BodyBytes}B，耗时 {elapsedMs} ms{clientPart}。");
    }

    private void WriteIngestDiagnosticLog(
        DateTimeOffset now,
        string provider,
        string accountId,
        string trigger,
        QuotaBridgeIngestRequest ingest,
        int bodyBytes,
        string? clientKind,
        string? scriptVersion,
        bool succeeded)
    {
        string statusText = ingest.StatusCode?.ToString(CultureInfo.InvariantCulture) ?? "none";
        string clientLabel = FormatClientLabel(clientKind, scriptVersion) ?? "unknown";
        string diag = LogRedactor.RedactSensitiveText(ingest.DiagnosticMeta, 128);
        bool non2xx = ingest.StatusCode is int statusCode && statusCode is < 200 or >= 300;
        string upstream = !succeeded || non2xx
            ? LogRedactor.SummarizeErrorBody(SelectFirstRawBody(ingest))
            : string.Empty;

        var builder = new StringBuilder(256);
        builder.Append("摄入诊断：provider=")
            .Append(provider)
            .Append(" account=")
            .Append(accountId)
            .Append(" trigger=")
            .Append(trigger)
            .Append(" status=")
            .Append(statusText)
            .Append(" body=")
            .Append(bodyBytes.ToString(CultureInfo.InvariantCulture))
            .Append("B client=")
            .Append(clientLabel);

        if (diag.Length > 0)
        {
            builder.Append(" diag=").Append(diag);
        }

        if (upstream.Length > 0)
        {
            builder.Append(" upstream=").Append(upstream);
        }

        builder.Append('。');
        _log?.Write(now, LogLevel.Debug, LogScope, builder.ToString());
    }

    private static string? SelectFirstRawBody(QuotaBridgeIngestRequest ingest)
    {
        if (!string.IsNullOrWhiteSpace(ingest.Body))
        {
            return ingest.Body;
        }

        if (!string.IsNullOrWhiteSpace(ingest.SummaryBody))
        {
            return ingest.SummaryBody;
        }

        if (!string.IsNullOrWhiteSpace(ingest.AmountBody))
        {
            return ingest.AmountBody;
        }

        if (!string.IsNullOrWhiteSpace(ingest.CostBody))
        {
            return ingest.CostBody;
        }

        if (!string.IsNullOrWhiteSpace(ingest.PrepayBody))
        {
            return ingest.PrepayBody;
        }

        if (!string.IsNullOrWhiteSpace(ingest.FreePackagesBody))
        {
            return ingest.FreePackagesBody;
        }

        if (!string.IsNullOrWhiteSpace(ingest.PaidPackagesBody))
        {
            return ingest.PaidPackagesBody;
        }

        return null;
    }

    private static string? FormatClientLabel(Dictionary<string, string> headers)
    {
        headers.TryGetValue(QuotaBridgeProtocol.ClientKindHeaderName, out string? rawKind);
        headers.TryGetValue(QuotaBridgeProtocol.ScriptVersionHeaderName, out string? rawVersion);
        return FormatClientLabel(
            QuotaBridgeProtocol.NormalizeClientKind(rawKind),
            SanitizeScriptVersion(rawVersion));
    }

    private static string? FormatClientLabel(string? clientKind, string? scriptVersion)
        => (clientKind, scriptVersion) switch
        {
            (string kind, string version) => string.Concat(kind, "/", version),
            (string kind, null) => kind,
            (null, string version) => version,
            _ => null,
        };

    private bool IsManualRefreshPending(QuotaEntryKey entry, DateTimeOffset now)
    {
        if (!Enum.IsDefined(entry.Provider) || !IsWebProvider(entry.Provider))
        {
            return false;
        }

        QuotaEntryKey normalized = QuotaEntryKey.Create(entry.AccountId, entry.Provider);
        if (_manualQueue.ContainsKey(normalized))
        {
            return true;
        }

        return _manualDispatchedAt.TryGetValue(normalized, out DateTimeOffset dispatchedAt)
            && now - dispatchedAt <= ManualDispatchLease;
    }

    private void RecordSync(QuotaEntryKey entry, DateTimeOffset now)
    {
        if (!Enum.IsDefined(entry.Provider) || !IsWebProvider(entry.Provider))
        {
            return;
        }

        QuotaEntryKey normalized = QuotaEntryKey.Create(entry.AccountId, entry.Provider);
        _syncStamps[normalized] = now;
        _manualQueue.TryRemove(normalized, out _);
        _manualDispatchedAt.TryRemove(normalized, out _);
    }

    private static bool IsWebProvider(AiQuotaProviderKind kind) => Array.IndexOf(WebProviderKinds, kind) >= 0;

    private static bool TryParseBridgeFamily(string? raw, out QuotaAccountFamily family)
    {
        family = default;

        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string value = raw.Trim();

        if (string.Equals(value, nameof(QuotaAccountFamily.Google), StringComparison.OrdinalIgnoreCase))
        {
            family = QuotaAccountFamily.Google;
            return true;
        }

        if (string.Equals(value, nameof(QuotaAccountFamily.WorkBuddy), StringComparison.OrdinalIgnoreCase))
        {
            family = QuotaAccountFamily.WorkBuddy;
            return true;
        }

        if (string.Equals(value, nameof(QuotaAccountFamily.DeepSeekWeb), StringComparison.OrdinalIgnoreCase))
        {
            family = QuotaAccountFamily.DeepSeekWeb;
            return true;
        }

        return false;
    }

    private static string? SanitizeScriptVersion(string? value)
        => SanitizeText(value, MaxScriptVersionLength);

    private static string? SanitizeText(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        StringBuilder builder = new(maxLength);
        foreach (char character in value)
        {
            if (char.IsControl(character))
            {
                continue;
            }

            builder.Append(character);
        }

        string trimmed = builder.ToString().Trim();
        if (trimmed.Length == 0)
        {
            return null;
        }

        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }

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

    private static BridgeResponse Json<TPayload>(int status, TPayload payload, JsonTypeInfo<TPayload> typeInfo)
        => new(status, JsonContentType, JsonSerializer.Serialize(payload, typeInfo));

    private static BridgeResponse Error(int status, string message)
        => Json(
            status,
            new QuotaBridgeErrorResponse { Error = message },
            BridgeJsonContext.Default.QuotaBridgeErrorResponse);

    private static BridgeResponse MethodNotAllowed(string allow)
        => new(
            405,
            JsonContentType,
            JsonSerializer.Serialize(
                new QuotaBridgeErrorResponse { Error = $"该接口只接受 {allow} 请求。" },
                BridgeJsonContext.Default.QuotaBridgeErrorResponse),
            null,
            allow);

    private static T DeserializeOrThrow<T>(byte[] body, JsonTypeInfo<T> typeInfo)
        where T : class
    {
        T? value;

        try
        {
            value = JsonSerializer.Deserialize(body, typeInfo);
        }
        catch (JsonException)
        {
            throw new BridgeRequestException(400, "请求正文不是合法的 JSON。");
        }

        return value ?? throw new BridgeRequestException(400, "请求正文为空。");
    }

    private sealed record BridgeResponse(
        int StatusCode,
        string ContentType,
        string Body,
        string? ContentSecurityPolicy = null,
        string? Allow = null,
        string? FrameOptions = null);

    private sealed record BridgeRequest(
        string Method,
        string Path,
        string Query,
        Dictionary<string, string> Headers,
        byte[] Body)
    {
        public string? Header(string name) => Headers.TryGetValue(name, out string? value) ? value : null;
    }

    private sealed class RequestTrace
    {
        public string Method { get; set; } = "-";

        public string Path { get; set; } = "-";

        public int BodyBytes { get; set; }

        public string? ClientLabel { get; set; }
    }

    private sealed class BridgeRequestException : Exception
    {
        public BridgeRequestException(int statusCode, string message)
            : base(message)
        {
            StatusCode = statusCode;
        }

        public int StatusCode { get; }
    }
}
