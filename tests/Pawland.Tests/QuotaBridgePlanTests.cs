using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Pawland.Core.AiQuota;
using Pawland.Core.AiQuota.Bridge;
using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;
using Pawland.Core.Settings;

namespace Pawland.Tests;

/// <summary>
/// 服务端按需刷新计划端点（<c>GET /v1/bridge/plan</c>）的真实环回测试（ADR-0008）：
/// 覆盖鉴权、方法限制、来源过滤、到期口径与强制刷新标记的清除。
/// </summary>
public sealed class QuotaBridgePlanTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 4, 10, 0, 0, TimeSpan.FromHours(8));

    /// <summary>默认刷新间隔（5 分钟 = 300 秒），与 <see cref="AiQuotaSettings.DefaultRefreshIntervalMinutes"/> 一致。</summary>
    private static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(
        AiQuotaSettings.DefaultRefreshIntervalMinutes * 60);

    private const string GeminiBody =
        """
        )]}'
        [{"data":{"viewer":{"rpcs":{"getUsageInfo":{"subscriptionTier":"TIER1","pools":[
          {"poolId":"GXU_FIVE_HOURLY","gxu":{"percentageUsed":0.36,"windowRefreshesAt":"2026-12-04T07:36:00Z"}}
        ]}}}}}]
        """;

    [Fact]
    public async Task Plan_WithoutTokenOrWithWrongTokenReturns401()
    {
        await using PlanHost host = await PlanHost.StartAsync();

        using HttpResponseMessage missing = await host.GetPlanAsync(token: null);
        Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);

        using HttpResponseMessage wrong = await host.GetPlanAsync("wrong-token");
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);

        // 未授权时不泄露任何任务或来源信息。
        using JsonDocument document = JsonDocument.Parse(await wrong.Content.ReadAsStringAsync(TestRuntime.Token));
        Assert.False(document.RootElement.TryGetProperty("tasks", out _));
    }

    [Fact]
    public async Task Plan_NonGetMethodReturns405()
    {
        await using PlanHost host = await PlanHost.StartAsync();
        string token = await host.PairAsync();

        using var content = new StringContent("{}", Encoding.UTF8, "application/json");
        var request = new HttpRequestMessage(HttpMethod.Post, QuotaBridgeServer.PlanPath) { Content = content };
        request.Headers.TryAddWithoutValidation(QuotaBridgeProtocol.TokenHeaderName, token);

        using HttpResponseMessage response = await host.Client.SendAsync(request, TestRuntime.Token);

        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        Assert.Equal("GET", response.Content.Headers.Allow.Single());
    }

    [Fact]
    public async Task Plan_ReturnsOnlyEnabledWebSourcesWithoutCors()
    {
        await using PlanHost host = await PlanHost.StartAsync();
        string token = await host.PairAsync();

        // 只留 Gemini 与 WorkBuddy；Antigravity、DeepSeek 关闭，OpenCode Go 即使启用也不该出现。
        host.Settings.AntigravityWebEnabled = false;
        host.Settings.DeepSeekWebEnabled = false;
        host.Settings.OpenCodeGoEnabled = true;

        using HttpResponseMessage response = await host.GetPlanAsync(token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));

        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestRuntime.Token));
        JsonElement root = document.RootElement;

        Assert.Equal(QuotaBridgeProtocol.Version, root.GetProperty("protocol").GetInt32());
        Assert.Equal(QuotaBridgeProtocol.DefaultPollIntervalSeconds, root.GetProperty("pollIntervalSeconds").GetInt32());
        Assert.Equal(Start, root.GetProperty("serverTime").GetDateTimeOffset());

        string[] providers = [.. root.GetProperty("tasks").EnumerateArray()
            .Select(task => task.GetProperty("provider").GetString()!)];

        Assert.Equal(["GeminiWeb", "WorkBuddy"], providers);
        Assert.DoesNotContain("OpenCodeGo", providers);
        Assert.DoesNotContain("AntigravityWeb", providers);
        Assert.DoesNotContain("DeepSeekWeb", providers);

        // 计划里不能出现任何凭据或额度正文。
        string raw = root.GetRawText();
        Assert.DoesNotContain("token", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("cookie", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("body", raw, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Plan_FirstSyncIsDueWithoutLastSyncAt()
    {
        await using PlanHost host = await PlanHost.StartAsync();
        string token = await host.PairAsync();

        using HttpResponseMessage response = await host.GetPlanAsync(token);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestRuntime.Token));

        JsonElement task = FindTask(document.RootElement, AiQuotaProviderKind.GeminiWeb);

        Assert.True(task.GetProperty("due").GetBoolean());
        Assert.Equal(QuotaBridgeProtocol.DefaultAccountId, task.GetProperty("accountId").GetString());
        Assert.Equal(
            AiQuotaSettings.DefaultRefreshIntervalMinutes * 60,
            task.GetProperty("refreshIntervalSeconds").GetInt32());

        // 从未同步过：lastSyncAt 不出现，nextRefreshAt 就是服务端当前时刻。
        Assert.False(task.TryGetProperty("lastSyncAt", out _));
        Assert.Equal(Start, task.GetProperty("nextRefreshAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task Plan_AfterIngestIsNotDueUntilIntervalElapses()
    {
        await using PlanHost host = await PlanHost.StartAsync();
        string token = await host.PairAsync();

        using HttpResponseMessage ingest = await host.PostIngestAsync(
            new QuotaBridgeIngestRequest { Provider = "GeminiWeb", Body = GeminiBody },
            token);
        Assert.Equal(HttpStatusCode.OK, ingest.StatusCode);

        JsonElement synced = await host.ReadTaskAsync(token, AiQuotaProviderKind.GeminiWeb);
        Assert.False(synced.GetProperty("due").GetBoolean());
        Assert.Equal(Start, synced.GetProperty("lastSyncAt").GetDateTimeOffset());
        Assert.Equal(Start + DefaultInterval, synced.GetProperty("nextRefreshAt").GetDateTimeOffset());

        // 差一秒仍未到期，到点即到期。
        host.Advance(DefaultInterval - TimeSpan.FromSeconds(1));
        Assert.False((await host.ReadTaskAsync(token, AiQuotaProviderKind.GeminiWeb)).GetProperty("due").GetBoolean());

        host.Advance(TimeSpan.FromSeconds(1));
        Assert.True((await host.ReadTaskAsync(token, AiQuotaProviderKind.GeminiWeb)).GetProperty("due").GetBoolean());
    }

    [Fact]
    public async Task Plan_RequestRefreshForcesDueUntilNextIngest()
    {
        await using PlanHost host = await PlanHost.StartAsync();
        string token = await host.PairAsync();

        host.Settings.AntigravityWebEnabled = false;
        host.Settings.DeepSeekWebEnabled = false;

        await host.SyncAsync(AiQuotaProviderKind.GeminiWeb, token);
        await host.SyncAsync(AiQuotaProviderKind.WorkBuddy, token);

        Assert.False((await host.ReadTaskAsync(token, AiQuotaProviderKind.GeminiWeb)).GetProperty("due").GetBoolean());

        host.Server.RequestRefresh(AiQuotaProviderKind.GeminiWeb);

        Assert.True((await host.ReadTaskAsync(token, AiQuotaProviderKind.GeminiWeb)).GetProperty("due").GetBoolean());

        // 只标记指定来源：WorkBuddy 仍在冷却期内。
        Assert.False((await host.ReadTaskAsync(token, AiQuotaProviderKind.WorkBuddy)).GetProperty("due").GetBoolean());

        // 被标记的来源摄入一次后强制标记自动清除。
        await host.SyncAsync(AiQuotaProviderKind.GeminiWeb, token);
        Assert.False((await host.ReadTaskAsync(token, AiQuotaProviderKind.GeminiWeb)).GetProperty("due").GetBoolean());
    }

    [Fact]
    public async Task Plan_RequestRefreshWithoutKindMarksAllWebSources()
    {
        await using PlanHost host = await PlanHost.StartAsync();
        string token = await host.PairAsync();

        foreach (AiQuotaProviderKind kind in PlanHost.WebKinds)
        {
            await host.SyncAsync(kind, token);
        }

        foreach (AiQuotaProviderKind kind in PlanHost.WebKinds)
        {
            Assert.False((await host.ReadTaskAsync(token, kind)).GetProperty("due").GetBoolean());
        }

        host.Server.RequestRefresh();

        foreach (AiQuotaProviderKind kind in PlanHost.WebKinds)
        {
            Assert.True((await host.ReadTaskAsync(token, kind)).GetProperty("due").GetBoolean());
        }
    }

    [Fact]
    public async Task Plan_AccountIdEchoesIngestValueOrDefault()
    {
        await using PlanHost host = await PlanHost.StartAsync();
        string token = await host.PairAsync();

        JsonElement before = await host.ReadTaskAsync(token, AiQuotaProviderKind.GeminiWeb);
        Assert.Equal(QuotaBridgeProtocol.DefaultAccountId, before.GetProperty("accountId").GetString());

        // 脚本显式带 accountId 时原样回填，为 Phase 4 多账号预留。
        using HttpResponseMessage explicitId = await host.PostIngestAsync(
            new QuotaBridgeIngestRequest { Provider = "GeminiWeb", Body = GeminiBody, AccountId = "  work-2  " },
            token);
        Assert.Equal(HttpStatusCode.OK, explicitId.StatusCode);

        JsonElement echoed = await host.ReadTaskAsync(token, AiQuotaProviderKind.GeminiWeb);
        Assert.Equal("work-2", echoed.GetProperty("accountId").GetString());

        // 空白账号标识按默认值处理。
        using HttpResponseMessage blank = await host.PostIngestAsync(
            new QuotaBridgeIngestRequest { Provider = "GeminiWeb", Body = GeminiBody, AccountId = "   " },
            token);
        Assert.Equal(HttpStatusCode.OK, blank.StatusCode);

        JsonElement normalized = await host.ReadTaskAsync(token, AiQuotaProviderKind.GeminiWeb);
        Assert.Equal(QuotaBridgeProtocol.DefaultAccountId, normalized.GetProperty("accountId").GetString());
    }

    [Fact]
    public async Task Plan_IngestWithStatusFailureStillCountsAsSync()
    {
        await using PlanHost host = await PlanHost.StartAsync();
        string token = await host.PairAsync();

        using HttpResponseMessage failed = await host.PostIngestAsync(
            new QuotaBridgeIngestRequest { Provider = "WorkBuddy", StatusCode = 401 },
            token);
        Assert.Equal(HttpStatusCode.OK, failed.StatusCode);

        JsonElement task = await host.ReadTaskAsync(token, AiQuotaProviderKind.WorkBuddy);

        // 失败也算一次同步：否则 401 的来源会被脚本每分钟重试。
        Assert.False(task.GetProperty("due").GetBoolean());
        Assert.Equal(Start, task.GetProperty("lastSyncAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task Plan_UsesLaterSuccessfulCapsuleSnapshotAsLastSync()
    {
        await using PlanHost host = await PlanHost.StartAsync();
        string token = await host.PairAsync();

        // 桥接先同步一次，记为 T0。
        await host.SyncAsync(AiQuotaProviderKind.GeminiWeb, token);

        // 应用自身（未经桥接摄入）在 60 秒后写入一份成功快照，计划应以这个更晚的时刻为准。
        host.Advance(TimeSpan.FromSeconds(60));
        AiQuotaIngestResult applied = host.Capsules.IngestSnapshot(new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.GeminiWeb,
            DisplayName = "Gemini",
            FetchedAt = host.Now,
            Succeeded = true,
            Windows = [],
        });

        Assert.True(applied.Applied);

        JsonElement task = await host.ReadTaskAsync(token, AiQuotaProviderKind.GeminiWeb);
        Assert.Equal(host.Now, task.GetProperty("lastSyncAt").GetDateTimeOffset());
        Assert.Equal(host.Now + DefaultInterval, task.GetProperty("nextRefreshAt").GetDateTimeOffset());
        Assert.False(task.GetProperty("due").GetBoolean());
    }

    [Fact]
    public async Task Plan_IngestForDisabledSourceDoesNotRecordSync()
    {
        await using PlanHost host = await PlanHost.StartAsync();
        string token = await host.PairAsync();

        host.Settings.WorkBuddyEnabled = false;

        using HttpResponseMessage ignored = await host.PostIngestAsync(
            new QuotaBridgeIngestRequest { Provider = "WorkBuddy", StatusCode = 401 },
            token);
        Assert.Equal(HttpStatusCode.OK, ignored.StatusCode);

        // 关掉的来源即使收到在途摄入也不该记账：否则重新启用后会被判成「未到期」而空等一轮。
        host.Settings.WorkBuddyEnabled = true;

        JsonElement task = await host.ReadTaskAsync(token, AiQuotaProviderKind.WorkBuddy);
        Assert.True(task.GetProperty("due").GetBoolean());
        Assert.False(task.TryGetProperty("lastSyncAt", out _));
    }

    private static JsonElement FindTask(JsonElement root, AiQuotaProviderKind kind)
    {
        string name = QuotaBridgeProtocol.ProviderName(kind);

        foreach (JsonElement task in root.GetProperty("tasks").EnumerateArray())
        {
            if (string.Equals(task.GetProperty("provider").GetString(), name, StringComparison.Ordinal))
            {
                return task;
            }
        }

        throw new InvalidOperationException($"计划里没有 {name} 任务。");
    }

    /// <summary>一套独立运行的测试宿主：可控时钟、真实服务端与直连客户端。</summary>
    private sealed class PlanHost : IAsyncDisposable
    {
        /// <summary>参与计划的四个网页源。</summary>
        public static readonly AiQuotaProviderKind[] WebKinds =
        [
            AiQuotaProviderKind.GeminiWeb,
            AiQuotaProviderKind.AntigravityWeb,
            AiQuotaProviderKind.WorkBuddy,
            AiQuotaProviderKind.DeepSeekWeb,
        ];

        private readonly string _directory;
        private readonly HostClock _clock;

        private PlanHost(
            string directory,
            QuotaBridgeServer server,
            QuotaBridgeAuth auth,
            AiQuotaSettings settings,
            HttpClient client,
            HostClock clock,
            AiQuotaCapsuleService capsules)
        {
            _directory = directory;
            _clock = clock;
            Server = server;
            Auth = auth;
            Settings = settings;
            Client = client;
            Capsules = capsules;
        }

        public QuotaBridgeServer Server { get; }

        public QuotaBridgeAuth Auth { get; }

        public AiQuotaSettings Settings { get; }

        public HttpClient Client { get; }

        /// <summary>胶囊服务，用于模拟「应用自身（未经桥接）刷新成功」这类旁路写入。</summary>
        public AiQuotaCapsuleService Capsules { get; }

        /// <summary>当前的可控时刻。</summary>
        public DateTimeOffset Now => _clock.Now;

        /// <summary>起一套服务：四个网页源与 OpenCode Go 全部启用，端口 0 由系统分配。</summary>
        public static Task<PlanHost> StartAsync()
        {
            string directory = Path.Combine(Path.GetTempPath(), "PawlandTests", Guid.NewGuid().ToString("N"));
            var clock = new HostClock(Start);

            var settings = new AiQuotaSettings
            {
                GeminiWebEnabled = true,
                AntigravityWebEnabled = true,
                WorkBuddyEnabled = true,
                DeepSeekWebEnabled = true,
                OpenCodeGoEnabled = true,
            };

            IAiQuotaProvider[] providers =
            [
                new FakeAiQuotaProvider(AiQuotaProviderKind.GeminiWeb, "Gemini"),
                new FakeAiQuotaProvider(AiQuotaProviderKind.AntigravityWeb, "Antigravity"),
                new FakeAiQuotaProvider(AiQuotaProviderKind.WorkBuddy, "WorkBuddy"),
                new FakeAiQuotaProvider(AiQuotaProviderKind.DeepSeekWeb, "DeepSeek"),
                new FakeAiQuotaProvider(AiQuotaProviderKind.OpenCodeGo, "OpenCode Go"),
            ];

            var capsules = new AiQuotaCapsuleService(
                settings,
                providers,
                new JsonFileCache<AiQuotaCacheState>(
                    Path.Combine(directory, "ai-quota-cache.json"),
                    CapsulesJsonContext.Default.AiQuotaCacheState),
                () => clock.Now);

            var auth = new QuotaBridgeAuth(new InMemorySecretStore(), () => clock.Now);
            var server = new QuotaBridgeServer(auth, new UserscriptQuotaIngestor(), capsules, port: 0, clock: () => clock.Now);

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

            return Task.FromResult(new PlanHost(directory, server, auth, settings, client, clock, capsules));
        }

        /// <summary>推进可控时钟；服务的 <c>serverTime</c>、到期判定与快照时刻都跟着走。</summary>
        /// <param name="delta">要前进的时长。</param>
        public void Advance(TimeSpan delta) => _clock.Now = _clock.Now.Add(delta);

        /// <summary>走一次性配对码拿到持久令牌。</summary>
        public async Task<string> PairAsync()
        {
            string code = Auth.IssuePairingCode(QuotaBridgeAuth.DefaultPairingCodeLifetime);

            using var content = new StringContent(
                JsonSerializer.Serialize(
                    new QuotaBridgePairRequest { Code = code, ScriptVersion = "0.1.0" },
                    BridgeJsonContext.Default.QuotaBridgePairRequest),
                Encoding.UTF8,
                "application/json");

            using HttpResponseMessage response = await Client.PostAsync(QuotaBridgePairPath, content, TestRuntime.Token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestRuntime.Token));
            return document.RootElement.GetProperty("token").GetString()!;
        }

        public Task<HttpResponseMessage> GetPlanAsync(string? token)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, QuotaBridgeServer.PlanPath);

            if (token is not null)
            {
                request.Headers.TryAddWithoutValidation(QuotaBridgeProtocol.TokenHeaderName, token);
            }

            return Client.SendAsync(request, TestRuntime.Token);
        }

        public Task<HttpResponseMessage> PostIngestAsync(QuotaBridgeIngestRequest request, string? token)
        {
            var message = new HttpRequestMessage(HttpMethod.Post, QuotaBridgeServer.IngestPath)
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

            return Client.SendAsync(message, TestRuntime.Token);
        }

        /// <summary>读计划里的单个任务。</summary>
        /// <param name="token">持久令牌。</param>
        /// <param name="kind">来源。</param>
        public async Task<JsonElement> ReadTaskAsync(string token, AiQuotaProviderKind kind)
        {
            using HttpResponseMessage response = await GetPlanAsync(token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestRuntime.Token));
            return FindTask(document.RootElement, kind).Clone();
        }

        /// <summary>用一次失败摄入模拟「该来源刚同步过」，避免为每个来源准备真实响应样本。</summary>
        /// <param name="kind">来源。</param>
        /// <param name="token">持久令牌。</param>
        public async Task SyncAsync(AiQuotaProviderKind kind, string token)
        {
            using HttpResponseMessage response = await PostIngestAsync(
                new QuotaBridgeIngestRequest { Provider = QuotaBridgeProtocol.ProviderName(kind), StatusCode = 401 },
                token);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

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

        private static string QuotaBridgePairPath => QuotaBridgeServer.PairApiPath;
    }

    /// <summary>可推进的测试时钟；服务与胶囊共用同一个引用，推进后两侧读数一致。</summary>
    private sealed class HostClock(DateTimeOffset now)
    {
        public DateTimeOffset Now { get; set; } = now;
    }
}
