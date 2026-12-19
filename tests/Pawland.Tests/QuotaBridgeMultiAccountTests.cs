using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Pawland.Core.AiQuota;
using Pawland.Core.AiQuota.Bridge;
using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;
using Pawland.Core.Diagnostics;
using Pawland.Core.Settings;

namespace Pawland.Tests;

/// <summary>
/// 本地回环桥接协议 v3 多账号调度、全量账号同步与双端识别测试
/// </summary>
public sealed class QuotaBridgeMultiAccountTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 18, 10, 0, 0, TimeSpan.FromHours(8));

    private static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(
        AiQuotaSettings.DefaultStaggeredPollIntervalMinutes * 60);

    private const string GeminiBodyPrimary =
        """
        )]}'
        [{"data":{"viewer":{"rpcs":{"getUsageInfo":{"subscriptionTier":"TIER1","pools":[
          {"poolId":"GXU_FIVE_HOURLY","gxu":{"percentageUsed":0.25,"windowRefreshesAt":"2026-12-18T15:00:00Z"}}
        ]}}}}}]
        """;

    private const string GeminiBodyWork =
        """
        )]}'
        [{"data":{"viewer":{"rpcs":{"getUsageInfo":{"subscriptionTier":"TIER1","pools":[
          {"poolId":"GXU_FIVE_HOURLY","gxu":{"percentageUsed":0.82,"windowRefreshesAt":"2026-12-18T16:00:00Z"}}
        ]}}}}}]
        """;

    [Fact]
    public async Task Plan_DualGoogleAccountsRotateIndependentlyWithAccountMetadataAndManualIsolation()
    {
        await using BridgeHost host = BridgeHost.StartDualGoogle();
        string token = await host.PairAsync();

        // 首次轮询按顺序先派发 default 账号的 Gemini，并附带邮箱提示与 Multi-Login 槽位索引。
        JsonElement first = Assert.Single(await host.ReadPlanTasksAsync(token));
        Assert.Equal(QuotaBridgeProtocol.DefaultAccountId, first.GetProperty("accountId").GetString());
        Assert.Equal("GeminiWeb", first.GetProperty("provider").GetString());
        Assert.Equal("user1@example.com", first.GetProperty("accountHint").GetString());
        Assert.Equal(0, first.GetProperty("authUser").GetInt32());
        Assert.False(first.TryGetProperty("manual", out _));

        // 推进一个常规间隔后轮转到 default 账号的 Stitch。
        host.Advance(DefaultInterval);
        JsonElement second = Assert.Single(await host.ReadPlanTasksAsync(token));
        Assert.Equal(QuotaBridgeProtocol.DefaultAccountId, second.GetProperty("accountId").GetString());
        Assert.Equal("StitchWeb", second.GetProperty("provider").GetString());
        Assert.Equal("user1@example.com", second.GetProperty("accountHint").GetString());
        Assert.Equal(0, second.GetProperty("authUser").GetInt32());

        // 再推进一个常规间隔轮转到 acc_work 账号的 Gemini，元数据与主账号完全隔离。
        host.Advance(DefaultInterval);
        JsonElement third = Assert.Single(await host.ReadPlanTasksAsync(token));
        Assert.Equal("acc_work", third.GetProperty("accountId").GetString());
        Assert.Equal("GeminiWeb", third.GetProperty("provider").GetString());
        Assert.Equal("work@example.com", third.GetProperty("accountHint").GetString());
        Assert.Equal(2, third.GetProperty("authUser").GetInt32());

        // 手动刷新 acc_work 的 Gemini 不影响 default 账号的排队状态。
        QuotaEntryKey defaultGemini = QuotaEntryKey.Create(QuotaBridgeProtocol.DefaultAccountId, AiQuotaProviderKind.GeminiWeb);
        QuotaEntryKey workGemini = QuotaEntryKey.Create("acc_work", AiQuotaProviderKind.GeminiWeb);
        QuotaEntryKey workAntigravity = QuotaEntryKey.Create("acc_work", AiQuotaProviderKind.AntigravityWeb);

        host.Server.RequestRefresh(workGemini);
        Assert.True(host.Server.IsRefreshQueued(workGemini));
        Assert.True(host.Server.IsRefreshAwaitingPlan(workGemini));
        Assert.False(host.Server.IsRefreshQueued(defaultGemini));
        Assert.False(host.Server.IsRefreshAwaitingPlan(defaultGemini));

        JsonElement manual = Assert.Single(await host.ReadPlanTasksAsync(token));
        Assert.Equal("acc_work", manual.GetProperty("accountId").GetString());
        Assert.Equal("GeminiWeb", manual.GetProperty("provider").GetString());
        Assert.Equal("work@example.com", manual.GetProperty("accountHint").GetString());
        Assert.Equal(2, manual.GetProperty("authUser").GetInt32());
        Assert.True(manual.GetProperty("manual").GetBoolean());

        // 按账号批量刷新仅入队该账号下已启用条目。
        host.Server.RequestRefreshAccount("acc_work");
        Assert.True(host.Server.IsRefreshAwaitingPlan(workGemini));
        Assert.True(host.Server.IsRefreshAwaitingPlan(workAntigravity));
        Assert.False(host.Server.IsRefreshAwaitingPlan(defaultGemini));

        JsonElement[] accountBatch = await host.ReadPlanTasksAsync(token);
        Assert.Equal(2, accountBatch.Length);
        Assert.All(accountBatch, task =>
        {
            Assert.Equal("acc_work", task.GetProperty("accountId").GetString());
            Assert.True(task.GetProperty("manual").GetBoolean());
        });

        // 无参 RequestRefresh 将跨账号全部已启用网页条目一并入队。
        host.Server.RequestRefresh();
        JsonElement[] allManual = await host.ReadPlanTasksAsync(token);
        Assert.Equal(4, allManual.Length);
        Assert.Equal(
            ["default:GeminiWeb", "default:StitchWeb", "acc_work:GeminiWeb", "acc_work:AntigravityWeb"],
            allManual.Select(task => $"{task.GetProperty("accountId").GetString()}:{task.GetProperty("provider").GetString()}"));
    }

    [Fact]
    public async Task Ingest_DualGoogleAccountsStoreSnapshotsIndependentlyAndPreserveV1DefaultFallback()
    {
        await using BridgeHost host = BridgeHost.StartDualGoogle();
        string token = await host.PairAsync();

        QuotaEntryKey defaultGemini = QuotaEntryKey.Create(QuotaBridgeProtocol.DefaultAccountId, AiQuotaProviderKind.GeminiWeb);
        QuotaEntryKey workGemini = QuotaEntryKey.Create("acc_work", AiQuotaProviderKind.GeminiWeb);

        host.Server.RequestRefresh(defaultGemini);
        host.Server.RequestRefresh(workGemini);

        // v1 客户端缺省 accountId 时兼容落入 default 账号。
        using (HttpResponseMessage v1Response = await host.PostIngestAsync(
            new QuotaBridgeIngestRequest
            {
                Provider = "GeminiWeb",
                Body = GeminiBodyPrimary,
                AccountHint = "user1@example.com",
                ScriptVersion = "0.4.0",
            },
            token))
        {
            Assert.Equal(HttpStatusCode.OK, v1Response.StatusCode);
            using JsonDocument doc = JsonDocument.Parse(await v1Response.Content.ReadAsStringAsync(TestRuntime.Token));
            Assert.True(doc.RootElement.GetProperty("accepted").GetBoolean());
            Assert.True(doc.RootElement.GetProperty("succeeded").GetBoolean());
            Assert.Equal(QuotaBridgeProtocol.DefaultAccountId, doc.RootElement.GetProperty("accountId").GetString());
            Assert.Equal("GeminiWeb", doc.RootElement.GetProperty("provider").GetString());
        }

        // default 摄入完成仅清除 default 的队列，不误清 acc_work。
        Assert.False(host.Server.IsRefreshQueued(defaultGemini));
        Assert.True(host.Server.IsRefreshQueued(workGemini));

        // v2 客户端传入 acc_work 写入独立快照槽位。
        using (HttpResponseMessage v2Response = await host.PostIngestAsync(
            new QuotaBridgeIngestRequest
            {
                AccountId = "acc_work",
                Provider = "GeminiWeb",
                Body = GeminiBodyWork,
                AccountHint = "work@example.com",
                ScriptVersion = "1.0.0",
            },
            token,
            clientKind: QuotaBridgeProtocol.ClientKindExtension))
        {
            Assert.Equal(HttpStatusCode.OK, v2Response.StatusCode);
            using JsonDocument doc = JsonDocument.Parse(await v2Response.Content.ReadAsStringAsync(TestRuntime.Token));
            Assert.True(doc.RootElement.GetProperty("accepted").GetBoolean());
            Assert.True(doc.RootElement.GetProperty("succeeded").GetBoolean());
            Assert.Equal("acc_work", doc.RootElement.GetProperty("accountId").GetString());
        }

        Assert.False(host.Server.IsRefreshQueued(workGemini));

        AiQuotaSnapshot primarySnapshot = Assert.IsType<AiQuotaSnapshot>(host.Capsules.FindSnapshot(defaultGemini));
        AiQuotaSnapshot workSnapshot = Assert.IsType<AiQuotaSnapshot>(host.Capsules.FindSnapshot(workGemini));

        Assert.Equal(QuotaBridgeProtocol.DefaultAccountId, primarySnapshot.AccountId);
        Assert.Equal(75.0, primarySnapshot.Windows[0].RemainingPercent!.Value, 6);
        Assert.Equal("个人号", primarySnapshot.AccountLabel);

        Assert.Equal("acc_work", workSnapshot.AccountId);
        Assert.Equal(18.0, workSnapshot.Windows[0].RemainingPercent!.Value, 6);
        Assert.Equal("工作号", workSnapshot.AccountLabel);

        // 未配置的账号 ID 摄入不生效，响应仍回传规范化后的 accountId。
        using (HttpResponseMessage unknownAccount = await host.PostIngestAsync(
            new QuotaBridgeIngestRequest
            {
                AccountId = "acc_missing",
                Provider = "GeminiWeb",
                Body = GeminiBodyWork,
            },
            token))
        {
            Assert.Equal(HttpStatusCode.OK, unknownAccount.StatusCode);
            using JsonDocument doc = JsonDocument.Parse(await unknownAccount.Content.ReadAsStringAsync(TestRuntime.Token));
            Assert.True(doc.RootElement.GetProperty("accepted").GetBoolean());
            Assert.False(doc.RootElement.GetProperty("succeeded").GetBoolean());
            Assert.Equal("acc_missing", doc.RootElement.GetProperty("accountId").GetString());
        }

        // 日志绝不记录邮箱原文。
        string logText = host.ReadAllLogs();
        Assert.DoesNotContain("user1@example.com", logText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("work@example.com", logText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Accounts_ReturnsMultiAccountEntriesInCustomDisplayOrderWithMetadata()
    {
        await using BridgeHost host = BridgeHost.StartDualGoogle();
        string token = await host.PairAsync();

        QuotaEntryKey defaultGemini = QuotaEntryKey.Create(QuotaBridgeProtocol.DefaultAccountId, AiQuotaProviderKind.GeminiWeb);
        QuotaEntryKey defaultStitch = QuotaEntryKey.Create(QuotaBridgeProtocol.DefaultAccountId, AiQuotaProviderKind.StitchWeb);
        QuotaEntryKey workGemini = QuotaEntryKey.Create("acc_work", AiQuotaProviderKind.GeminiWeb);
        QuotaEntryKey workAntigravity = QuotaEntryKey.Create("acc_work", AiQuotaProviderKind.AntigravityWeb);

        host.Settings.SetDisplayOrder([workGemini, defaultStitch, workAntigravity, defaultGemini]);

        using (HttpResponseMessage ingest = await host.PostIngestAsync(
            new QuotaBridgeIngestRequest
            {
                AccountId = "acc_work",
                Provider = "GeminiWeb",
                Body = GeminiBodyWork,
            },
            token))
        {
            Assert.Equal(HttpStatusCode.OK, ingest.StatusCode);
        }

        using HttpResponseMessage response = await host.GetAccountsAsync(token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using JsonDocument doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestRuntime.Token));
        JsonElement root = doc.RootElement;
        Assert.Equal(QuotaBridgeProtocol.Version, root.GetProperty("protocol").GetInt32());

        JsonElement[] items = [.. root.GetProperty("accounts").EnumerateArray()];
        Assert.Equal(4, items.Length);
        Assert.Equal(
            ["acc_work:GeminiWeb", "default:StitchWeb", "acc_work:AntigravityWeb", "default:GeminiWeb"],
            items.Select(item => $"{item.GetProperty("accountId").GetString()}:{item.GetProperty("provider").GetString()}"));

        JsonElement first = items[0];
        Assert.Equal("Google", first.GetProperty("family").GetString());
        Assert.Equal("工作号", first.GetProperty("label").GetString());
        Assert.Equal("work@example.com", first.GetProperty("accountHint").GetString());
        Assert.Equal(2, first.GetProperty("authUser").GetInt32());
        Assert.True(first.GetProperty("enabled").GetBoolean());
        Assert.True(first.GetProperty("succeeded").GetBoolean());
        Assert.Contains("82%", first.GetProperty("summary").GetString()!, StringComparison.Ordinal);

        JsonElement second = items[1];
        Assert.Equal("Google", second.GetProperty("family").GetString());
        Assert.Equal("个人号", second.GetProperty("label").GetString());
        Assert.Equal("user1@example.com", second.GetProperty("accountHint").GetString());
        Assert.Equal(0, second.GetProperty("authUser").GetInt32());
        Assert.False(second.TryGetProperty("succeeded", out _));
    }

    [Fact]
    public async Task SyncAccounts_RequiresAuthAndAllowsOnlyGetAndPut()
    {
        await using BridgeHost host = BridgeHost.StartDualGoogle();
        int syncedCount = 0;
        host.Server.AccountsSynced += (_, _) => syncedCount++;

        var emptyPayload = new QuotaBridgeSyncAccountsRequest();

        using (HttpResponseMessage missing = await host.PutSyncAccountsAsync(emptyPayload, token: null))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);
        }

        using (HttpResponseMessage wrong = await host.PutSyncAccountsAsync(emptyPayload, token: "wrong-token"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        }

        Assert.Equal(0, syncedCount);

        string token = await host.PairAsync();

        using var postRequest = new HttpRequestMessage(HttpMethod.Post, QuotaBridgeServer.AccountsPath)
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json"),
        };
        postRequest.Headers.TryAddWithoutValidation(QuotaBridgeProtocol.TokenHeaderName, token);

        using HttpResponseMessage postResponse = await host.Client.SendAsync(postRequest, TestRuntime.Token);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, postResponse.StatusCode);
        Assert.Equal(["GET", "PUT"], postResponse.Content.Headers.Allow.Order(StringComparer.Ordinal));

        using var deleteRequest = new HttpRequestMessage(HttpMethod.Delete, QuotaBridgeServer.AccountsPath);
        deleteRequest.Headers.TryAddWithoutValidation(QuotaBridgeProtocol.TokenHeaderName, token);

        using HttpResponseMessage deleteResponse = await host.Client.SendAsync(deleteRequest, TestRuntime.Token);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, deleteResponse.StatusCode);
        Assert.Equal(["GET", "PUT"], deleteResponse.Content.Headers.Allow.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task SyncAccounts_RejectsInvalidPayloadsWith400WithoutMutatingState()
    {
        await using BridgeHost host = BridgeHost.StartDualGoogle();
        string token = await host.PairAsync();
        int syncedCount = 0;
        host.Server.AccountsSynced += (_, _) => syncedCount++;

        int initialCount = host.Settings.Accounts.Count;

        // 非法 JSON 与 null accounts。
        foreach (string rawJson in new[] { "{", """{"accounts": null}""" })
        {
            using HttpResponseMessage badJson = await host.PutRawAccountsAsync(rawJson, token);
            Assert.Equal(HttpStatusCode.BadRequest, badJson.StatusCode);
        }

        // 拒绝 OpenCodeGo、未知家族、数字家族枚举、未知来源、跨家族错配与空来源。
        QuotaBridgeSyncAccountsRequest[] invalidRequests =
        [
            new QuotaBridgeSyncAccountsRequest
            {
                Accounts =
                [
                    new QuotaBridgeSyncAccountItem
                    {
                        AccountId = "acc_api",
                        Family = "OpenCodeGo",
                        Providers = [new QuotaBridgeSyncProviderItem { Provider = "OpenCodeGo", Enabled = true }],
                    },
                ],
            },
            new QuotaBridgeSyncAccountsRequest
            {
                Accounts =
                [
                    new QuotaBridgeSyncAccountItem
                    {
                        AccountId = "acc_unknown",
                        Family = "Claude",
                        Providers = [new QuotaBridgeSyncProviderItem { Provider = "GeminiWeb", Enabled = true }],
                    },
                ],
            },
            new QuotaBridgeSyncAccountsRequest
            {
                Accounts =
                [
                    new QuotaBridgeSyncAccountItem
                    {
                        AccountId = "acc_num",
                        Family = "0",
                        Providers = [new QuotaBridgeSyncProviderItem { Provider = "GeminiWeb", Enabled = true }],
                    },
                ],
            },
            new QuotaBridgeSyncAccountsRequest
            {
                Accounts =
                [
                    new QuotaBridgeSyncAccountItem
                    {
                        AccountId = "acc_bad_provider",
                        Family = "Google",
                        Providers = [new QuotaBridgeSyncProviderItem { Provider = "ClaudeWeb", Enabled = true }],
                    },
                ],
            },
            new QuotaBridgeSyncAccountsRequest
            {
                Accounts =
                [
                    new QuotaBridgeSyncAccountItem
                    {
                        AccountId = "acc_mismatch",
                        Family = "Google",
                        Providers = [new QuotaBridgeSyncProviderItem { Provider = "WorkBuddy", Enabled = true }],
                    },
                ],
            },
            new QuotaBridgeSyncAccountsRequest
            {
                Accounts =
                [
                    new QuotaBridgeSyncAccountItem
                    {
                        AccountId = "acc_empty",
                        Family = "WorkBuddy",
                        Providers = [],
                    },
                ],
            },
            new QuotaBridgeSyncAccountsRequest
            {
                Accounts =
                [
                    new QuotaBridgeSyncAccountItem
                    {
                        AccountId = " acc_dup ",
                        Family = "Google",
                        Providers = [new QuotaBridgeSyncProviderItem { Provider = "GeminiWeb", Enabled = true }],
                    },
                    new QuotaBridgeSyncAccountItem
                    {
                        AccountId = "acc_dup",
                        Family = "Google",
                        Providers = [new QuotaBridgeSyncProviderItem { Provider = "StitchWeb", Enabled = true }],
                    },
                ],
            },
        ];

        foreach (QuotaBridgeSyncAccountsRequest invalid in invalidRequests)
        {
            using HttpResponseMessage badResponse = await host.PutSyncAccountsAsync(invalid, token);
            Assert.Equal(HttpStatusCode.BadRequest, badResponse.StatusCode);
        }

        // 超过 20 个账号返回 400。
        var oversized = new QuotaBridgeSyncAccountsRequest();
        for (int index = 0; index < 21; index++)
        {
            oversized.Accounts.Add(new QuotaBridgeSyncAccountItem
            {
                AccountId = $"acc_{index}",
                Family = "Google",
                Providers = [new QuotaBridgeSyncProviderItem { Provider = "GeminiWeb", Enabled = true }],
            });
        }

        using (HttpResponseMessage overResponse = await host.PutSyncAccountsAsync(oversized, token))
        {
            Assert.Equal(HttpStatusCode.BadRequest, overResponse.StatusCode);
        }

        Assert.Equal(0, syncedCount);
        Assert.Equal(initialCount, host.Settings.Accounts.Count);
    }

    [Fact]
    public async Task SyncAccounts_ReplacesBridgeAccountsPreservesOpenCodeGoAndOrderAndCleansRemovedCache()
    {
        const string validAvatar = "https://lh3.googleusercontent.com/a/valid-avatar=s96-c";
        const string ggphtAvatar = "https://yt3.ggpht.com/a/valid-ggpht=s96-c";
        const string rejectedAvatar = "https://evil.example.com/phish.png";

        await using BridgeHost host = BridgeHost.StartDualGoogle();
        string token = await host.PairAsync();
        int syncedCount = 0;
        host.Server.AccountsSynced += (_, _) => syncedCount++;

        QuotaEntryKey defaultGemini = QuotaEntryKey.Create(QuotaBridgeProtocol.DefaultAccountId, AiQuotaProviderKind.GeminiWeb);
        QuotaEntryKey defaultStitch = QuotaEntryKey.Create(QuotaBridgeProtocol.DefaultAccountId, AiQuotaProviderKind.StitchWeb);
        QuotaEntryKey workGemini = QuotaEntryKey.Create("acc_work", AiQuotaProviderKind.GeminiWeb);
        QuotaEntryKey workAntigravity = QuotaEntryKey.Create("acc_work", AiQuotaProviderKind.AntigravityWeb);
        QuotaEntryKey openCodeKey = QuotaEntryKey.Create(QuotaBridgeProtocol.DefaultAccountId, AiQuotaProviderKind.OpenCodeGo);

        host.Settings.SetDisplayOrder([workGemini, openCodeKey, defaultGemini, workAntigravity, defaultStitch]);

        // 预先写入快照缓存：保留 acc_work:GeminiWeb，移除 default:GeminiWeb。
        using (HttpResponseMessage ingestKeep = await host.PostIngestAsync(
            new QuotaBridgeIngestRequest { AccountId = "acc_work", Provider = "GeminiWeb", Body = GeminiBodyWork },
            token))
        {
            Assert.Equal(HttpStatusCode.OK, ingestKeep.StatusCode);
        }

        using (HttpResponseMessage ingestDrop = await host.PostIngestAsync(
            new QuotaBridgeIngestRequest { AccountId = QuotaBridgeProtocol.DefaultAccountId, Provider = "GeminiWeb", Body = GeminiBodyPrimary },
            token))
        {
            Assert.Equal(HttpStatusCode.OK, ingestDrop.StatusCode);
        }

        Assert.NotNull(host.Capsules.FindSnapshot(workGemini));
        Assert.NotNull(host.Capsules.FindSnapshot(defaultGemini));

        var payload = new QuotaBridgeSyncAccountsRequest
        {
            Accounts =
            [
                new QuotaBridgeSyncAccountItem
                {
                    AccountId = "acc_work",
                    Family = "Google",
                    Label = "工作号",
                    AccountHint = "work@example.com",
                    AuthUser = 2,
                    AvatarUrl = validAvatar,
                    Providers =
                    [
                        new QuotaBridgeSyncProviderItem { Provider = "GeminiWeb", Enabled = true },
                    ],
                },
                new QuotaBridgeSyncAccountItem
                {
                    AccountId = "acc_fresh",
                    Family = "Google",
                    Label = "新账号",
                    AccountHint = "fresh@example.com",
                    AuthUser = 150,
                    AvatarUrl = rejectedAvatar,
                    Providers =
                    [
                        new QuotaBridgeSyncProviderItem { Provider = "StitchWeb", Enabled = false },
                    ],
                },
                new QuotaBridgeSyncAccountItem
                {
                    AccountId = "acc_ggpht",
                    Family = "Google",
                    Label = "备用号",
                    AccountHint = "alt@example.com",
                    AuthUser = 1,
                    AvatarUrl = ggphtAvatar,
                    Providers =
                    [
                        new QuotaBridgeSyncProviderItem { Provider = "AntigravityWeb", Enabled = true },
                    ],
                },
                new QuotaBridgeSyncAccountItem
                {
                    AccountId = QuotaBridgeProtocol.DefaultAccountId,
                    Family = "WorkBuddy",
                    Label = "积分",
                    Providers =
                    [
                        new QuotaBridgeSyncProviderItem { Provider = "WorkBuddy", Enabled = true },
                    ],
                },
                new QuotaBridgeSyncAccountItem
                {
                    AccountId = QuotaBridgeProtocol.DefaultAccountId,
                    Family = "DeepSeekWeb",
                    Label = "深度求索",
                    Providers =
                    [
                        new QuotaBridgeSyncProviderItem { Provider = "DeepSeekWeb", Enabled = true },
                    ],
                },
            ],
        };

        using (HttpResponseMessage syncResponse = await host.PutSyncAccountsAsync(
            payload,
            token,
            clientKind: QuotaBridgeProtocol.ClientKindExtension))
        {
            Assert.Equal(HttpStatusCode.OK, syncResponse.StatusCode);
            using JsonDocument doc = JsonDocument.Parse(await syncResponse.Content.ReadAsStringAsync(TestRuntime.Token));
            Assert.True(doc.RootElement.GetProperty("accepted").GetBoolean());
            Assert.Equal(5, doc.RootElement.GetProperty("accountCount").GetInt32());
            Assert.Equal(5, doc.RootElement.GetProperty("entryCount").GetInt32());
        }

        Assert.Equal(1, syncedCount);

        // OpenCodeGo 完整保留。
        QuotaAccountConfig openCodeAccount = Assert.IsType<QuotaAccountConfig>(
            host.Settings.FindAccount(QuotaAccountFamily.OpenCodeGo, QuotaBridgeProtocol.DefaultAccountId));
        Assert.Equal("API Key", openCodeAccount.Label);

        // 展示顺序：保留既有条目顺序，剔除已移除条目，新增条目追加至末尾。
        QuotaEntryKey freshStitch = QuotaEntryKey.Create("acc_fresh", AiQuotaProviderKind.StitchWeb);
        QuotaEntryKey ggphtAntigravity = QuotaEntryKey.Create("acc_ggpht", AiQuotaProviderKind.AntigravityWeb);
        QuotaEntryKey workBuddy = QuotaEntryKey.Create(QuotaBridgeProtocol.DefaultAccountId, AiQuotaProviderKind.WorkBuddy);
        QuotaEntryKey deepSeek = QuotaEntryKey.Create(QuotaBridgeProtocol.DefaultAccountId, AiQuotaProviderKind.DeepSeekWeb);
        Assert.Equal(
            [workGemini, openCodeKey, freshStitch, ggphtAntigravity, workBuddy, deepSeek],
            host.Settings.ResolveOrderedEntries());

        // 已移除条目缓存被彻底清理，保留条目缓存不受影响。
        Assert.Null(host.Capsules.FindSnapshot(defaultGemini));
        Assert.NotNull(host.Capsules.FindSnapshot(workGemini));

        AiQuotaCacheState? persistedCache = host.LoadCache();
        Assert.NotNull(persistedCache);
        Assert.Null(persistedCache.Find(defaultGemini));
        Assert.NotNull(persistedCache.Find(workGemini));

        // 头像白名单与 AuthUser 越界规范化通过 GET /v1/bridge/accounts 验证。
        using (HttpResponseMessage listResponse = await host.GetAccountsAsync(token))
        {
            Assert.Equal(HttpStatusCode.OK, listResponse.StatusCode);
            using JsonDocument doc = JsonDocument.Parse(await listResponse.Content.ReadAsStringAsync(TestRuntime.Token));
            JsonElement[] items = [.. doc.RootElement.GetProperty("accounts").EnumerateArray()];

            JsonElement workItem = Assert.Single(items, item => item.GetProperty("accountId").GetString() == "acc_work");
            Assert.Equal(validAvatar, workItem.GetProperty("avatarUrl").GetString());
            Assert.Equal(2, workItem.GetProperty("authUser").GetInt32());

            JsonElement freshItem = Assert.Single(items, item => item.GetProperty("accountId").GetString() == "acc_fresh");
            Assert.False(freshItem.TryGetProperty("avatarUrl", out _));
            Assert.False(freshItem.TryGetProperty("authUser", out _));
            Assert.False(freshItem.GetProperty("enabled").GetBoolean());

            JsonElement ggphtItem = Assert.Single(items, item => item.GetProperty("accountId").GetString() == "acc_ggpht");
            Assert.Equal(ggphtAvatar, ggphtItem.GetProperty("avatarUrl").GetString());
        }

        // 日志绝不记录邮箱原文或头像 URL。
        string logText = host.ReadAllLogs();
        Assert.DoesNotContain("work@example.com", logText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("fresh@example.com", logText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("alt@example.com", logText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(validAvatar, logText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(ggphtAvatar, logText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(rejectedAvatar, logText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("googleusercontent.com", logText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SyncAccounts_CustomCallbackIsInvokedAndDrivesResponseAndEvent()
    {
        string directory = Path.Combine(Path.GetTempPath(), "PawlandTests", Guid.NewGuid().ToString("N"));
        try
        {
            var settings = new AiQuotaSettings();
            var capsules = new AiQuotaCapsuleService(
                settings,
                [new FakeAiQuotaProvider(AiQuotaProviderKind.GeminiWeb, "Gemini")],
                new JsonFileCache<AiQuotaCacheState>(
                    Path.Combine(directory, "cache.json"),
                    CapsulesJsonContext.Default.AiQuotaCacheState));
            var auth = new QuotaBridgeAuth(new InMemorySecretStore());

            IReadOnlyList<QuotaAccountConfig>? captured = null;
            using var server = new QuotaBridgeServer(
                auth,
                new UserscriptQuotaIngestor(),
                capsules,
                port: 0,
                syncBridgeAccounts: accounts =>
                {
                    captured = accounts;
                    return new QuotaBridgeAccountsSyncSummary(accounts.Count, 2, []);
                });
            Assert.True(server.Start());

            int eventCount = 0;
            server.AccountsSynced += (_, _) => eventCount++;

            using var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false };
            using var client = new HttpClient(handler)
            {
                BaseAddress = new Uri($"http://127.0.0.1:{server.BoundPort}"),
                Timeout = TimeSpan.FromSeconds(15),
            };

            string code = auth.IssuePairingCode(QuotaBridgeAuth.DefaultPairingCodeLifetime);
            using var pairContent = new StringContent(
                JsonSerializer.Serialize(
                    new QuotaBridgePairRequest { Code = code },
                    BridgeJsonContext.Default.QuotaBridgePairRequest),
                Encoding.UTF8,
                "application/json");
            using HttpResponseMessage pairResp = await client.PostAsync(QuotaBridgeServer.PairApiPath, pairContent, TestRuntime.Token);
            using JsonDocument pairDoc = JsonDocument.Parse(await pairResp.Content.ReadAsStringAsync(TestRuntime.Token));
            string token = pairDoc.RootElement.GetProperty("token").GetString()!;

            var payload = new QuotaBridgeSyncAccountsRequest
            {
                Accounts =
                [
                    new QuotaBridgeSyncAccountItem
                    {
                        AccountId = "acc_custom",
                        Family = "Google",
                        Label = "自定义回调",
                        Providers =
                        [
                            new QuotaBridgeSyncProviderItem { Provider = "GeminiWeb", Enabled = true },
                            new QuotaBridgeSyncProviderItem { Provider = "StitchWeb", Enabled = false },
                        ],
                    },
                ],
            };

            using var request = new HttpRequestMessage(HttpMethod.Put, QuotaBridgeServer.AccountsPath)
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(payload, BridgeJsonContext.Default.QuotaBridgeSyncAccountsRequest),
                    Encoding.UTF8,
                    "application/json"),
            };
            request.Headers.TryAddWithoutValidation(QuotaBridgeProtocol.TokenHeaderName, token);

            using HttpResponseMessage response = await client.SendAsync(request, TestRuntime.Token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            using JsonDocument doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestRuntime.Token));
            Assert.True(doc.RootElement.GetProperty("accepted").GetBoolean());
            Assert.Equal(1, doc.RootElement.GetProperty("accountCount").GetInt32());
            Assert.Equal(2, doc.RootElement.GetProperty("entryCount").GetInt32());
            Assert.Equal(1, eventCount);
            Assert.NotNull(captured);
            QuotaAccountConfig syncedAccount = Assert.Single(captured!);
            Assert.Equal("acc_custom", syncedAccount.Id);
            Assert.Equal(QuotaAccountFamily.Google, syncedAccount.Family);
            Assert.Equal(2, syncedAccount.Providers.Count);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ClientKindHeader_UpdatesRuntimeStateAndBridgeStatusWording()
    {
        Assert.Equal(QuotaBridgeProtocol.ClientKindExtension, QuotaBridgeProtocol.NormalizeClientKind(" extension "));
        Assert.Equal(QuotaBridgeProtocol.ClientKindExtension, QuotaBridgeProtocol.NormalizeClientKind("EXTENSION"));
        Assert.Equal(QuotaBridgeProtocol.ClientKindUserscript, QuotaBridgeProtocol.NormalizeClientKind("Userscript"));
        Assert.Null(QuotaBridgeProtocol.NormalizeClientKind(null));
        Assert.Null(QuotaBridgeProtocol.NormalizeClientKind("   "));
        Assert.Null(QuotaBridgeProtocol.NormalizeClientKind("desktop"));

        await using BridgeHost host = BridgeHost.StartDualGoogle();
        string token = await host.PairAsync();

        using (HttpResponseMessage extPlan = await host.GetPlanAsync(
            token,
            pollSeconds: "30",
            scriptVersion: "1.0.0",
            clientKind: "Extension"))
        {
            Assert.Equal(HttpStatusCode.OK, extPlan.StatusCode);
        }

        Assert.Equal(QuotaBridgeProtocol.ClientKindExtension, host.Server.ClientKind);
        Assert.Equal(QuotaBridgeProtocol.ClientKindExtension, host.Server.SyncState.ClientKind);
        Assert.Equal("1.0.0", host.Server.LastScriptVersion);
        Assert.Equal(30, host.Server.ScriptPollIntervalSeconds);

        string extOnline = AiQuotaSettingsText.FormatBridgeStatus(
            paired: true,
            port: host.Server.BoundPort,
            failureReason: null,
            state: host.Server.SyncState,
            now: Start.AddSeconds(12));
        Assert.StartsWith("扩展在线 · v1.0.0", extOnline, StringComparison.Ordinal);

        string extOffline = AiQuotaSettingsText.FormatBridgeStatus(
            paired: true,
            port: host.Server.BoundPort,
            failureReason: null,
            state: host.Server.SyncState,
            now: Start.AddMinutes(5));
        Assert.StartsWith("扩展已离线 · v1.0.0", extOffline, StringComparison.Ordinal);
        Assert.Contains("请确认浏览器正在运行", extOffline, StringComparison.Ordinal);

        // 非法客户端类型头不覆盖已知有效值。
        using (HttpResponseMessage invalidKind = await host.GetPlanAsync(token, clientKind: "unknown"))
        {
            Assert.Equal(HttpStatusCode.OK, invalidKind.StatusCode);
        }

        Assert.Equal(QuotaBridgeProtocol.ClientKindExtension, host.Server.ClientKind);

        // 切换为 userscript 后，状态文案随之切换为「脚本在线 / 脚本已离线」。
        using (HttpResponseMessage scriptPlan = await host.GetPlanAsync(
            token,
            pollSeconds: "60",
            scriptVersion: "0.4.0",
            clientKind: QuotaBridgeProtocol.ClientKindUserscript))
        {
            Assert.Equal(HttpStatusCode.OK, scriptPlan.StatusCode);
        }

        Assert.Equal(QuotaBridgeProtocol.ClientKindUserscript, host.Server.ClientKind);

        string scriptOnline = AiQuotaSettingsText.FormatBridgeStatus(
            paired: true,
            port: host.Server.BoundPort,
            failureReason: null,
            state: host.Server.SyncState,
            now: Start.AddSeconds(12));
        Assert.StartsWith("脚本在线 · v0.4.0", scriptOnline, StringComparison.Ordinal);

        string scriptOffline = AiQuotaSettingsText.FormatBridgeStatus(
            paired: true,
            port: host.Server.BoundPort,
            failureReason: null,
            state: host.Server.SyncState,
            now: Start.AddMinutes(5));
        Assert.StartsWith("脚本已离线 · v0.4.0", scriptOffline, StringComparison.Ordinal);
        Assert.Contains("请保持已匹配网页开启", scriptOffline, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GoogleFlowAndAiStudioBilling_SyncPlanIngestAndPassThroughPlanNameInAccounts()
    {
        await using BridgeHost host = BridgeHost.StartDualGoogle();
        string token = await host.PairAsync();

        var syncPayload = new QuotaBridgeSyncAccountsRequest
        {
            Accounts =
            [
                new QuotaBridgeSyncAccountItem
                {
                    AccountId = "acc_flow",
                    Family = "Google",
                    Label = "创作号",
                    AccountHint = "creator@example.com",
                    AuthUser = 1,
                    Providers =
                    [
                        new QuotaBridgeSyncProviderItem { Provider = "GoogleFlowWeb", Enabled = true },
                        new QuotaBridgeSyncProviderItem { Provider = "AiStudioBillingWeb", Enabled = true },
                    ],
                },
            ],
        };

        using (HttpResponseMessage syncResponse = await host.PutSyncAccountsAsync(syncPayload, token))
        {
            Assert.Equal(HttpStatusCode.OK, syncResponse.StatusCode);
        }

        const string flowBody =
            """
            )]}'
            [["wrb.fr","nzlxg","[10050,true,1,3,null,100,[1796800000]]",null,null,null,"generic"]]
            """;
        const string creditsBody =
            """
            )]}'
            [[["grant-1",null,["USD","10"],["USD","5",300000000],["USD","4",700000000],null,[1],null,["1798000000"]]]]
            """;
        const string costBody =
            """
            )]}'
            [[["费用","$5.30"],["节省的费用","-$5.30"],["总费用","$0.00"]]]
            """;

        using (HttpResponseMessage flowIngest = await host.PostIngestAsync(
            new QuotaBridgeIngestRequest { AccountId = "acc_flow", Provider = "GoogleFlowWeb", Body = flowBody },
            token))
        {
            Assert.Equal(HttpStatusCode.OK, flowIngest.StatusCode);
        }

        using (HttpResponseMessage billingIngest = await host.PostIngestAsync(
            new QuotaBridgeIngestRequest
            {
                AccountId = "acc_flow",
                Provider = "AiStudioBillingWeb",
                Body = creditsBody,
                CostBody = costBody,
            },
            token))
        {
            Assert.Equal(HttpStatusCode.OK, billingIngest.StatusCode);
        }

        using HttpResponseMessage accountsResponse = await host.GetAccountsAsync(token);
        Assert.Equal(HttpStatusCode.OK, accountsResponse.StatusCode);

        using JsonDocument doc = JsonDocument.Parse(await accountsResponse.Content.ReadAsStringAsync(TestRuntime.Token));
        JsonElement[] items = [.. doc.RootElement.GetProperty("accounts").EnumerateArray()];
        Assert.Equal(2, items.Length);

        JsonElement flowItem = Assert.Single(items, item => item.GetProperty("provider").GetString() == "GoogleFlowWeb");
        Assert.Equal("Google", flowItem.GetProperty("family").GetString());
        Assert.Equal("Google Flow", flowItem.GetProperty("displayName").GetString());
        Assert.Equal("AI Ultra", flowItem.GetProperty("planName").GetString());
        Assert.Equal("剩余点数 10,050 点", flowItem.GetProperty("summary").GetString());

        JsonElement billingItem = Assert.Single(items, item => item.GetProperty("provider").GetString() == "AiStudioBillingWeb");
        Assert.Equal("Google", billingItem.GetProperty("family").GetString());
        Assert.Equal("Gemini API", billingItem.GetProperty("displayName").GetString());
        Assert.Equal("7 天内过期余额 $4.70 / $10.00 · 可用余额 $4.70 / $10.00 · 本月费用 $0.00", billingItem.GetProperty("summary").GetString());
        Assert.DoesNotContain("%", billingItem.GetProperty("summary").GetString()!, StringComparison.Ordinal);
    }

    /// <summary>
    /// 多账号桥接环回测试宿主
    /// </summary>
    private sealed class BridgeHost : IAsyncDisposable
    {
        private readonly string _directory;
        private readonly string _logDirectory;
        private readonly HostClock _clock;

        private readonly string _cachePath;

        private BridgeHost(
            string directory,
            string logDirectory,
            string cachePath,
            QuotaBridgeServer server,
            QuotaBridgeAuth auth,
            AiQuotaSettings settings,
            AiQuotaCapsuleService capsules,
            HttpClient client,
            HostClock clock)
        {
            _directory = directory;
            _logDirectory = logDirectory;
            _cachePath = cachePath;
            _clock = clock;
            Server = server;
            Auth = auth;
            Settings = settings;
            Capsules = capsules;
            Client = client;
        }

        public QuotaBridgeServer Server { get; }

        public QuotaBridgeAuth Auth { get; }

        public AiQuotaSettings Settings { get; }

        public AiQuotaCapsuleService Capsules { get; }

        public HttpClient Client { get; }

        public static BridgeHost StartDualGoogle()
        {
            string directory = Path.Combine(Path.GetTempPath(), "PawlandTests", Guid.NewGuid().ToString("N"));
            string logDirectory = Path.Combine(directory, "logs");
            var clock = new HostClock(Start);

            var settings = new AiQuotaSettings();
            settings.AddOrUpdateAccount(new QuotaAccountConfig
            {
                Id = QuotaBridgeProtocol.DefaultAccountId,
                Family = QuotaAccountFamily.Google,
                Label = "个人号",
                GoogleEmail = "user1@example.com",
                GoogleAuthUser = 0,
                Providers =
                [
                    new QuotaProviderBinding { Provider = AiQuotaProviderKind.GeminiWeb, Enabled = true },
                    new QuotaProviderBinding { Provider = AiQuotaProviderKind.StitchWeb, Enabled = true },
                ],
            });
            settings.AddOrUpdateAccount(new QuotaAccountConfig
            {
                Id = "acc_work",
                Family = QuotaAccountFamily.Google,
                Label = "工作号",
                GoogleEmail = "work@example.com",
                GoogleAuthUser = 2,
                Providers =
                [
                    new QuotaProviderBinding { Provider = AiQuotaProviderKind.GeminiWeb, Enabled = true },
                    new QuotaProviderBinding { Provider = AiQuotaProviderKind.AntigravityWeb, Enabled = true },
                ],
            });
            settings.AddOrUpdateAccount(new QuotaAccountConfig
            {
                Id = QuotaBridgeProtocol.DefaultAccountId,
                Family = QuotaAccountFamily.OpenCodeGo,
                Label = "API Key",
                Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.OpenCodeGo, Enabled = true }],
            });

            IAiQuotaProvider[] providers =
            [
                new FakeAiQuotaProvider(AiQuotaProviderKind.GeminiWeb, "Gemini") { Transport = AiQuotaProviderTransport.BridgePush },
                new FakeAiQuotaProvider(AiQuotaProviderKind.AntigravityWeb, "Antigravity") { Transport = AiQuotaProviderTransport.BridgePush },
                new FakeAiQuotaProvider(AiQuotaProviderKind.StitchWeb, "Stitch") { Transport = AiQuotaProviderTransport.BridgePush },
                new FakeAiQuotaProvider(AiQuotaProviderKind.GoogleFlowWeb, "Google Flow") { Transport = AiQuotaProviderTransport.BridgePush },
                new FakeAiQuotaProvider(AiQuotaProviderKind.AiStudioBillingWeb, "Gemini API") { Transport = AiQuotaProviderTransport.BridgePush },
                new FakeAiQuotaProvider(AiQuotaProviderKind.WorkBuddy, "WorkBuddy") { Transport = AiQuotaProviderTransport.BridgePush },
                new FakeAiQuotaProvider(AiQuotaProviderKind.DeepSeekWeb, "DeepSeek") { Transport = AiQuotaProviderTransport.BridgePush },
                new FakeAiQuotaProvider(AiQuotaProviderKind.OpenCodeGo, "OpenCode Go") { Transport = AiQuotaProviderTransport.HttpPull },
            ];

            string cachePath = Path.Combine(directory, "ai-quota-cache.json");
            var capsules = new AiQuotaCapsuleService(
                settings,
                providers,
                new JsonFileCache<AiQuotaCacheState>(
                    cachePath,
                    CapsulesJsonContext.Default.AiQuotaCacheState),
                () => clock.Now);

            var log = new Log(logDirectory, LogLevel.Debug);
            var auth = new QuotaBridgeAuth(new InMemorySecretStore(), () => clock.Now);
            var server = new QuotaBridgeServer(
                auth,
                new UserscriptQuotaIngestor(),
                capsules,
                port: 0,
                log: log,
                clock: () => clock.Now);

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

            return new BridgeHost(directory, logDirectory, cachePath, server, auth, settings, capsules, client, clock);
        }

        public void Advance(TimeSpan delta) => _clock.Now = _clock.Now.Add(delta);

        public async Task<string> PairAsync()
        {
            string code = Auth.IssuePairingCode(QuotaBridgeAuth.DefaultPairingCodeLifetime);
            using var content = new StringContent(
                JsonSerializer.Serialize(
                    new QuotaBridgePairRequest { Code = code, ScriptVersion = "1.0.0" },
                    BridgeJsonContext.Default.QuotaBridgePairRequest),
                Encoding.UTF8,
                "application/json");

            using HttpResponseMessage response = await Client.PostAsync(
                QuotaBridgeServer.PairApiPath,
                content,
                TestRuntime.Token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            using JsonDocument doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestRuntime.Token));
            return doc.RootElement.GetProperty("token").GetString()!;
        }

        public async Task<HttpResponseMessage> GetPlanAsync(
            string? token,
            string? pollSeconds = null,
            string? scriptVersion = null,
            string? clientKind = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, QuotaBridgeServer.PlanPath);
            ApplyHeaders(request, token, pollSeconds, scriptVersion, clientKind);
            return await Client.SendAsync(request, TestRuntime.Token).ConfigureAwait(false);
        }

        public async Task<JsonElement[]> ReadPlanTasksAsync(string token)
        {
            using HttpResponseMessage response = await GetPlanAsync(token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            using JsonDocument doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestRuntime.Token));
            return [.. doc.RootElement.GetProperty("tasks").EnumerateArray().Select(task => task.Clone())];
        }

        public async Task<HttpResponseMessage> GetAccountsAsync(string? token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, QuotaBridgeServer.AccountsPath);
            ApplyHeaders(request, token, null, null, null);
            return await Client.SendAsync(request, TestRuntime.Token).ConfigureAwait(false);
        }

        public async Task<HttpResponseMessage> PostIngestAsync(
            QuotaBridgeIngestRequest payload,
            string? token,
            string? clientKind = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, QuotaBridgeServer.IngestPath)
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(payload, BridgeJsonContext.Default.QuotaBridgeIngestRequest),
                    Encoding.UTF8,
                    "application/json"),
            };

            ApplyHeaders(request, token, null, null, clientKind);
            return await Client.SendAsync(request, TestRuntime.Token).ConfigureAwait(false);
        }

        public async Task<HttpResponseMessage> PutSyncAccountsAsync(
            QuotaBridgeSyncAccountsRequest payload,
            string? token,
            string? clientKind = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Put, QuotaBridgeServer.AccountsPath)
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(payload, BridgeJsonContext.Default.QuotaBridgeSyncAccountsRequest),
                    Encoding.UTF8,
                    "application/json"),
            };

            ApplyHeaders(request, token, null, null, clientKind);
            return await Client.SendAsync(request, TestRuntime.Token).ConfigureAwait(false);
        }

        public async Task<HttpResponseMessage> PutRawAccountsAsync(string json, string? token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Put, QuotaBridgeServer.AccountsPath)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };

            ApplyHeaders(request, token, null, null, null);
            return await Client.SendAsync(request, TestRuntime.Token).ConfigureAwait(false);
        }

        public AiQuotaCacheState? LoadCache()
            => new JsonFileCache<AiQuotaCacheState>(_cachePath, CapsulesJsonContext.Default.AiQuotaCacheState).Load();

        public string ReadAllLogs()
        {
            if (!Directory.Exists(_logDirectory))
            {
                return string.Empty;
            }

            var builder = new StringBuilder();
            foreach (string file in Directory.EnumerateFiles(_logDirectory, "*.log"))
            {
                builder.AppendLine(File.ReadAllText(file, Encoding.UTF8));
            }

            return builder.ToString();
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

        private static void ApplyHeaders(
            HttpRequestMessage request,
            string? token,
            string? pollSeconds,
            string? scriptVersion,
            string? clientKind)
        {
            if (token is not null)
            {
                request.Headers.TryAddWithoutValidation(QuotaBridgeProtocol.TokenHeaderName, token);
            }

            if (pollSeconds is not null)
            {
                request.Headers.TryAddWithoutValidation(QuotaBridgeProtocol.PollSecondsHeaderName, pollSeconds);
            }

            if (scriptVersion is not null)
            {
                request.Headers.TryAddWithoutValidation(QuotaBridgeProtocol.ScriptVersionHeaderName, scriptVersion);
            }

            if (clientKind is not null)
            {
                request.Headers.TryAddWithoutValidation(QuotaBridgeProtocol.ClientKindHeaderName, clientKind);
            }
        }
    }

    /// <summary>
    /// 可推进的测试时钟
    /// </summary>
    private sealed class HostClock(DateTimeOffset now)
    {
        public DateTimeOffset Now { get; set; } = now;
    }
}
