using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Pawland.Core.AiQuota;
using Pawland.Core.AiQuota.Bridge;
using Pawland.Core.Capsules;
using Pawland.Core.Settings;

namespace Pawland.Tests;

/// <summary>
/// 本地回环桥接服务的真实环回测试（ADR-0008）：<c>port = 0</c> 由系统分配端口，
/// 用真实 <c>127.0.0.1</c> 连接覆盖健康检查、配对、摄入、上限与安全边界。
/// </summary>
public sealed class QuotaBridgeServerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 10, 0, 0, TimeSpan.FromHours(8));

    private const string GeminiBody =
        """
        )]}'
        [{"data":{"viewer":{"rpcs":{"getUsageInfo":{"subscriptionTier":"TIER1","pools":[
          {"poolId":"GXU_FIVE_HOURLY","gxu":{"percentageUsed":0.36,"windowRefreshesAt":"2026-12-04T07:36:00Z"}},
          {"poolId":"GXU_WEEKLY","gxu":{"percentageUsed":0.08,"windowRefreshesAt":"2026-12-08T05:36:00Z"}}
        ]}}}}}]
        """;

    [Fact]
    public async Task Health_IsUnauthenticatedAndReportsPairingState()
    {
        await using Host host = await Host.StartAsync();
        Assert.True(host.Server.IsRunning);
        Assert.True(host.Server.BoundPort > 0);
        Assert.Null(host.Server.FailureReason);

        using HttpResponseMessage response = await host.Client.GetAsync("/v1/bridge/health", TestRuntime.Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);

        using JsonDocument document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(TestRuntime.Token));
        Assert.Equal("pawland", document.RootElement.GetProperty("app").GetString());
        Assert.Equal(3, QuotaBridgeProtocol.Version);
        Assert.Equal(QuotaBridgeProtocol.Version, document.RootElement.GetProperty("protocol").GetInt32());
        Assert.False(document.RootElement.GetProperty("paired").GetBoolean());

        // 健康检查不能暴露任何令牌或账号字段。
        Assert.False(document.RootElement.TryGetProperty("token", out _));
        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task PairPage_IsSelfContainedHtmlWithNoStoreAndCsp()
    {
        await using Host host = await Host.StartAsync();

        using HttpResponseMessage response = await host.Client.GetAsync("/pair", TestRuntime.Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("utf-8", response.Content.Headers.ContentType?.CharSet);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.True(response.Headers.TryGetValues("Content-Security-Policy", out IEnumerable<string>? policy));
        string csp = policy!.Single();
        Assert.Contains("default-src 'none'", csp, StringComparison.Ordinal);
        Assert.DoesNotContain("img-src", csp, StringComparison.Ordinal);
        Assert.DoesNotContain("script-src", csp, StringComparison.Ordinal);

        string html = await response.Content.ReadAsStringAsync(TestRuntime.Token);
        Assert.Contains("未收到配对码", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task PairPage_UsesTampermonkeyWordingAndBilibiliSample()
    {
        await using Host host = await Host.StartAsync();

        using HttpResponseMessage response = await host.Client.GetAsync("/pair", TestRuntime.Token);
        string html = await response.Content.ReadAsStringAsync(TestRuntime.Token);

        // 官方译名、常驻网页示例与加密文案统一：用户可见文案不再出现「油猴」、抖音或 DPAPI。
        Assert.Contains("篡改猴", html, StringComparison.Ordinal);
        Assert.Contains("https://www.bilibili.com/*", html, StringComparison.Ordinal);
        Assert.Contains("Windows 本地加密", html, StringComparison.Ordinal);
        Assert.DoesNotContain("油猴", html, StringComparison.Ordinal);
        Assert.DoesNotContain("douyin", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DPAPI", html, StringComparison.OrdinalIgnoreCase);

        Assert.Contains("管理面板", html, StringComparison.Ordinal);
        Assert.Contains("「设置」页签", html, StringComparison.Ordinal);
        Assert.Contains("「包括/排除 → 用户匹配」", html, StringComparison.Ordinal);
        Assert.DoesNotContain("篡改猴扩展「设置", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PairPage_EscapesCodeFromQuery()
    {
        await using Host host = await Host.StartAsync();
        const string payload = "%3Cscript%3Ealert(1)%3C%2Fscript%3E";

        using HttpResponseMessage response = await host.Client.GetAsync($"/pair?code={payload}", TestRuntime.Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        string html = await response.Content.ReadAsStringAsync(TestRuntime.Token);
        Assert.DoesNotContain("<script>", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("&lt;script&gt;", html, StringComparison.Ordinal);
        Assert.Contains("alert(1)", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PairPage_WithActiveCode_ShowsCode()
    {
        await using Host host = await Host.StartAsync();
        string code = host.Auth.IssuePairingCode(QuotaBridgeAuth.DefaultPairingCodeLifetime);

        using HttpResponseMessage response = await host.Client.GetAsync($"/pair?code={code}", TestRuntime.Token);

        string html = await response.Content.ReadAsStringAsync(TestRuntime.Token);
        Assert.Contains(code, html, StringComparison.Ordinal);
        Assert.Contains("配对码有效", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Pair_ExchangesCodeOnceAndReturnsToken()
    {
        await using Host host = await Host.StartAsync();
        string code = host.Auth.IssuePairingCode(QuotaBridgeAuth.DefaultPairingCodeLifetime);

        using HttpResponseMessage first = await host.PostPairAsync(code);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        using JsonDocument document = JsonDocument.Parse(await first.Content.ReadAsStringAsync(TestRuntime.Token));
        string token = document.RootElement.GetProperty("token").GetString()!;
        Assert.Equal(43, token.Length);
        Assert.Equal(host.Server.BoundPort, document.RootElement.GetProperty("port").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(document.RootElement.GetProperty("appVersion").GetString()));
        Assert.True(host.Auth.IsPaired);

        using HttpResponseMessage second = await host.PostPairAsync(code);
        Assert.Equal(HttpStatusCode.Unauthorized, second.StatusCode);
    }

    [Fact]
    public async Task Pair_WrongCodeReturns401()
    {
        await using Host host = await Host.StartAsync();
        host.Auth.IssuePairingCode(QuotaBridgeAuth.DefaultPairingCodeLifetime);

        using HttpResponseMessage response = await host.PostPairAsync("not-a-real-code");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.False(host.Auth.IsPaired);
    }

    [Fact]
    public async Task Pair_InvalidJsonReturns400()
    {
        await using Host host = await Host.StartAsync();

        using var content = new StringContent("{", Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await host.Client.PostAsync("/v1/bridge/pair", content, TestRuntime.Token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Ingest_WithoutOrWithWrongTokenReturns401()
    {
        await using Host host = await Host.StartAsync();

        using HttpResponseMessage missing = await host.PostIngestAsync(
            new QuotaBridgeIngestRequest { Provider = "GeminiWeb", Body = GeminiBody },
            token: null);
        Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);

        using HttpResponseMessage wrong = await host.PostIngestAsync(
            new QuotaBridgeIngestRequest { Provider = "GeminiWeb", Body = GeminiBody },
            token: "wrong-token");
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);

        Assert.Null(host.Capsules.FindSnapshot(AiQuotaProviderKind.GeminiWeb));
    }

    [Fact]
    public async Task Ingest_WithToken_UpdatesCapsuleCacheAndState()
    {
        await using Host host = await Host.StartAsync();
        string token = await host.PairAsync();
        var notified = new List<QuotaBridgeSnapshotEventArgs>();
        host.Server.SnapshotIngested += (_, args) => notified.Add(args);

        using HttpResponseMessage response = await host.PostIngestAsync(
            new QuotaBridgeIngestRequest
            {
                Provider = "GeminiWeb",
                Body = GeminiBody,
                ScriptVersion = "1.4.0",
                AccountHint = "demo.user@gmail.com",
            },
            token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestRuntime.Token));
        Assert.True(document.RootElement.GetProperty("accepted").GetBoolean());
        Assert.True(document.RootElement.GetProperty("succeeded").GetBoolean());
        Assert.Equal("GeminiWeb", document.RootElement.GetProperty("provider").GetString());

        AiQuotaSnapshot snapshot = Assert.IsType<AiQuotaSnapshot>(
            host.Capsules.FindSnapshot(AiQuotaProviderKind.GeminiWeb));
        Assert.Equal(2, snapshot.Windows.Count);
        Assert.Equal(64.0, snapshot.Windows[0].RemainingPercent!.Value, 6);

        Assert.Equal(AiQuotaProviderKind.GeminiWeb, host.Server.LastSyncedProvider);
        Assert.Equal("1.4.0", host.Server.LastScriptVersion);
        Assert.NotNull(host.Server.LastSyncAt);

        QuotaBridgeSnapshotEventArgs args = Assert.Single(notified);
        Assert.Same(snapshot, args.Snapshot);
        Assert.Equal("1.4.0", args.State.LastScriptVersion);

        // 缓存落盘，重启后能回退到这次结果。
        Assert.NotNull(host.LoadCache()?.Find(AiQuotaProviderKind.GeminiWeb));
    }

    [Fact]
    public async Task Ingest_FailureAfterSuccess_EventCarriesMergedStaleSnapshot()
    {
        await using Host host = await Host.StartAsync();
        string token = await host.PairAsync();
        var notified = new List<QuotaBridgeSnapshotEventArgs>();
        host.Server.SnapshotIngested += (_, args) => notified.Add(args);

        using HttpResponseMessage success = await host.PostIngestAsync(
            new QuotaBridgeIngestRequest { Provider = "GeminiWeb", Body = GeminiBody },
            token);
        Assert.Equal(HttpStatusCode.OK, success.StatusCode);

        DateTimeOffset firstFetchedAt = host.Capsules.FindSnapshot(AiQuotaProviderKind.GeminiWeb)!.FetchedAt;

        using HttpResponseMessage failure = await host.PostIngestAsync(
            new QuotaBridgeIngestRequest { Provider = "GeminiWeb", StatusCode = 401 },
            token);
        Assert.Equal(HttpStatusCode.OK, failure.StatusCode);

        Assert.Equal(2, notified.Count);
        AiQuotaSnapshot failed = notified[1].Snapshot;

        // 派发给宿主的必须是合并后的生效快照：保留历史窗口与原始时刻，并标记过期。
        Assert.True(failed.IsStale);
        Assert.Equal(firstFetchedAt, failed.FetchedAt);
        Assert.Equal(2, failed.Windows.Count);
        Assert.Contains("重新登录", failed.ErrorMessage!, StringComparison.Ordinal);
        Assert.Same(host.Capsules.FindSnapshot(AiQuotaProviderKind.GeminiWeb), failed);
    }

    [Fact]
    public async Task Ingest_UnknownProviderReturns400()
    {
        await using Host host = await Host.StartAsync();
        string token = await host.PairAsync();

        using HttpResponseMessage response = await host.PostIngestAsync(
            new QuotaBridgeIngestRequest { Provider = "ClaudeWeb", Body = "{}" },
            token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestRuntime.Token));
        Assert.False(document.RootElement.GetProperty("accepted").GetBoolean());
        Assert.Contains("ClaudeWeb", document.RootElement.GetProperty("message").GetString()!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ingest_DisabledSourceIsAcceptedButNotApplied()
    {
        await using Host host = await Host.StartAsync();
        string token = await host.PairAsync();
        host.Settings.GeminiWebEnabled = false;

        using HttpResponseMessage response = await host.PostIngestAsync(
            new QuotaBridgeIngestRequest { Provider = "GeminiWeb", Body = GeminiBody },
            token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestRuntime.Token));
        Assert.True(document.RootElement.GetProperty("accepted").GetBoolean());
        Assert.False(document.RootElement.GetProperty("succeeded").GetBoolean());
        Assert.Contains("「模型用量」中启用", document.RootElement.GetProperty("message").GetString()!, StringComparison.Ordinal);
        Assert.Null(host.Capsules.FindSnapshot(AiQuotaProviderKind.GeminiWeb));
    }

    [Fact]
    public async Task Ingest_OversizedBodyReturns413()
    {
        await using Host host = await Host.StartAsync();

        string response = await SendRawAsync(
            host.Server.BoundPort,
            $"POST /v1/bridge/ingest HTTP/1.1\r\nHost: 127.0.0.1\r\nContent-Type: application/json\r\n" +
            $"Content-Length: {QuotaBridgeServer.MaxBodyBytes + 1}\r\n\r\n");

        Assert.StartsWith("HTTP/1.1 413", response, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Request_OversizedHeadersReturn413()
    {
        await using Host host = await Host.StartAsync();
        string padding = new('a', QuotaBridgeServer.MaxHeaderBytes + 64);

        string response = await SendRawAsync(
            host.Server.BoundPort,
            $"GET /v1/bridge/health HTTP/1.1\r\nHost: 127.0.0.1\r\nX-Pad: {padding}\r\n\r\n");

        Assert.StartsWith("HTTP/1.1 413", response, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PairPage_StaleCodeIsReportedAsExpired()
    {
        await using Host host = await Host.StartAsync();
        string staleCode = host.Auth.IssuePairingCode(QuotaBridgeAuth.DefaultPairingCodeLifetime);
        string activeCode = host.Auth.IssuePairingCode(QuotaBridgeAuth.DefaultPairingCodeLifetime);

        using HttpResponseMessage stale = await host.Client.GetAsync($"/pair?code={staleCode}", TestRuntime.Token);
        string staleHtml = await stale.Content.ReadAsStringAsync(TestRuntime.Token);
        Assert.Contains("配对码已失效", staleHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("配对码有效", staleHtml, StringComparison.Ordinal);

        using HttpResponseMessage active = await host.Client.GetAsync($"/pair?code={activeCode}", TestRuntime.Token);
        string activeHtml = await active.Content.ReadAsStringAsync(TestRuntime.Token);
        Assert.Contains("配对码有效", activeHtml, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NearLimitHeaders_WithBody_AreStillAccepted()
    {
        await using Host host = await Host.StartAsync();
        string code = host.Auth.IssuePairingCode(QuotaBridgeAuth.DefaultPairingCodeLifetime);
        string body = JsonSerializer.Serialize(
            new QuotaBridgePairRequest { Code = code },
            BridgeJsonContext.Default.QuotaBridgePairRequest);
        int bodyLength = Encoding.UTF8.GetByteCount(body);

        // 请求头接近 16 KiB 上限、正文紧随其后：正文长度不能被算进「请求头超出上限」。
        string padding = new('a', 16000);

        string response = await SendRawAsync(
            host.Server.BoundPort,
            $"POST /v1/bridge/pair HTTP/1.1\r\nHost: 127.0.0.1\r\nContent-Type: application/json\r\n" +
            $"X-Pad: {padding}\r\nContent-Length: {bodyLength}\r\n\r\n{body}");

        Assert.StartsWith("HTTP/1.1 200", response, StringComparison.Ordinal);
        Assert.True(host.Auth.IsPaired);
    }

    [Fact]
    public async Task UnknownPathReturns404AndWrongMethodReturns405()
    {
        await using Host host = await Host.StartAsync();

        using HttpResponseMessage missing = await host.Client.GetAsync("/v1/bridge/unknown", TestRuntime.Token);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        using HttpResponseMessage wrongMethod = await host.Client.GetAsync("/v1/bridge/ingest", TestRuntime.Token);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, wrongMethod.StatusCode);
        Assert.Equal("POST", wrongMethod.Content.Headers.Allow.Single());
    }

    [Fact]
    public async Task InvalidHostHeader_Returns403()
    {
        await using Host host = await Host.StartAsync();

        string response = await SendRawAsync(
            host.Server.BoundPort,
            "GET /v1/bridge/health HTTP/1.1\r\nHost: evil.example\r\n\r\n");

        Assert.StartsWith("HTTP/1.1 403", response, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PairEndpoint_NonJsonContentType_Returns415()
    {
        await using Host host = await Host.StartAsync();
        string code = host.Auth.IssuePairingCode(QuotaBridgeAuth.DefaultPairingCodeLifetime);
        using var content = new StringContent($"{{\"code\":\"{code}\"}}", Encoding.UTF8, "text/plain");

        using HttpResponseMessage response = await host.Client.PostAsync("/v1/bridge/pair", content, TestRuntime.Token);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
    }

    [Fact]
    public async Task PairPage_SetsFrameOptionsDeny()
    {
        await using Host host = await Host.StartAsync();

        using HttpResponseMessage response = await host.Client.GetAsync("/pair", TestRuntime.Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
    }

    [Fact]
    public async Task ConflictingContentLengthHeaders_Returns400()
    {
        await using Host host = await Host.StartAsync();

        string response = await SendRawAsync(
            host.Server.BoundPort,
            "POST /v1/bridge/pair HTTP/1.1\r\nHost: 127.0.0.1\r\nContent-Type: application/json\r\n" +
            "Content-Length: 2\r\nContent-Length: 5\r\n\r\n{}");

        Assert.StartsWith("HTTP/1.1 400", response, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DuplicateHostHeader_Returns400()
    {
        await using Host host = await Host.StartAsync();

        string response = await SendRawAsync(
            host.Server.BoundPort,
            "GET /v1/bridge/health HTTP/1.1\r\nHost: 127.0.0.1\r\nHost: evil.example\r\n\r\n");

        Assert.StartsWith("HTTP/1.1 400", response, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Preflight_IsNotAllowedAndNeverGetsCorsHeaders()
    {
        await using Host host = await Host.StartAsync();

        using var request = new HttpRequestMessage(HttpMethod.Options, "/v1/bridge/ingest");
        request.Headers.TryAddWithoutValidation("Origin", "https://evil.test");
        request.Headers.TryAddWithoutValidation("Access-Control-Request-Method", "POST");

        using HttpResponseMessage response = await host.Client.SendAsync(request, TestRuntime.Token);

        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
        Assert.False(response.Headers.Contains("Access-Control-Allow-Methods"));
        Assert.False(response.Headers.Contains("Access-Control-Allow-Headers"));
    }

    [Fact]
    public async Task Start_WhenPortTaken_FailsWithoutThrowingAndPortIsReleasedOnDispose()
    {
        await using Host host = await Host.StartAsync();
        int takenPort = host.Server.BoundPort;

        var second = new QuotaBridgeServer(host.Auth, new UserscriptQuotaIngestor(), host.Capsules, takenPort);

        try
        {
            Assert.False(second.Start());
            Assert.False(second.IsRunning);
            Assert.NotNull(second.FailureReason);
            Assert.Contains(takenPort.ToString(System.Globalization.CultureInfo.InvariantCulture), second.FailureReason!, StringComparison.Ordinal);
        }
        finally
        {
            await second.DisposeAsync();
        }

        // 第一个实例释放后端口应立即可用。
        await host.Server.DisposeAsync();
        Assert.False(host.Server.IsRunning);

        var third = new QuotaBridgeServer(host.Auth, new UserscriptQuotaIngestor(), host.Capsules, takenPort);

        try
        {
            Assert.True(third.Start());
            Assert.Equal(takenPort, third.BoundPort);
        }
        finally
        {
            await third.DisposeAsync();
        }
    }

    [Fact]
    public async Task Dispose_IsIdempotentAndStopsAccepting()
    {
        Host host = await Host.StartAsync();

        await host.Server.DisposeAsync();
        await host.Server.DisposeAsync();
        Assert.False(host.Server.IsRunning);
        Assert.Equal(0, host.Server.BoundPort);

        // 停止后不会再接受新连接。
        await Assert.ThrowsAnyAsync<Exception>(() => host.Client.GetAsync("/v1/bridge/health", TestRuntime.Token));

        await host.DisposeAsync();
    }

    [Fact]
    public void Constructor_RejectsPrivilegedPort()
    {
        var auth = new QuotaBridgeAuth(new InMemorySecretStore());
        var capsules = new AiQuotaCapsuleService(new AiQuotaSettings(), [], new JsonFileCache<AiQuotaCacheState>(
            Path.Combine(Path.GetTempPath(), "PawlandTests", Guid.NewGuid().ToString("N"), "cache.json"),
            CapsulesJsonContext.Default.AiQuotaCacheState));

        Assert.Throws<ArgumentOutOfRangeException>(
            () => new QuotaBridgeServer(auth, new UserscriptQuotaIngestor(), capsules, 80));
    }

    [Fact]
    public async Task Start_WhenPortAlreadyInUse_SanitizesFailureReasonWithoutSocketDetails()
    {
        await using Host host = await Host.StartAsync();
        using var duplicate = new QuotaBridgeServer(
            new QuotaBridgeAuth(new InMemorySecretStore()),
            new UserscriptQuotaIngestor(),
            host.Capsules,
            port: host.Server.BoundPort,
            clock: () => Now);

        Assert.False(duplicate.Start());
        Assert.NotNull(duplicate.FailureReason);
        Assert.Contains("端口已被其他程序占用", duplicate.FailureReason!, StringComparison.Ordinal);
        Assert.DoesNotContain("AddressAlreadyInUse", duplicate.FailureReason!, StringComparison.Ordinal);
        Assert.DoesNotContain("SocketException", duplicate.FailureReason!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Plan_RecordsHeartbeatPollIntervalAndScriptVersion()
    {
        await using Host host = await Host.StartAsync();
        string token = await host.PairAsync();

        using var request = new HttpRequestMessage(HttpMethod.Get, "/v1/bridge/plan");
        request.Headers.TryAddWithoutValidation(QuotaBridgeProtocol.TokenHeaderName, token);
        request.Headers.TryAddWithoutValidation(QuotaBridgeProtocol.PollSecondsHeaderName, "45");
        request.Headers.TryAddWithoutValidation(QuotaBridgeProtocol.ScriptVersionHeaderName, "0.3.3");

        using HttpResponseMessage response = await host.Client.SendAsync(request, TestRuntime.Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(Now, host.Server.LastPlanCheckAt);
        Assert.Equal(45, host.Server.ScriptPollIntervalSeconds);
        Assert.Equal("0.3.3", host.Server.LastScriptVersion);
    }

    /// <summary>将原始 HTTP 报文写入回环端口，返回服务端响应正文。</summary>
    /// <param name="port">服务端端口。</param>
    /// <param name="request">原始请求文本。</param>
    private static async Task<string> SendRawAsync(int port, string request)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port, TestRuntime.Token);

        using NetworkStream stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(request), TestRuntime.Token);

        using var reader = new StreamReader(stream, Encoding.UTF8);
        return await reader.ReadToEndAsync(TestRuntime.Token);
    }

    /// <summary>一套独立运行的测试宿主：临时缓存目录、真实服务端与直连客户端。</summary>
    private sealed class Host : IAsyncDisposable
    {
        private readonly string _directory;

        private Host(string directory, QuotaBridgeServer server, AiQuotaCapsuleService capsules, QuotaBridgeAuth auth, AiQuotaSettings settings, HttpClient client)
        {
            _directory = directory;
            Server = server;
            Capsules = capsules;
            Auth = auth;
            Settings = settings;
            Client = client;
        }

        public QuotaBridgeServer Server { get; }

        public AiQuotaCapsuleService Capsules { get; }

        public QuotaBridgeAuth Auth { get; }

        public AiQuotaSettings Settings { get; }

        public HttpClient Client { get; }

        /// <summary>起一套服务：端口 0 由系统分配，客户端强制直连、不走系统代理。</summary>
        public static Task<Host> StartAsync()
        {
            string directory = Path.Combine(Path.GetTempPath(), "PawlandTests", Guid.NewGuid().ToString("N"));
            string cachePath = Path.Combine(directory, "ai-quota-cache.json");

            var settings = new AiQuotaSettings { GeminiWebEnabled = true };
            var provider = new FakeAiQuotaProvider(AiQuotaProviderKind.GeminiWeb, "Gemini");
            var capsules = new AiQuotaCapsuleService(
                settings,
                [provider],
                new JsonFileCache<AiQuotaCacheState>(cachePath, CapsulesJsonContext.Default.AiQuotaCacheState),
                () => Now);

            var auth = new QuotaBridgeAuth(new InMemorySecretStore(), () => Now);
            var server = new QuotaBridgeServer(auth, new UserscriptQuotaIngestor(), capsules, port: 0, clock: () => Now);

            if (!server.Start())
            {
                throw new InvalidOperationException($"测试用的桥接服务未能启动：{server.FailureReason}");
            }

            var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false };
            var client = new HttpClient(handler)
            {
                BaseAddress = new Uri($"http://127.0.0.1:{server.BoundPort}"),
                Timeout = TimeSpan.FromSeconds(15),
            };

            return Task.FromResult(new Host(directory, server, capsules, auth, settings, client));
        }

        /// <summary>走一次性配对码拿到持久令牌，模拟脚本侧配对。</summary>
        public async Task<string> PairAsync()
        {
            string code = Auth.IssuePairingCode(QuotaBridgeAuth.DefaultPairingCodeLifetime);

            using HttpResponseMessage response = await PostPairAsync(code);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestRuntime.Token));
            return document.RootElement.GetProperty("token").GetString()!;
        }

        public async Task<HttpResponseMessage> PostPairAsync(string code)
        {
            using var content = new StringContent(
                JsonSerializer.Serialize(
                    new QuotaBridgePairRequest { Code = code, ScriptVersion = "1.4.0" },
                    BridgeJsonContext.Default.QuotaBridgePairRequest),
                Encoding.UTF8,
                "application/json");

            return await Client.PostAsync("/v1/bridge/pair", content, TestRuntime.Token).ConfigureAwait(false);
        }

        public async Task<HttpResponseMessage> PostIngestAsync(QuotaBridgeIngestRequest request, string? token)
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, "/v1/bridge/ingest")
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(request, BridgeJsonContext.Default.QuotaBridgeIngestRequest),
                    Encoding.UTF8,
                    "application/json"),
            };

            if (token is not null)
            {
                message.Headers.TryAddWithoutValidation(QuotaBridgeProtocol.TokenHeaderName, token);
            }

            return await Client.SendAsync(message, TestRuntime.Token).ConfigureAwait(false);
        }

        /// <summary>直接读缓存文件，验证桥接服务确实把成功快照落盘。</summary>
        public AiQuotaCacheState? LoadCache()
            => new JsonFileCache<AiQuotaCacheState>(
                Path.Combine(_directory, "ai-quota-cache.json"),
                CapsulesJsonContext.Default.AiQuotaCacheState).Load();

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Server.DisposeAsync();

            try
            {
                if (Directory.Exists(_directory))
                {
                    Directory.Delete(_directory, recursive: true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 临时目录清理失败不影响测试结论。
            }
        }
    }
}
