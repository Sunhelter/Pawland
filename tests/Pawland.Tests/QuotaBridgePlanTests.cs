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

    /// <summary>
    /// 常规任务的「更新间隔」（默认 2 分钟 = 120 秒），与
    /// <see cref="AiQuotaSettings.DefaultStaggeredPollIntervalMinutes"/> 一致：两次常规派发之间至少隔这么久。
    /// </summary>
    private static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(
        AiQuotaSettings.DefaultStaggeredPollIntervalMinutes * 60);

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
        using var request = new HttpRequestMessage(HttpMethod.Post, QuotaBridgeServer.PlanPath) { Content = content };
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

        // 只留 Gemini / Stitch / WorkBuddy；Antigravity、DeepSeek 关闭，OpenCode Go 即使启用也不该出现。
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
            providers[0] is "GeminiWeb" or "StitchWeb" or "WorkBuddy",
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
            AiQuotaSettings.DefaultStaggeredPollIntervalMinutes * 60,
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

        // 刷完 Gemini，它退出队列；常规任务之间至少隔一个更新间隔，下一轮才轮到 Antigravity。
        await host.SyncAsync(AiQuotaProviderKind.GeminiWeb, token);
        host.Advance(DefaultInterval);
        Assert.Equal(
            AiQuotaProviderKind.AntigravityWeb,
            await host.ReadSingleProviderAsync(token));

        await host.SyncAsync(AiQuotaProviderKind.AntigravityWeb, token);
        host.Advance(DefaultInterval);
        Assert.Equal(
            AiQuotaProviderKind.StitchWeb,
            await host.ReadSingleProviderAsync(token));

        await host.SyncAsync(AiQuotaProviderKind.StitchWeb, token);
        host.Advance(DefaultInterval);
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
    public async Task Plan_ManualTaskIsAppendedAfterTheRegularOne()
    {
        await using PlanHost host = await PlanHost.StartAsync();
        string token = await host.PairAsync();

        // 五个来源都没同步过：常规任务按固定顺序先派 Gemini；手动任务排在它后面。
        host.Server.RequestRefresh(AiQuotaProviderKind.DeepSeekWeb);

        JsonElement[] tasks = await host.ReadTaskListAsync(token);

        Assert.Equal(2, tasks.Length);
        Assert.Equal("GeminiWeb", tasks[0].GetProperty("provider").GetString());
        Assert.False(tasks[0].TryGetProperty("manual", out _));
        Assert.Equal("DeepSeekWeb", tasks[1].GetProperty("provider").GetString());
        Assert.True(tasks[1].GetProperty("manual").GetBoolean());

        // 手动标记派发即消费：下一轮回到正常队列，不会重复派 DeepSeek。
        host.Advance(DefaultInterval);
        Assert.Equal(AiQuotaProviderKind.AntigravityWeb, await host.ReadSingleProviderAsync(token));
    }

    [Fact]
    public async Task Plan_ManualSourceThatIsAlsoTheRegularOneIsNotDuplicated()
    {
        await using PlanHost host = await PlanHost.StartAsync();
        string token = await host.PairAsync();

        // Gemini 本来就是这一轮的常规任务，手动标记不该让同一条来源出现两次。
        host.Server.RequestRefresh(AiQuotaProviderKind.GeminiWeb);

        JsonElement task = await host.ReadSingleTaskAsync(token);
        Assert.Equal("GeminiWeb", task.GetProperty("provider").GetString());
        Assert.False(task.TryGetProperty("manual", out _));

        // 常规任务已经覆盖它，标记同样消费掉：下一轮直接轮到下一个来源。
        host.Advance(DefaultInterval);
        Assert.Equal(AiQuotaProviderKind.AntigravityWeb, await host.ReadSingleProviderAsync(token));
    }

    [Fact]
    public async Task Plan_RepeatedManualRequestsCollapseToOneTask()
    {
        await using PlanHost host = await PlanHost.StartAsync();
        string token = await host.PairAsync();

        host.Server.RequestRefresh(AiQuotaProviderKind.DeepSeekWeb);
        host.Server.RequestRefresh(AiQuotaProviderKind.DeepSeekWeb);

        JsonElement[] tasks = await host.ReadTaskListAsync(token);

        Assert.Equal(2, tasks.Length);
        Assert.Equal(1, tasks.Count(task => task.GetProperty("provider").GetString() == "DeepSeekWeb"));
    }

    [Fact]
    public async Task Plan_ManualTaskWithoutKindAppendsAllEnabledSources()
    {
        await using PlanHost host = await PlanHost.StartAsync();
        string token = await host.PairAsync();

        foreach (AiQuotaProviderKind kind in PlanHost.WebKinds)
        {
            await host.SyncAsync(kind, token);
        }

        Assert.Empty(await host.ReadTaskListAsync(token));

        // 「全部刷新」把五个已启用网页源一起排进手动队列，一次计划全部带走。
        host.Server.RequestRefresh();

        JsonElement[] tasks = await host.ReadTaskListAsync(token);

        Assert.Equal(PlanHost.WebKinds.Length, tasks.Length);
        Assert.All(tasks, task => Assert.True(task.GetProperty("manual").GetBoolean()));

        string[] providers = [.. tasks.Select(task => task.GetProperty("provider").GetString()!)];
        string[] expected = [.. PlanHost.WebKinds.Select(QuotaBridgeProtocol.ProviderName).Order(StringComparer.Ordinal)];
        Assert.Equal(expected, providers.Order(StringComparer.Ordinal));

        // 全部派发完即消费，下一轮归零。
        Assert.Empty(await host.ReadTaskListAsync(token));
    }

    [Fact]
    public async Task Plan_ManualTaskForDisabledSourceIsDropped()
    {
        await using PlanHost host = await PlanHost.StartAsync();
        string token = await host.PairAsync();

        host.EnableOnly(AiQuotaProviderKind.GeminiWeb);
        await host.SyncAsync(AiQuotaProviderKind.GeminiWeb, token);

        // 排队后被用户关掉/移除的来源不该再出现在计划里。
        host.Settings.DeepSeekWebEnabled = false;
        host.Server.RequestRefresh(AiQuotaProviderKind.DeepSeekWeb);

        Assert.Empty(await host.ReadTaskListAsync(token));
    }

    [Fact]
    public async Task Plan_ManualTaskStaysPendingUntilIngestArrives()
    {
        await using PlanHost host = await PlanHost.StartAsync();
        string token = await host.PairAsync();
        host.EnableOnly(AiQuotaProviderKind.GeminiWeb);

        // 先同步一次让它进冷却期，确保本轮只可能下发手动任务。
        await host.SyncAsync(AiQuotaProviderKind.GeminiWeb, token);
        host.Server.RequestRefresh(AiQuotaProviderKind.GeminiWeb);
        Assert.True(host.Server.IsRefreshQueued(AiQuotaProviderKind.GeminiWeb));

        JsonElement task = Assert.Single(await host.ReadTaskListAsync(token));
        Assert.True(task.GetProperty("manual").GetBoolean());

        // 派发之后脚本尚未回传结果，界面仍须显示「已加入更新队列」，不得提前恢复按钮。
        Assert.True(host.Server.IsRefreshQueued(AiQuotaProviderKind.GeminiWeb));

        await host.SyncAsync(AiQuotaProviderKind.GeminiWeb, token);
        Assert.False(host.Server.IsRefreshQueued(AiQuotaProviderKind.GeminiWeb));
    }

    [Fact]
    public async Task Plan_ManualLeaseExpiresWhenScriptNeverReports()
    {
        await using PlanHost host = await PlanHost.StartAsync();
        string token = await host.PairAsync();
        host.EnableOnly(AiQuotaProviderKind.GeminiWeb);

        await host.SyncAsync(AiQuotaProviderKind.GeminiWeb, token);
        host.Server.RequestRefresh(AiQuotaProviderKind.GeminiWeb);
        await host.ReadTaskListAsync(token);

        // 脚本缺缓存或网络失败时不会回传 ingest，租约到期后允许用户重新发起。
        host.Advance(TimeSpan.FromMinutes(3) + TimeSpan.FromSeconds(1));
        Assert.False(host.Server.IsRefreshQueued(AiQuotaProviderKind.GeminiWeb));
    }

    [Fact]
    public async Task Pair_RaisesPairedEvent()
    {
        await using PlanHost host = await PlanHost.StartAsync();
        int raised = 0;
        host.Server.Paired += (_, _) => raised++;

        await host.PairAsync();

        Assert.Equal(1, raised);
    }

    [Fact]
    public async Task Plan_AccountIdUsesConfiguredAccountAndBlankIngestFallsBackToDefault()
    {
        await using PlanHost host = await PlanHost.StartAsync();
        string token = await host.PairAsync();
        host.EnableOnly(AiQuotaProviderKind.GeminiWeb);

        // 配置独立工作账号后，刷新计划与摄入均按账号标识隔离。
        host.Settings.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = "work-2",
            Family = QuotaAccountFamily.Google,
            GoogleEmail = "work2@example.com",
            GoogleAuthUser = 1,
            Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.GeminiWeb, Enabled = true }],
        });

        using HttpResponseMessage explicitId = await host.PostIngestAsync(
            new QuotaBridgeIngestRequest { Provider = "GeminiWeb", Body = GeminiBody, AccountId = "  work-2  " },
            token);
        Assert.Equal(HttpStatusCode.OK, explicitId.StatusCode);

        using (JsonDocument doc = JsonDocument.Parse(await explicitId.Content.ReadAsStringAsync(TestRuntime.Token)))
        {
            Assert.Equal("work-2", doc.RootElement.GetProperty("accountId").GetString());
            Assert.True(doc.RootElement.GetProperty("succeeded").GetBoolean());
        }

        // 空白账号标识回退为默认值并写入默认账号。
        using HttpResponseMessage blank = await host.PostIngestAsync(
            new QuotaBridgeIngestRequest { Provider = "GeminiWeb", Body = GeminiBody, AccountId = "   " },
            token);
        Assert.Equal(HttpStatusCode.OK, blank.StatusCode);

        using (JsonDocument doc = JsonDocument.Parse(await blank.Content.ReadAsStringAsync(TestRuntime.Token)))
        {
            Assert.Equal(QuotaBridgeProtocol.DefaultAccountId, doc.RootElement.GetProperty("accountId").GetString());
            Assert.True(doc.RootElement.GetProperty("succeeded").GetBoolean());
        }

        QuotaEntryKey workEntry = QuotaEntryKey.Create("work-2", AiQuotaProviderKind.GeminiWeb);
        host.Server.RequestRefresh(workEntry);
        Assert.Equal("work-2", (await host.ReadSingleTaskAsync(token)).GetProperty("accountId").GetString());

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

        // 五个来源均未同步过时首轮派发 Gemini；即使脚本因缺缓存、无法计算哈希或站点超时未回传结果，
        Assert.Equal(AiQuotaProviderKind.GeminiWeb, await host.ReadSingleProviderAsync(token));

        // 下一轮也必须轮转到后续来源，避免使其他来源长期饥饿。
        host.Advance(DefaultInterval);
        Assert.Equal(AiQuotaProviderKind.AntigravityWeb, await host.ReadSingleProviderAsync(token));

        host.Advance(DefaultInterval);
        Assert.Equal(AiQuotaProviderKind.StitchWeb, await host.ReadSingleProviderAsync(token));

        host.Advance(DefaultInterval);
        Assert.Equal(AiQuotaProviderKind.WorkBuddy, await host.ReadSingleProviderAsync(token));

        host.Advance(DefaultInterval);
        Assert.Equal(AiQuotaProviderKind.DeepSeekWeb, await host.ReadSingleProviderAsync(token));

        // 轮完一圈后回到最早派发且至今未回传的来源。
        host.Advance(DefaultInterval);
        Assert.Equal(AiQuotaProviderKind.GeminiWeb, await host.ReadSingleProviderAsync(token));
    }

    [Fact]
    public async Task Plan_ManualTaskIsDispatchedEvenWhenEverythingIsCoolingDown()
    {
        await using PlanHost host = await PlanHost.StartAsync();
        string token = await host.PairAsync();

        foreach (AiQuotaProviderKind kind in PlanHost.WebKinds)
        {
            await host.SyncAsync(kind, token);
        }

        // 正常轮询：全在冷却期，常规队列为空。
        Assert.Empty(await host.ReadTaskListAsync(token));

        // 手动任务不受冷却期限制：没有常规任务时它就是本轮唯一一条。
        host.Server.RequestRefresh(AiQuotaProviderKind.WorkBuddy);

        JsonElement[] tasks = await host.ReadTaskListAsync(token);
        JsonElement task = Assert.Single(tasks);
        Assert.Equal("WorkBuddy", task.GetProperty("provider").GetString());
        Assert.True(task.GetProperty("manual").GetBoolean());
        Assert.True(task.GetProperty("due").GetBoolean());

        // 派发即消费，下一轮归零。
        Assert.Empty(await host.ReadTaskListAsync(token));
    }

    [Fact]
    public async Task Plan_ManualDispatchDoesNotStarveTheRegularRotation()
    {
        await using PlanHost host = await PlanHost.StartAsync();
        string token = await host.PairAsync();

        foreach (AiQuotaProviderKind kind in PlanHost.WebKinds)
        {
            await host.SyncAsync(kind, token);
        }

        host.Advance(DefaultInterval);
        host.Server.RequestRefresh(AiQuotaProviderKind.DeepSeekWeb);

        // 本轮派发常规 Gemini 与手动 DeepSeek，脚本均未回传结果。
        JsonElement[] tasks = await host.ReadTaskListAsync(token);
        Assert.Equal(2, tasks.Length);

        // 手动任务仅派发这一次，后续仍按常规轮转顺序依次调度。
        host.Advance(DefaultInterval);
        Assert.Equal(AiQuotaProviderKind.AntigravityWeb, await host.ReadSingleProviderAsync(token));

        host.Advance(DefaultInterval);
        Assert.Equal(AiQuotaProviderKind.StitchWeb, await host.ReadSingleProviderAsync(token));
    }

    [Fact]
    public async Task Plan_RegularTaskIsGatedByUpdateInterval()
    {
        await using PlanHost host = await PlanHost.StartAsync();
        string token = await host.PairAsync();

        // 首轮派一条常规任务，门控随即开始计时。
        Assert.Equal(AiQuotaProviderKind.GeminiWeb, await host.ReadSingleProviderAsync(token));

        // 差一秒仍未满「更新间隔」：脚本无论问几次都不该再多刷一个来源。
        host.Advance(DefaultInterval - TimeSpan.FromSeconds(1));
        Assert.Empty(await host.ReadTaskListAsync(token));
        Assert.Empty(await host.ReadTaskListAsync(token));

        // 到期后按轮转位轮到下一个来源。
        host.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(AiQuotaProviderKind.AntigravityWeb, await host.ReadSingleProviderAsync(token));
    }

    [Fact]
    public async Task Plan_ManualTaskIsNotBlockedByRegularGate()
    {
        await using PlanHost host = await PlanHost.StartAsync();
        string token = await host.PairAsync();

        Assert.Equal(AiQuotaProviderKind.GeminiWeb, await host.ReadSingleProviderAsync(token));

        // 门控期内点「立即刷新」：常规任务没有，但手动任务照样立刻下发。
        host.Advance(TimeSpan.FromSeconds(10));
        host.Server.RequestRefresh(AiQuotaProviderKind.DeepSeekWeb);

        JsonElement task = Assert.Single(await host.ReadTaskListAsync(token));
        Assert.Equal("DeepSeekWeb", task.GetProperty("provider").GetString());
        Assert.True(task.GetProperty("manual").GetBoolean());

        // 手动派发不推进常规门控：满一个间隔后仍按原轮转位派出常规任务。
        host.Advance(DefaultInterval - TimeSpan.FromSeconds(10));
        Assert.Equal(AiQuotaProviderKind.AntigravityWeb, await host.ReadSingleProviderAsync(token));
    }

    [Fact]
    public async Task Plan_TaskIntervalAndPollIntervalFollowTheirOwnSettings()
    {
        await using PlanHost host = await PlanHost.StartAsync();
        string token = await host.PairAsync();

        // 「更新间隔」改成 5 分钟后，任务里的到期间隔跟着走；脚本轮询间隔仍按默认 60 秒。
        host.Settings.StaggeredPollIntervalMinutes = 5;

        using HttpResponseMessage response = await host.GetPlanAsync(token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestRuntime.Token));
        JsonElement root = document.RootElement;

        Assert.Equal(QuotaBridgeProtocol.DefaultPollIntervalSeconds, root.GetProperty("pollIntervalSeconds").GetInt32());

        JsonElement task = Assert.Single(root.GetProperty("tasks").EnumerateArray());
        Assert.Equal(300, task.GetProperty("refreshIntervalSeconds").GetInt32());
        Assert.Equal(Start, task.GetProperty("nextRefreshAt").GetDateTimeOffset());
    }

    /// <summary>一套独立运行的测试宿主：可控时钟、真实服务端与直连客户端。</summary>
    private sealed class PlanHost : IAsyncDisposable
    {
        /// <summary>参与计划的五个网页源。</summary>
        public static readonly AiQuotaProviderKind[] WebKinds =
        [
            AiQuotaProviderKind.GeminiWeb,
            AiQuotaProviderKind.AntigravityWeb,
            AiQuotaProviderKind.StitchWeb,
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

        /// <summary>起一套服务：五个网页源与 OpenCode Go 全部启用，端口 0 由系统分配。</summary>
        public static Task<PlanHost> StartAsync()
        {
            string directory = Path.Combine(Path.GetTempPath(), "PawlandTests", Guid.NewGuid().ToString("N"));
            var clock = new HostClock(Start);

            var settings = new AiQuotaSettings
            {
                GeminiWebEnabled = true,
                AntigravityWebEnabled = true,
                StitchWebEnabled = true,
                WorkBuddyEnabled = true,
                DeepSeekWebEnabled = true,
                OpenCodeGoEnabled = true,
            };

            IAiQuotaProvider[] providers =
            [
                new FakeAiQuotaProvider(AiQuotaProviderKind.GeminiWeb, "Gemini") { Transport = AiQuotaProviderTransport.BridgePush },
                new FakeAiQuotaProvider(AiQuotaProviderKind.AntigravityWeb, "Antigravity") { Transport = AiQuotaProviderTransport.BridgePush },
                new FakeAiQuotaProvider(AiQuotaProviderKind.StitchWeb, "Stitch") { Transport = AiQuotaProviderTransport.BridgePush },
                new FakeAiQuotaProvider(AiQuotaProviderKind.WorkBuddy, "WorkBuddy") { Transport = AiQuotaProviderTransport.BridgePush },
                new FakeAiQuotaProvider(AiQuotaProviderKind.DeepSeekWeb, "DeepSeek") { Transport = AiQuotaProviderTransport.BridgePush },
                new FakeAiQuotaProvider(AiQuotaProviderKind.OpenCodeGo, "OpenCode Go") { Transport = AiQuotaProviderTransport.HttpPull },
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

        /// <summary>只留一个网页源启用，其余关掉，把队列收缩成单元素便于断言。</summary>
        /// <param name="kind">要保留的来源。</param>
        public void EnableOnly(AiQuotaProviderKind kind)
        {
            Settings.GeminiWebEnabled = kind == AiQuotaProviderKind.GeminiWeb;
            Settings.AntigravityWebEnabled = kind == AiQuotaProviderKind.AntigravityWeb;
            Settings.StitchWebEnabled = kind == AiQuotaProviderKind.StitchWeb;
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

        public async Task<HttpResponseMessage> GetPlanAsync(string? token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, QuotaBridgeServer.PlanPath);

            if (token is not null)
            {
                request.Headers.TryAddWithoutValidation(QuotaBridgeProtocol.TokenHeaderName, token);
            }

            return await Client.SendAsync(request, TestRuntime.Token).ConfigureAwait(false);
        }

        public async Task<HttpResponseMessage> PostIngestAsync(QuotaBridgeIngestRequest request, string? token)
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, QuotaBridgeServer.IngestPath)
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

        /// <summary>读本轮计划的任务列表：至多一条常规任务，其后是手动排队任务。</summary>
        /// <param name="token">持久令牌。</param>
        public async Task<JsonElement[]> ReadTaskListAsync(string token)
        {
            using HttpResponseMessage response = await GetPlanAsync(token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestRuntime.Token));
            return [.. document.RootElement.GetProperty("tasks").EnumerateArray().Select(task => task.Clone())];
        }

        /// <summary>读本轮唯一的那条任务；队列为空时直接失败。</summary>
        /// <param name="token">持久令牌。</param>
        public async Task<JsonElement> ReadSingleTaskAsync(string token)
        {
            JsonElement[] tasks = await ReadTaskListAsync(token);
            Assert.Single(tasks);
            return tasks[0];
        }

        /// <summary>读本轮下发任务的来源。</summary>
        /// <param name="token">持久令牌。</param>
        public async Task<AiQuotaProviderKind> ReadSingleProviderAsync(string token)
        {
            string name = (await ReadSingleTaskAsync(token)).GetProperty("provider").GetString()!;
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
