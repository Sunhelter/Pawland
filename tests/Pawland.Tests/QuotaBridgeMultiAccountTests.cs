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
/// 本地回环桥接协议 v2 多账号调度、浏览器账号发现与双端识别测试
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
    public async Task BrowserAccounts_RequiresAuthSanitizesDeduplicatesCapsAndClearsMemory()
    {
        await using BridgeHost host = BridgeHost.StartDualGoogle();
        int updatedCount = 0;
        host.Server.BrowserAccountsUpdated += (_, _) => updatedCount++;

        // 未鉴权或错误令牌一律返回 401。
        using (HttpResponseMessage missing = await host.PostBrowserAccountsAsync(
            new QuotaBridgeBrowserAccountsRequest(),
            token: null))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);
        }

        using (HttpResponseMessage wrong = await host.PostBrowserAccountsAsync(
            new QuotaBridgeBrowserAccountsRequest(),
            token: "wrong-token"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        }

        Assert.Equal(0, updatedCount);

        string token = await host.PairAsync();

        // 非 POST 方法返回 405。
        using (var getRequest = new HttpRequestMessage(HttpMethod.Get, QuotaBridgeServer.BrowserAccountsPath))
        {
            getRequest.Headers.TryAddWithoutValidation(QuotaBridgeProtocol.TokenHeaderName, token);
            using HttpResponseMessage methodNotAllowed = await host.Client.SendAsync(getRequest, TestRuntime.Token);
            Assert.Equal(HttpStatusCode.MethodNotAllowed, methodNotAllowed.StatusCode);
            Assert.Equal("POST", methodNotAllowed.Content.Headers.Allow.Single());
        }

        // 混合非法索引、空项、控制字符、重复索引、大小写重复邮箱与超长文本。
        string longName = new('名', 80);
        var payload = new QuotaBridgeBrowserAccountsRequest
        {
            Accounts =
            [
                new QuotaBridgeDiscoveredGoogleAccount { AuthUserIndex = -1, Email = "neg@example.com", DisplayName = "Neg" },
                new QuotaBridgeDiscoveredGoogleAccount { AuthUserIndex = 100, Email = "over@example.com", DisplayName = "Over" },
                new QuotaBridgeDiscoveredGoogleAccount { AuthUserIndex = 0, Email = "   ", DisplayName = "\r\n\t" },
                new QuotaBridgeDiscoveredGoogleAccount { AuthUserIndex = 0, Email = "  user1@example.com\r\n ", DisplayName = $"  {longName}\0 " },
                new QuotaBridgeDiscoveredGoogleAccount { AuthUserIndex = 0, Email = "dup-index@example.com", DisplayName = "DupIndex" },
                new QuotaBridgeDiscoveredGoogleAccount { AuthUserIndex = 1, Email = "USER1@EXAMPLE.COM", DisplayName = "DupEmail" },
                new QuotaBridgeDiscoveredGoogleAccount { AuthUserIndex = 2, Email = string.Empty, DisplayName = "  仅名称账号  " },
            ],
        };

        using (HttpResponseMessage response = await host.PostBrowserAccountsAsync(payload, token))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using JsonDocument doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestRuntime.Token));
            Assert.True(doc.RootElement.GetProperty("accepted").GetBoolean());
            Assert.Equal(2, doc.RootElement.GetProperty("count").GetInt32());
        }

        Assert.Equal(1, updatedCount);

        IReadOnlyList<QuotaBridgeDiscoveredGoogleAccount> firstRead = host.Server.DiscoveredGoogleAccounts;
        Assert.Equal(2, firstRead.Count);
        Assert.Equal(0, firstRead[0].AuthUserIndex);
        Assert.Equal("user1@example.com", firstRead[0].Email);
        Assert.Equal(64, firstRead[0].DisplayName.Length);
        Assert.Equal(2, firstRead[1].AuthUserIndex);
        Assert.Equal(string.Empty, firstRead[1].Email);
        Assert.Equal("仅名称账号", firstRead[1].DisplayName);

        // 返回的是独立副本，外部修改不会污染服务端内存态。
        firstRead[0].Email = "mutated@example.com";
        Assert.Equal("user1@example.com", host.Server.DiscoveredGoogleAccounts[0].Email);

        // 上限裁剪：超过 20 条仅保留前 20 条。
        var oversized = new QuotaBridgeBrowserAccountsRequest();
        for (int index = 0; index < 25; index++)
        {
            oversized.Accounts.Add(new QuotaBridgeDiscoveredGoogleAccount
            {
                AuthUserIndex = index,
                Email = $"user{index}@example.com",
                DisplayName = $"用户 {index}",
            });
        }

        using (HttpResponseMessage capped = await host.PostBrowserAccountsAsync(oversized, token))
        {
            Assert.Equal(HttpStatusCode.OK, capped.StatusCode);
            using JsonDocument doc = JsonDocument.Parse(await capped.Content.ReadAsStringAsync(TestRuntime.Token));
            Assert.Equal(20, doc.RootElement.GetProperty("count").GetInt32());
        }

        Assert.Equal(20, host.Server.DiscoveredGoogleAccounts.Count);
        Assert.Equal(2, updatedCount);

        // 清空逻辑触发一次事件，重复清空不重复触发。
        host.Server.ClearDiscoveredGoogleAccounts();
        Assert.Empty(host.Server.DiscoveredGoogleAccounts);
        Assert.Equal(3, updatedCount);

        host.Server.ClearDiscoveredGoogleAccounts();
        Assert.Equal(3, updatedCount);

        // 绝不将邮箱原文写入日志，也不生成持久化账号发现文件。
        string logText = host.ReadAllLogs();
        Assert.DoesNotContain("user1@example.com", logText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("user0@example.com", logText, StringComparison.OrdinalIgnoreCase);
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
    public async Task AvatarUrl_SanitizedOnDiscoveryResolvedOnAccountsAndNeverLogged()
    {
        const string configuredAvatar = "https://lh3.googleusercontent.com/a/configured-work-avatar=s96-c";
        const string discoveredPrimaryAvatar = "https://lh3.googleusercontent.com/a/discovered-primary-avatar=s96-c";
        const string discoveredWorkAvatar = "https://yt3.ggpht.com/discovered-work-fallback=s96-c";
        const string rejectedAvatar = "https://evil.example.com/phish-avatar.png";

        await using BridgeHost host = BridgeHost.StartDualGoogle();
        string token = await host.PairAsync();

        // acc_work 显式配置了头像；default 未配置头像，将从浏览器发现缓存按邮箱回退匹配。
        QuotaAccountConfig workAccount = Assert.IsType<QuotaAccountConfig>(
            host.Settings.FindAccount(QuotaAccountFamily.Google, "acc_work"));
        workAccount.AvatarUrl = configuredAvatar;

        var discoveredPayload = new QuotaBridgeBrowserAccountsRequest
        {
            Accounts =
            [
                new QuotaBridgeDiscoveredGoogleAccount
                {
                    AuthUserIndex = 0,
                    Email = "user1@example.com",
                    DisplayName = "个人号",
                    AvatarUrl = discoveredPrimaryAvatar,
                },
                new QuotaBridgeDiscoveredGoogleAccount
                {
                    AuthUserIndex = 1,
                    Email = "blocked@example.com",
                    DisplayName = "非法头像账号",
                    AvatarUrl = rejectedAvatar,
                },
                new QuotaBridgeDiscoveredGoogleAccount
                {
                    AuthUserIndex = 2,
                    Email = "work@example.com",
                    DisplayName = "工作号",
                    AvatarUrl = discoveredWorkAvatar,
                },
            ],
        };

        using (HttpResponseMessage upload = await host.PostBrowserAccountsAsync(discoveredPayload, token))
        {
            Assert.Equal(HttpStatusCode.OK, upload.StatusCode);
        }

        // 发现态保留合法白名单头像，非法域名被清洗为 null。
        IReadOnlyList<QuotaBridgeDiscoveredGoogleAccount> discovered = host.Server.DiscoveredGoogleAccounts;
        Assert.Equal(3, discovered.Count);
        Assert.Equal(discoveredPrimaryAvatar, discovered[0].AvatarUrl);
        Assert.Null(discovered[1].AvatarUrl);
        Assert.Equal(discoveredWorkAvatar, discovered[2].AvatarUrl);

        // GET /v1/bridge/accounts 优先返回账号配置头像，缺失时回退匹配发现态同邮箱头像。
        using (HttpResponseMessage accountsResponse = await host.GetAccountsAsync(token))
        {
            Assert.Equal(HttpStatusCode.OK, accountsResponse.StatusCode);
            using JsonDocument doc = JsonDocument.Parse(await accountsResponse.Content.ReadAsStringAsync(TestRuntime.Token));
            JsonElement[] items = [.. doc.RootElement.GetProperty("accounts").EnumerateArray()];

            JsonElement defaultGemini = Assert.Single(
                items,
                item => item.GetProperty("accountId").GetString() == QuotaBridgeProtocol.DefaultAccountId
                    && item.GetProperty("provider").GetString() == "GeminiWeb");
            Assert.Equal(discoveredPrimaryAvatar, defaultGemini.GetProperty("avatarUrl").GetString());

            JsonElement workGemini = Assert.Single(
                items,
                item => item.GetProperty("accountId").GetString() == "acc_work"
                    && item.GetProperty("provider").GetString() == "GeminiWeb");
            Assert.Equal(configuredAvatar, workGemini.GetProperty("avatarUrl").GetString());
        }

        // 日志绝不记录头像 URL 或完整邮箱。
        string logText = host.ReadAllLogs();
        Assert.DoesNotContain(configuredAvatar, logText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(discoveredPrimaryAvatar, logText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(discoveredWorkAvatar, logText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(rejectedAvatar, logText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("googleusercontent.com", logText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("user1@example.com", logText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("work@example.com", logText, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 多账号桥接环回测试宿主
    /// </summary>
    private sealed class BridgeHost : IAsyncDisposable
    {
        private readonly string _directory;
        private readonly string _logDirectory;
        private readonly HostClock _clock;

        private BridgeHost(
            string directory,
            string logDirectory,
            QuotaBridgeServer server,
            QuotaBridgeAuth auth,
            AiQuotaSettings settings,
            AiQuotaCapsuleService capsules,
            HttpClient client,
            HostClock clock)
        {
            _directory = directory;
            _logDirectory = logDirectory;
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
                new FakeAiQuotaProvider(AiQuotaProviderKind.GeminiWeb, "Gemini"),
                new FakeAiQuotaProvider(AiQuotaProviderKind.AntigravityWeb, "Antigravity"),
                new FakeAiQuotaProvider(AiQuotaProviderKind.StitchWeb, "Stitch"),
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

            return new BridgeHost(directory, logDirectory, server, auth, settings, capsules, client, clock);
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

        public async Task<HttpResponseMessage> PostBrowserAccountsAsync(
            QuotaBridgeBrowserAccountsRequest payload,
            string? token,
            string? clientKind = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, QuotaBridgeServer.BrowserAccountsPath)
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(payload, BridgeJsonContext.Default.QuotaBridgeBrowserAccountsRequest),
                    Encoding.UTF8,
                    "application/json"),
            };

            ApplyHeaders(request, token, null, null, clientKind);
            return await Client.SendAsync(request, TestRuntime.Token).ConfigureAwait(false);
        }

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
