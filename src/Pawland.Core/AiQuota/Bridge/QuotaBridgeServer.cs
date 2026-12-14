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
        AiQuotaProviderKind.WorkBuddy,
        AiQuotaProviderKind.DeepSeekWeb,
    ];

    private const string LogScope = "quota/bridge";

    private const string JsonContentType = "application/json; charset=utf-8";

    private const string HtmlContentType = "text/html; charset=utf-8";

    private const string PageSecurityPolicy =
        "default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";

    private const int MaxPairingCodeDisplayLength = 128;

    private const int MaxScriptVersionLength = 32;

    private const int MaxRequestLineLength = 2048;

    private const int MaxAccountIdLength = 64;

    private static readonly TimeSpan ManualDispatchLease = TimeSpan.FromMinutes(3);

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

    private readonly ConcurrentDictionary<AiQuotaProviderKind, SyncStamp> _syncStamps = new();

    // 「立即刷新」排队的手动来源与入队时刻；派发时消费，正常摄入时同样清除。
    private readonly ConcurrentDictionary<AiQuotaProviderKind, DateTimeOffset> _manualQueue = new();

    // 已派发、脚本尚未回传结果的时刻，仅用于界面判断等待状态。
    private readonly ConcurrentDictionary<AiQuotaProviderKind, DateTimeOffset> _manualDispatchedAt = new();

    // 队列轮转位：排序键取「上次同步」与「上次派发」中的较晚者。脚本未回传时派发即让位，队列才能继续轮转。
    private readonly ConcurrentDictionary<AiQuotaProviderKind, DateTimeOffset> _lastDispatchedAt = new();

    // 全局最近一次常规任务派发时刻（UtcTicks，0 表示尚未派发）：常规任务之间至少间隔一个更新周期，
    // 否则脚本每 15 秒轮询都会额外派发站点刷新；手动队列不受此门控。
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
        Func<DateTimeOffset>? clock = null)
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
    }

    public event EventHandler<QuotaBridgeSnapshotEventArgs>? SnapshotIngested;

    public event EventHandler? Paired;

    public event EventHandler? PlanChecked;

    public bool IsRunning => Volatile.Read(ref _listener) is not null;

    public int BoundPort => Volatile.Read(ref _boundPort);

    public string? FailureReason => Volatile.Read(ref _failureReason);

    public DateTimeOffset? LastSyncAt => _state.LastSyncAt;

    public string? LastScriptVersion => _state.LastScriptVersion;

    public AiQuotaProviderKind? LastSyncedProvider => _state.LastSyncedProvider;

    public DateTimeOffset? LastPlanCheckAt => _state.LastPlanCheckAt;

    public int? ScriptPollIntervalSeconds => _state.ScriptPollIntervalSeconds;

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

    public void ClearRefreshQueue()
    {
        _manualQueue.Clear();
        _manualDispatchedAt.Clear();
    }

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

    public bool IsRefreshAwaitingPlan(AiQuotaProviderKind kind)
        => IsRunning && IsWebProvider(kind) && _manualQueue.ContainsKey(kind);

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
        Raise(Paired);

        return Json(200, response, BridgeJsonContext.Default.QuotaBridgePairResponse);
    }

    private BridgeResponse HandleSettings()
        => new(
            200,
            HtmlContentType,
            QuotaBridgePages.BuildSettings(BoundPort),
            PageSecurityPolicy,
            FrameOptions: "DENY");

    private BridgeResponse HandleAccounts(BridgeRequest request)
    {
        if (RejectUnauthorized(request, "账号清单") is BridgeResponse unauthorized)
        {
            return unauthorized;
        }

        // 脚本修改轮询间隔或版本后经此处上报：账号清单为只读端点，不触发计划检查的派发逻辑。
        if (RememberScriptClient(
            request.Header(QuotaBridgeProtocol.PollSecondsHeaderName),
            request.Header(QuotaBridgeProtocol.ScriptVersionHeaderName)))
        {
            Raise(PlanChecked);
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

    private BridgeResponse HandlePlan(BridgeRequest request)
    {
        if (RejectUnauthorized(request, "计划") is BridgeResponse unauthorized)
        {
            return unauthorized;
        }

        DateTimeOffset now = _clock();
        RememberScriptClient(
            request.Header(QuotaBridgeProtocol.PollSecondsHeaderName),
            request.Header(QuotaBridgeProtocol.ScriptVersionHeaderName));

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

        // 常规任务：仅在门控开放且来源已过冷却期时选取；手动队列不参与此处优先级，只在后段追加。
        foreach (AiQuotaProviderKind kind in WebProviderKinds)
        {
            if (!_capsules.IsEnabled(kind))
            {
                continue;
            }

            enabledCount++;

            _syncStamps.TryGetValue(kind, out SyncStamp? stamp);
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
                // 派发即记账：无论脚本是否回传，都不影响下一轮轮转与下次门控计算。
                tasks.Add(regular);
                _lastDispatchedAt[regularKind] = now;
            }
            else
            {
                // 并发请求抢先派发常规任务：本轮让位，避免同一间隔内派发多条。
                regular = null;
                regularLostRace = true;
            }
        }

        // 手动任务按入队顺序追加。常规任务已覆盖同一来源时跳过下发，但仍消费标记。
        int manualCount = 0;
        foreach (AiQuotaProviderKind kind in PendingManualKinds())
        {
            _manualQueue.TryRemove(kind, out _);
            _manualDispatchedAt.TryRemove(kind, out _);

            if (!_capsules.IsEnabled(kind))
            {
                continue;
            }

            if (regular is not null && kind == regularKind)
            {
                _manualDispatchedAt[kind] = now;
                continue;
            }

            _syncStamps.TryGetValue(kind, out SyncStamp? stamp);
            DateTimeOffset? lastSyncAt = ResolveLastSyncAt(kind, stamp);

            tasks.Add(BuildPlanTask(kind, stamp, lastSyncAt, refreshIntervalSeconds, now, manual: true));
            _lastDispatchedAt[kind] = now;
            _manualDispatchedAt[kind] = now;
            manualCount++;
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

    private BridgeResponse HandleIngest(BridgeRequest request)
    {
        if (RejectUnauthorized(request, "摄入") is BridgeResponse unauthorized)
        {
            return unauthorized;
        }

        QuotaBridgeIngestRequest ingest = DeserializeOrThrow(request.Body, BridgeJsonContext.Default.QuotaBridgeIngestRequest);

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

        AiQuotaIngestResult applied = _capsules.IngestSnapshot(result.Snapshot);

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

        // 仅记录真正生效的摄入（含生效的失败快照）：未生效（来源已关闭）若记账，重新启用后会被误判为未到期；
        // 失败快照同样记账并清除强制刷新标记，避免 401 来源高频重试。
        RecordSync(result.Provider, ingest.AccountId, now);

        RecordIngest(
            request.Header(QuotaBridgeProtocol.PollSecondsHeaderName),
            now,
            scriptVersion,
            applied.Snapshot.Provider);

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

    private BridgeResponse? RejectUnauthorized(BridgeRequest request, string subject)
    {
        if (_auth.TryValidateToken(request.Header(QuotaBridgeProtocol.TokenHeaderName)))
        {
            return null;
        }

        _log?.Write(_clock(), LogLevel.Warning, LogScope, $"{subject}请求被拒：配对令牌无效或已失效，脚本需要重新配对。");
        return Error(401, "配对令牌无效或已失效，请重新配对。");
    }

    private bool RememberScriptClient(string? pollSecondsRaw, string? scriptVersionRaw)
    {
        bool hasPoll = QuotaBridgeProtocol.TryParsePollIntervalSeconds(pollSecondsRaw, out int seconds);
        string? scriptVersion = SanitizeScriptVersion(scriptVersionRaw);

        if (!hasPoll && scriptVersion is null)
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

    private bool TryClaimRegularSlot(long observedTicks, DateTimeOffset now, TimeSpan interval)
    {
        long claimed = now.UtcTicks;

        if (observedTicks != 0 && claimed - observedTicks < interval.Ticks)
        {
            return false;
        }

        return Interlocked.CompareExchange(ref _lastRegularDispatchedTicks, claimed, observedTicks) == observedTicks;
    }

    private AiQuotaProviderKind[] PendingManualKinds()
        => [.. _manualQueue
            .OrderBy(pair => pair.Value)
            .ThenBy(pair => Array.IndexOf(WebProviderKinds, pair.Key))
            .Select(pair => pair.Key)];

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

    private DateTimeOffset QueueRank(AiQuotaProviderKind kind, DateTimeOffset? lastSyncAt)
    {
        DateTimeOffset rank = lastSyncAt ?? DateTimeOffset.MinValue;

        if (_lastDispatchedAt.TryGetValue(kind, out DateTimeOffset dispatched) && dispatched > rank)
        {
            rank = dispatched;
        }

        return rank;
    }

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

    private static bool IsWebProvider(AiQuotaProviderKind kind) => Array.IndexOf(WebProviderKinds, kind) >= 0;

    private static string NormalizeAccountId(string? accountId)
    {
        string trimmed = accountId?.Trim() ?? string.Empty;

        if (trimmed.Length == 0)
        {
            return QuotaBridgeProtocol.DefaultAccountId;
        }

        return trimmed.Length > MaxAccountIdLength ? trimmed[..MaxAccountIdLength] : trimmed;
    }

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

    private sealed record SyncStamp(DateTimeOffset At, string AccountId);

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
