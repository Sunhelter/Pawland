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
/// 覆盖鉴权、方法限制、来源过滤，以及「一次只下发一条、过期最久的先刷」的队列口径。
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
    public async Task Plan_DispatchesSingleTaskFromEnabledWebSourcesWithoutCors()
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

        // 一次只下发一条，且必须是已启用来源。
        Assert.Single(providers);
        Assert.True(
            providers[0] is "GeminiWeb" or "WorkBuddy",
            $"计划里出现了不该出现的来源：{providers[0]}");
        Assert.DoesNotContain("OpenCodeGo", providers);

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

        JsonElement task = await host.ReadSingleTaskAsync(token);

        Assert.Equal(QuotaBridgeProtocol.ProviderName(AiQuotaProviderKind.GeminiWeb), task.GetProperty("provider").GetString());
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
    public async Task Plan_DispatchesLongestWaitingSourceFirst()
    {
        await using PlanHost host = await PlanHost.StartAsync();
        string token = await host.PairAsync();

        // 首次全部未同步，按固定顺序先派 Gemini。
        Assert.Equal(
            AiQuotaProviderKind.GeminiWeb,
            await host.ReadSingleProviderAsync(token));

        // 刷完 Gemini，它退出队列，下一个轮到 Antigravity；同一轮不会一起抛出来。
        await host.SyncAsync(AiQuotaProviderKind.GeminiWeb, token);
        Assert.Equal(
            AiQuotaProviderKind.AntigravityWeb,
            await host.ReadSingleProviderAsync(token));

        await host.SyncAsync(AiQuotaProviderKind.AntigravityWeb, token);
        Assert.Equal(
            AiQuotaProviderKind.WorkBuddy,
            await host.ReadSingleProviderAsync(token));
    }

    [Fact]
    public async Task Plan_QueuedSourcesAppearOnlyAfterIntervalElapses()
    {
        await using PlanHost host = await PlanHost.StartAsync();
        string token = await host.PairAsync();
        host.EnableOnly(AiQuotaProviderKind.GeminiWeb);

        using HttpResponseMessage ingest = await host.PostIngestAsync(
            new QuotaBridgeIngestRequest { Provider = "GeminiWeb", Body = GeminiBody },
            token);
        Assert.Equal(HttpStatusCode.OK, ingest.StatusCode);

        // 刚同步过：队列空，脚本这一轮什么都不刷。
        Assert.Empty(await host.ReadTaskListAsync(token));

        // 差一秒仍未到期，到点才重回队列。
        host.Advance(DefaultInterval - TimeSpan.FromSeconds(1));
        Assert.Empty(await host.ReadTaskListAsync(token));

        host.Advance(TimeSpan.FromSeconds(1));
        JsonElement task = await host.ReadSingleTaskAsync(token);
        Assert.Equal(Start, task.GetProperty("lastSyncAt").GetDateTimeOffset());
        Assert.Equal(Start + DefaultInterval, task.GetProperty("nextRefreshAt").GetDateTimeOffset());
        Assert.True(task.GetProperty("due").GetBoolean());
    }

    [Fact]
    public async Task Plan_RequestRefreshJumpsTheQueue()
    {
        await using PlanHost host = await PlanHost.StartAsync();
        string token = await host.PairAsync();

        // 四个来源都刷过一遍，队列清空。
        foreach (AiQuotaProviderKind kind in PlanHost.WebKinds)
        {
            await host.SyncAsync(kind, token);
        }

        Assert.Empty(await host.ReadTaskListAsync(token));

        // 强制刷新让刚刷过的来源插到队首，即便它不是「过期最久」的那一个。
        host.Server.RequestRefresh(AiQuotaProviderKind.DeepSeekWeb);
        Assert.Equal(
            AiQuotaProviderKind.DeepSeekWeb,
            await host.ReadSingleProviderAsync(token));

        // 摄入一次后强制标记清除，队列重新变空。
        await host.SyncAsync(AiQuotaProviderKind.DeepSeekWeb, token);
        Assert.Empty(await host.ReadTaskListAsync(token));
    }

    [Fact]
    public async Task Plan_RequestRefreshWithoutKindQueuesAllWebSourcesOneByOne()
    {
        await using PlanHost host = await PlanHost.StartAsync();
        string token = await host.PairAsync();

        foreach (AiQuotaProviderKind kind in PlanHost.WebKinds)
        {
            await host.SyncAsync(kind, token);
        }

        Assert.Empty(await host.ReadTaskListAsync(token));

        host.Server.RequestRefresh();

        // 全部标记强制刷新后，每次计划只派一条，四条不重样地轮完，然后归零。
        var dispatched = new List<AiQuotaProviderKind>(PlanHost.WebKinds.Length);
        for (int index = 0; index < PlanHost.WebKinds.Length; index++)
        {
            AiQuotaProviderKind kind = await host.ReadSingleProviderAsync(token);
            Assert.DoesNotContain(kind, dispatched);

            dispatched.Add(kind);
            await host.SyncAsync(kind, token);
        }

        Assert.Equal(PlanHost.WebKinds.Order(), dispatched.Order());
        Assert.Empty(await host.ReadTaskListAsync(token));
    }

    [Fact]
    public async Task Plan_AccountIdEchoesIngestValueOrDefault()
    {
        await using PlanHost host = await PlanHost.StartAsync();
        string token = await host.PairAsync();
        host.EnableOnly(AiQuotaProviderKind.GeminiWeb);

        // 脚本显式带 accountId 时原样回填，为 Phase 4 多账号预留。
        using HttpResponseMessage explicitId = await host.PostIngestAsync(
            new QuotaBridgeIngestRequest { Provider = "GeminiWeb", Body = GeminiBody, AccountId = "  work-2  " },
            token);
        Assert.Equal(HttpStatusCode.OK, explicitId.StatusCode);

        host.Server.RequestRefresh(AiQuotaProviderKind.GeminiWeb);
        Assert.Equal("work-2", (await host.ReadSingleTaskAsync(token)).GetProperty("accountId").GetString());

        // 空白账号标识按默认值处理。
        using HttpResponseMessage blank = await host.PostIngestAsync(
            new QuotaBridgeIngestRequest { Provider = "GeminiWeb", Body = GeminiBody, AccountId = "   " },
            token);
        Assert.Equal(HttpStatusCode.OK, blank.StatusCode);

        host.Server.RequestRefresh(AiQuotaProviderKind.GeminiWeb);
        Assert.Equal(
            QuotaBridgeProtocol.DefaultAccountId,
            (await host.ReadSingleTaskAsync(token)).GetProperty("accountId").GetString());
    }

    [Fact]
    public async Task Plan_IngestWithStatusFailureStillLeavesTheQueue()
    {
        await using PlanHost host = await PlanHost.StartAsync();
        string token = await host.PairAsync();
        host.EnableOnly(AiQuotaProviderKind.WorkBuddy);

        using HttpResponseMessage failed = await host.PostIngestAsync(
            new QuotaBridgeIngestRequest { Provider = "WorkBuddy", StatusCode = 401 },
            token);
        Assert.Equal(HttpStatusCode.OK, failed.StatusCode);

        // 失败也算一次同步：否则 401 的来源会被脚本每分钟重试。
        Assert.Empty(await host.ReadTaskListAsync(token));

        host.Advance(DefaultInterval);
        JsonElement task = await host.ReadSingleTaskAsync(token);
        Assert.Equal(Start, task.GetProperty("lastSyncAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task Plan_UsesLaterSuccessfulCapsuleSnapshotAsLastSync()
    {
        await using PlanHost host = await PlanHost.StartAsync();
        string token = await host.PairAsync();
        host.EnableOnly(AiQuotaProviderKind.GeminiWeb);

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

        // 到 T0 + 间隔时，按旁路写入的 T0 + 60 秒计算还没到期，队列必须还是空的。
        host.Advance(DefaultInterval - TimeSpan.FromSeconds(60));
        Assert.Empty(await host.ReadTaskListAsync(token));

        host.Advance(TimeSpan.FromSeconds(60));
        JsonElement task = await host.ReadSingleTaskAsync(token);
        Assert.Equal(Start + TimeSpan.FromSeconds(60), task.GetProperty("lastSyncAt").GetDateTimeOffset());
        Assert.Equal(Start + TimeSpan.FromSeconds(60) + DefaultInterval, task.GetProperty("nextRefreshAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task Plan_IngestForDisabledSourceDoesNotRecordSync()
    {
        await using PlanHost host = await PlanHost.StartAsync();
        string token = await host.PairAsync();
        host.EnableOnly(AiQuotaProviderKind.WorkBuddy);

        host.Settings.WorkBuddyEnabled = false;

        using HttpResponseMessage ignored = await host.PostIngestAsync(
            new QuotaBridgeIngestRequest { Provider = "WorkBuddy", StatusCode = 401 },
            token);
        Assert.Equal(HttpStatusCode.OK, ignored.StatusCode);

        // 关掉的来源即使收到在途摄入也不该记账：否则重新启用后会被判成「未到期」而空等一轮。
        host.Settings.WorkBuddyEnabled = true;

        JsonElement task = await host.ReadSingleTaskAsync(token);
        Assert.True(task.GetProperty("due").GetBoolean());
        Assert.False(task.TryGetProperty("lastSyncAt", out _));
    }

    [Fact]
    public async Task Plan_RotatesWhenDispatchedSourceNeverReports()
    {
        await using PlanHost host = await PlanHost.StartAsync();
        string token = await host.PairAsync();

        // 四个来源都没同步过：首轮派 Gemini，但脚本不回包（缺缓存、算不出哈希、站点超时都走这条）。
        Assert.Equal(AiQuotaProviderKind.GeminiWeb, await host.ReadSingleProviderAsync(token));

        // 下一轮必须轮到别人，不能又把 Gemini 抛出来把后面三个饿死。
        host.Advance(TimeSpan.FromSeconds(60));
        Assert.Equal(AiQuotaProviderKind.AntigravityWeb, await host.ReadSingleProviderAsync(token));

        host.Advance(TimeSpan.FromSeconds(60));
        Assert.Equal(AiQuotaProviderKind.WorkBuddy, await host.ReadSingleProviderAsync(token));

        host.Advance(TimeSpan.FromSeconds(60));
        Assert.Equal(AiQuotaProviderKind.DeepSeekWeb, await host.ReadSingleProviderAsync(token));

        // 轮完一圈回到最早派出去、至今没有回包的那个。
        host.Advance(TimeSpan.FromSeconds(60));
        Assert.Equal(AiQuotaProviderKind.GeminiWeb, await host.ReadSingleProviderAsync(token));
    }

    [Fact]
    public async Task Plan_ForceDispatchesEvenWhenEverythingIsCoolingDown()
    {
        await using PlanHost host = await PlanHost.StartAsync();
        string token = await host.PairAsync();

        foreach (AiQuotaProviderKind kind in PlanHost.WebKinds)
        {
            await host.SyncAsync(kind, token);
        }

        // 正常轮询：全在冷却期，队列为空。
        Assert.Empty(await host.ReadTaskListAsync(token));

        // 脚本菜单「立即同步」带的 force=1 要能突破冷却期，派出最久没被照顾的那一个。
        Assert.Equal(AiQuotaProviderKind.GeminiWeb, await host.ReadSingleProviderAsync(token, force: true));
        Assert.Equal(AiQuotaProviderKind.AntigravityWeb, await host.ReadSingleProviderAsync(token, force: true));
        Assert.Equal(AiQuotaProviderKind.WorkBuddy, await host.ReadSingleProviderAsync(token, force: true));
        Assert.Equal(AiQuotaProviderKind.DeepSeekWeb, await host.ReadSingleProviderAsync(token, force: true));

        // force 只影响选择范围，不算同步：四个来源仍在冷却期。
        Assert.Empty(await host.ReadTaskListAsync(token));
    }

    [Fact]
    public async Task Plan_ForceWithoutEnabledSourceReturnsEmptyQueue()
    {
        await using PlanHost host = await PlanHost.StartAsync();
        string token = await host.PairAsync();

        host.Settings.GeminiWebEnabled = false;
        host.Settings.AntigravityWebEnabled = false;
        host.Settings.WorkBuddyEnabled = false;
        host.Settings.DeepSeekWebEnabled = false;

        Assert.Empty(await host.ReadTaskListAsync(token, force: true));
    }

    [Fact]
    public async Task Plan_ForcedSourceThatNeverReportsDoesNotStarveOthers()
    {
        await using PlanHost host = await PlanHost.StartAsync();
        string token = await host.PairAsync();

        foreach (AiQuotaProviderKind kind in PlanHost.WebKinds)
        {
            await host.SyncAsync(kind, token);
        }

        host.Advance(DefaultInterval);
        host.Server.RequestRefresh(AiQuotaProviderKind.DeepSeekWeb);

        // 强制标记只保证一次插队派发；这一轮派给 DeepSeek，但脚本没回包。
        Assert.Equal(AiQuotaProviderKind.DeepSeekWeb, await host.ReadSingleProviderAsync(token));

        // 后续轮询恢复正常到期顺序，不会被这个一直不回包的来源反复挤下去。
        host.Advance(TimeSpan.FromSeconds(60));
        Assert.Equal(AiQuotaProviderKind.GeminiWeb, await host.ReadSingleProviderAsync(token));

        host.Advance(TimeSpan.FromSeconds(60));
        Assert.Equal(AiQuotaProviderKind.AntigravityWeb, await host.ReadSingleProviderAsync(token));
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

        /// <summary>只留一个网页源启用，其余三个关掉，把队列收缩成单元素便于断言。</summary>
        /// <param name="kind">要保留的来源。</param>
        public void EnableOnly(AiQuotaProviderKind kind)
        {
            Settings.GeminiWebEnabled = kind == AiQuotaProviderKind.GeminiWeb;
            Settings.AntigravityWebEnabled = kind == AiQuotaProviderKind.AntigravityWeb;
            Settings.WorkBuddyEnabled = kind == AiQuotaProviderKind.WorkBuddy;
            Settings.DeepSeekWebEnabled = kind == AiQuotaProviderKind.DeepSeekWeb;
        }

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

        public Task<HttpResponseMessage> GetPlanAsync(string? token, bool force = false)
        {
            string path = force
                ? string.Concat(QuotaBridgeServer.PlanPath, "?force=1")
                : QuotaBridgeServer.PlanPath;

            var request = new HttpRequestMessage(HttpMethod.Get, path);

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

        /// <summary>读本轮计划的任务列表；正常最多一条。</summary>
        /// <param name="token">持久令牌。</param>
        /// <param name="force">是否带 <c>force=1</c>（脚本菜单「立即同步」）。</param>
        public async Task<JsonElement[]> ReadTaskListAsync(string token, bool force = false)
        {
            using HttpResponseMessage response = await GetPlanAsync(token, force);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestRuntime.Token));
            return [.. document.RootElement.GetProperty("tasks").EnumerateArray().Select(task => task.Clone())];
        }

        /// <summary>读本轮唯一的那条任务；队列为空时直接失败。</summary>
        /// <param name="token">持久令牌。</param>
        /// <param name="force">是否带 <c>force=1</c>（脚本菜单「立即同步」）。</param>
        public async Task<JsonElement> ReadSingleTaskAsync(string token, bool force = false)
        {
            JsonElement[] tasks = await ReadTaskListAsync(token, force);
            Assert.Single(tasks);
            return tasks[0];
        }

        /// <summary>读本轮下发任务的来源。</summary>
        /// <param name="token">持久令牌。</param>
        /// <param name="force">是否带 <c>force=1</c>（脚本菜单「立即同步」）。</param>
        public async Task<AiQuotaProviderKind> ReadSingleProviderAsync(string token, bool force = false)
        {
            string name = (await ReadSingleTaskAsync(token, force)).GetProperty("provider").GetString()!;
            Assert.True(QuotaBridgeProtocol.TryParseProvider(name, out AiQuotaProviderKind kind), $"未知来源：{name}");
            return kind;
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
