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
/// 脚本设置壳页（<c>GET /settings</c>）、已接入账号清单（<c>GET /v1/bridge/accounts</c>）与
/// 脚本轮询间隔上报（<c>X-Pawland-Poll-Seconds</c>）的真实环回测试（ADR-0008）。
/// </summary>
public sealed class QuotaBridgeSettingsConsoleTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 4, 10, 0, 0, TimeSpan.FromHours(8));

    private const string GeminiBody =
        """
        )]}'
        [{"data":{"viewer":{"rpcs":{"getUsageInfo":{"subscriptionTier":"TIER1","pools":[
          {"poolId":"GXU_FIVE_HOURLY","gxu":{"percentageUsed":0.36,"windowRefreshesAt":"2026-12-04T07:36:00Z"}},
          {"poolId":"GXU_WEEKLY","gxu":{"percentageUsed":0.08,"windowRefreshesAt":"2026-12-08T05:36:00Z"}}
        ]}}}}}]
        """;

    [Fact]
    public async Task Settings_ReturnsLockedDownShellPageWithoutScripts()
    {
        await using ConsoleHost host = await ConsoleHost.StartAsync();
        string token = await host.PairAsync();

        using HttpResponseMessage response = await host.GetAsync(QuotaBridgeServer.SettingsPath);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("utf-8", response.Content.Headers.ContentType?.CharSet);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());

        string policy = response.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("default-src 'none'", policy, StringComparison.Ordinal);
        Assert.Contains("style-src 'unsafe-inline'", policy, StringComparison.Ordinal);
        Assert.Contains("img-src https://*.googleusercontent.com https://*.ggpht.com", policy, StringComparison.Ordinal);
        Assert.Contains("frame-ancestors 'none'", policy, StringComparison.Ordinal);
        Assert.DoesNotContain("script-src", policy, StringComparison.Ordinal);

        // 页面是给本机浏览器看的，不需要也不能给任何跨站脚本开权限。
        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
        Assert.False(response.Headers.Contains("Access-Control-Allow-Methods"));

        string html = await response.Content.ReadAsStringAsync(TestRuntime.Token);

        // 壳页只留挂载点：脚本按 data-port 决定连哪个端口，服务端不渲染任何业务数据。
        Assert.Contains(
            $"""<main id="pawland-settings-root" data-port="{host.Server.BoundPort}">""",
            html,
            StringComparison.Ordinal);
        Assert.Contains("Pawland 额度同步 · 浏览器账号配置", html, StringComparison.Ordinal);
        Assert.Contains("浏览器同步扩展（推荐）", html, StringComparison.Ordinal);
        Assert.Contains("篡改猴脚本", html, StringComparison.Ordinal);
        Assert.Contains("由扩展优先接管", html, StringComparison.Ordinal);
        Assert.Contains("https://greasyfork.org/zh-CN/scripts/608986", html, StringComparison.Ordinal);
        Assert.Contains("用户匹配", html, StringComparison.Ordinal);
        Assert.Contains("篡改猴", html, StringComparison.Ordinal);

        Assert.Contains("管理面板", html, StringComparison.Ordinal);
        Assert.Contains("「设置」页签", html, StringComparison.Ordinal);
        Assert.Contains("「包括/排除 → 用户匹配」", html, StringComparison.Ordinal);
        Assert.DoesNotContain("篡改猴扩展「设置", html, StringComparison.Ordinal);

        // 无内联脚本、无任何账号/额度/令牌/日志痕迹。
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onload=", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(token, html, StringComparison.Ordinal);
        Assert.DoesNotContain("X-Pawland-Token", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("cookie", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Gemini", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Settings_CustomPortGetsUserMatchGuidance()
    {
        await using ConsoleHost host = await ConsoleHost.StartAsync();

        using HttpResponseMessage response = await host.GetAsync(QuotaBridgeServer.SettingsPath);
        string html = await response.Content.ReadAsStringAsync(TestRuntime.Token);

        // 测试用的临时端口必然不是默认 19820，页面必须给出「补用户匹配」的指引。
        Assert.Contains(
            $"http://127.0.0.1:{host.Server.BoundPort}/settings*",
            html,
            StringComparison.Ordinal);
        Assert.Contains("不会被接管", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Settings_NonGetMethodReturns405WithAllowHeader()
    {
        await using ConsoleHost host = await ConsoleHost.StartAsync();

        using var content = new StringContent(string.Empty, Encoding.UTF8, "text/plain");
        using HttpResponseMessage response = await host.Client.PostAsync(
            QuotaBridgeServer.SettingsPath,
            content,
            TestRuntime.Token);

        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        Assert.Equal("GET", response.Content.Headers.Allow.Single());
    }

    [Fact]
    public void BuildSettingsUri_PointsAtTheBoundPort()
    {
        string directory = Path.Combine(Path.GetTempPath(), "PawlandTests", Guid.NewGuid().ToString("N"));
        try
        {
            using var server = new QuotaBridgeServer(
                new QuotaBridgeAuth(new InMemorySecretStore()),
                new UserscriptQuotaIngestor(),
                ConsoleHost.CreateCapsules(new AiQuotaSettings(), directory, () => Start),
                port: 0);

            // 未启动时没有可打开的地址。
            Assert.Null(server.BuildSettingsUri());

            Assert.True(server.Start());
            Assert.Equal(
                $"http://127.0.0.1:{server.BoundPort}/settings",
                server.BuildSettingsUri()?.AbsoluteUri);
        }
        finally
        {
            try
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 临时目录清理失败不影响测试结论。
            }
        }
    }

    [Fact]
    public async Task Accounts_RequiresValidToken()
    {
        await using ConsoleHost host = await ConsoleHost.StartAsync();

        using HttpResponseMessage missing = await host.GetAsync(QuotaBridgeServer.AccountsPath);
        Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);

        using HttpResponseMessage wrong = await host.GetAsync(QuotaBridgeServer.AccountsPath, "wrong-token");
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);

        using JsonDocument document = JsonDocument.Parse(await wrong.Content.ReadAsStringAsync(TestRuntime.Token));
        Assert.False(document.RootElement.TryGetProperty("accounts", out _));
    }

    [Fact]
    public async Task Accounts_UnsupportedMethodReturns405WithAllowGetAndPut()
    {
        await using ConsoleHost host = await ConsoleHost.StartAsync();
        string token = await host.PairAsync();

        using var content = new StringContent("{}", Encoding.UTF8, "application/json");
        using var request = new HttpRequestMessage(HttpMethod.Post, QuotaBridgeServer.AccountsPath) { Content = content };
        request.Headers.TryAddWithoutValidation(QuotaBridgeProtocol.TokenHeaderName, token);

        using HttpResponseMessage response = await host.Client.SendAsync(request, TestRuntime.Token);

        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        Assert.Equal(["GET", "PUT"], response.Content.Headers.Allow.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Accounts_ListsOnlyAttachedWebSourcesInPlanOrder()
    {
        await using ConsoleHost host = await ConsoleHost.StartAsync();
        string token = await host.PairAsync();

        // 五个网页源与 OpenCode Go 全部启用，但只「添加」了 Gemini / Stitch / WorkBuddy 与 OpenCode Go。
        host.EnableAllWebSources();
        host.Settings.OpenCodeGoEnabled = true;
        host.Attach(
            AiQuotaProviderKind.GeminiWeb,
            AiQuotaProviderKind.StitchWeb,
            AiQuotaProviderKind.WorkBuddy,
            AiQuotaProviderKind.OpenCodeGo);

        using HttpResponseMessage response = await host.GetAsync(QuotaBridgeServer.AccountsPath, token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));

        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestRuntime.Token));
        JsonElement root = document.RootElement;

        Assert.Equal(QuotaBridgeProtocol.Version, root.GetProperty("protocol").GetInt32());
        Assert.Equal(Start, root.GetProperty("serverTime").GetDateTimeOffset());
        Assert.Equal(AiQuotaSettings.DefaultStaggeredPollIntervalMinutes, root.GetProperty("updateIntervalMinutes").GetInt32());

        JsonElement[] accounts = [.. root.GetProperty("accounts").EnumerateArray()];
        string[] providers = [.. accounts.Select(item => item.GetProperty("provider").GetString()!)];

        // 顺序与计划轮转一致：Gemini → Stitch → WorkBuddy；未接入的 Antigravity / DeepSeek 与 OpenCode Go 不在列。
        Assert.Equal(["GeminiWeb", "StitchWeb", "WorkBuddy"], providers);
        Assert.All(accounts, item => Assert.Equal(QuotaBridgeProtocol.DefaultAccountId, item.GetProperty("accountId").GetString()));
        Assert.Equal("Gemini", accounts[0].GetProperty("displayName").GetString());

        // 没有同步记录时摘要为空串，时刻与成败字段整条省略。
        Assert.Equal(string.Empty, accounts[0].GetProperty("summary").GetString());
        Assert.Equal(string.Empty, accounts[0].GetProperty("errorMessage").GetString());
        Assert.False(accounts[0].TryGetProperty("lastSyncAt", out _));
        Assert.False(accounts[0].TryGetProperty("succeeded", out _));

        // 清单里不能出现任何凭据或原始响应正文。
        string raw = root.GetRawText();
        Assert.DoesNotContain("token", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("cookie", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("body", raw, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Accounts_DisabledSourceIsListedWithEnabledFalse()
    {
        await using ConsoleHost host = await ConsoleHost.StartAsync();
        string token = await host.PairAsync();

        host.Attach(AiQuotaProviderKind.GeminiWeb, AiQuotaProviderKind.DeepSeekWeb);
        host.Settings.GeminiWebEnabled = true;
        host.Settings.DeepSeekWebEnabled = false;

        using JsonDocument document = JsonDocument.Parse(
            await host.ReadRawAsync(QuotaBridgeServer.AccountsPath, token));

        JsonElement[] accounts = [.. document.RootElement.GetProperty("accounts").EnumerateArray()];
        Assert.Equal(2, accounts.Length);
        Assert.True(accounts[0].GetProperty("enabled").GetBoolean());
        Assert.False(accounts[1].GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public async Task Accounts_GoogleSubProductsShareTheAccountLabel()
    {
        await using ConsoleHost host = await ConsoleHost.StartAsync();
        string token = await host.PairAsync();

        host.Attach(AiQuotaProviderKind.GeminiWeb, AiQuotaProviderKind.StitchWeb);
        host.Settings.SetGoogleAccountLabel("个人");

        using JsonDocument document = JsonDocument.Parse(
            await host.ReadRawAsync(QuotaBridgeServer.AccountsPath, token));

        JsonElement[] accounts = [.. document.RootElement.GetProperty("accounts").EnumerateArray()];
        Assert.Equal(2, accounts.Length);
        Assert.All(accounts, item => Assert.Equal("个人", item.GetProperty("label").GetString()));

        // 非 Google 来源读自己的备注，不跟着共享备注走。
        host.Attach(AiQuotaProviderKind.WorkBuddy);
        host.Settings.SetAccountLabel(AiQuotaProviderKind.WorkBuddy, "公司");

        using JsonDocument withWorkBuddy = JsonDocument.Parse(
            await host.ReadRawAsync(QuotaBridgeServer.AccountsPath, token));

        JsonElement workBuddy = withWorkBuddy.RootElement.GetProperty("accounts").EnumerateArray()
            .Single(item => item.GetProperty("provider").GetString() == "WorkBuddy");
        Assert.Equal("公司", workBuddy.GetProperty("label").GetString());
    }

    [Fact]
    public async Task Accounts_ReportsSummaryAndFailureReasonFromSnapshots()
    {
        await using ConsoleHost host = await ConsoleHost.StartAsync();
        string token = await host.PairAsync();

        host.Attach(AiQuotaProviderKind.GeminiWeb, AiQuotaProviderKind.WorkBuddy);
        host.Settings.WorkBuddyEnabled = true;

        using HttpResponseMessage success = await host.PostIngestAsync(
            new QuotaBridgeIngestRequest { Provider = "GeminiWeb", Body = GeminiBody },
            token);
        Assert.Equal(HttpStatusCode.OK, success.StatusCode);

        using HttpResponseMessage failure = await host.PostIngestAsync(
            new QuotaBridgeIngestRequest { Provider = "WorkBuddy", StatusCode = 401 },
            token);
        Assert.Equal(HttpStatusCode.OK, failure.StatusCode);

        using JsonDocument document = JsonDocument.Parse(
            await host.ReadRawAsync(QuotaBridgeServer.AccountsPath, token));

        JsonElement[] accounts = [.. document.RootElement.GetProperty("accounts").EnumerateArray()];
        JsonElement gemini = accounts.Single(item => item.GetProperty("provider").GetString() == "GeminiWeb");
        JsonElement workBuddy = accounts.Single(item => item.GetProperty("provider").GetString() == "WorkBuddy");

        // 摘要复用设置页那行口径：窗口标签 + 已用比例。
        Assert.True(gemini.GetProperty("succeeded").GetBoolean());
        Assert.Equal(Start, gemini.GetProperty("lastSyncAt").GetDateTimeOffset());
        Assert.Contains("36%", gemini.GetProperty("summary").GetString()!, StringComparison.Ordinal);
        Assert.Equal("AI Pro", gemini.GetProperty("planName").GetString());
        Assert.Equal(string.Empty, gemini.GetProperty("errorMessage").GetString());

        // 失败来源给出可读的中文原因与「回浏览器重新登录」的引导。
        Assert.False(workBuddy.GetProperty("succeeded").GetBoolean());
        Assert.Contains("重新登录", workBuddy.GetProperty("errorMessage").GetString()!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Accounts_FailedSyncAfterSuccessIsReportedAsFailure()
    {
        await using ConsoleHost host = await ConsoleHost.StartAsync();
        string token = await host.PairAsync();

        using (HttpResponseMessage success = await host.PostIngestAsync(
            new QuotaBridgeIngestRequest { Provider = "GeminiWeb", Body = GeminiBody },
            token))
        {
            Assert.Equal(HttpStatusCode.OK, success.StatusCode);
        }

        // 会话失效后胶囊会保留历史窗口标成过期：数据还在，但「最近一次同步」已经失败了。
        using (HttpResponseMessage failure = await host.PostIngestAsync(
            new QuotaBridgeIngestRequest { Provider = "GeminiWeb", StatusCode = 401 },
            token))
        {
            Assert.Equal(HttpStatusCode.OK, failure.StatusCode);
        }

        using JsonDocument document = JsonDocument.Parse(
            await host.ReadRawAsync(QuotaBridgeServer.AccountsPath, token));

        JsonElement account = Assert.Single(document.RootElement.GetProperty("accounts").EnumerateArray());

        Assert.False(account.GetProperty("succeeded").GetBoolean());
        Assert.Contains("重新登录", account.GetProperty("errorMessage").GetString()!, StringComparison.Ordinal);

        // 历史摘要与采集时刻照旧可用，只是配上一句失效原因。
        Assert.Contains("36%", account.GetProperty("summary").GetString()!, StringComparison.Ordinal);
        Assert.Equal(Start, account.GetProperty("lastSyncAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task Plan_EchoesReportedPollIntervalAndRecordsCheckTime()
    {
        await using ConsoleHost host = await ConsoleHost.StartAsync();
        string token = await host.PairAsync();

        Assert.Null(host.Server.LastPlanCheckAt);
        Assert.Null(host.Server.ScriptPollIntervalSeconds);

        using (HttpResponseMessage first = await host.GetPlanAsync(token, pollSeconds: "45"))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);

            using JsonDocument document = JsonDocument.Parse(await first.Content.ReadAsStringAsync(TestRuntime.Token));
            Assert.Equal(45, document.RootElement.GetProperty("pollIntervalSeconds").GetInt32());
        }

        Assert.Equal(45, host.Server.ScriptPollIntervalSeconds);
        Assert.Equal(Start, host.Server.LastPlanCheckAt);

        // 下一轮不再带上报头：间隔保留，检查时刻跟着刷新。
        host.Advance(TimeSpan.FromSeconds(10));

        using HttpResponseMessage second = await host.GetPlanAsync(token);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);

        Assert.Equal(45, host.Server.ScriptPollIntervalSeconds);
        Assert.Equal(Start.AddSeconds(10), host.Server.LastPlanCheckAt);
    }

    [Theory]
    [InlineData("5", 15)]
    [InlineData("15", 15)]
    [InlineData("600", 600)]
    [InlineData("9999", 600)]
    public async Task Plan_ClampsReportedPollInterval(string header, int expected)
    {
        await using ConsoleHost host = await ConsoleHost.StartAsync();
        string token = await host.PairAsync();

        using HttpResponseMessage response = await host.GetPlanAsync(token, header);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestRuntime.Token));
        Assert.Equal(expected, document.RootElement.GetProperty("pollIntervalSeconds").GetInt32());
        Assert.Equal(expected, host.Server.ScriptPollIntervalSeconds);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("0")]
    [InlineData("-30")]
    public async Task Plan_IgnoresInvalidPollIntervalHeader(string header)
    {
        await using ConsoleHost host = await ConsoleHost.StartAsync();
        string token = await host.PairAsync();

        using (HttpResponseMessage valid = await host.GetPlanAsync(token, pollSeconds: "90"))
        {
            Assert.Equal(HttpStatusCode.OK, valid.StatusCode);
        }

        Assert.Equal(90, host.Server.ScriptPollIntervalSeconds);

        using HttpResponseMessage invalid = await host.GetPlanAsync(token, header);
        Assert.Equal(HttpStatusCode.OK, invalid.StatusCode);

        // 非法值不覆盖上一次的有效上报，响应里也不回落到默认值。
        Assert.Equal(90, host.Server.ScriptPollIntervalSeconds);
    }

    [Fact]
    public async Task Ingest_AlsoRecordsReportedPollInterval()
    {
        await using ConsoleHost host = await ConsoleHost.StartAsync();
        string token = await host.PairAsync();

        using HttpResponseMessage response = await host.PostIngestAsync(
            new QuotaBridgeIngestRequest { Provider = "GeminiWeb", Body = GeminiBody },
            token,
            pollSeconds: "120");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(120, host.Server.ScriptPollIntervalSeconds);

        // 摄入请求不应附带更新「计划检查时刻」，该字段仅反映脚本轮询计划的时刻。
        Assert.Null(host.Server.LastPlanCheckAt);
    }

    [Fact]
    public async Task Plan_RaisesPlanCheckedOnlyForAuthorizedRequests()
    {
        await using ConsoleHost host = await ConsoleHost.StartAsync();
        int raised = 0;
        host.Server.PlanChecked += (_, _) => raised++;

        using HttpResponseMessage unauthorized = await host.GetPlanAsync(token: null);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        Assert.Equal(0, raised);

        string token = await host.PairAsync();

        using HttpResponseMessage authorized = await host.GetPlanAsync(token);
        Assert.Equal(HttpStatusCode.OK, authorized.StatusCode);
        Assert.Equal(1, raised);
    }

    [Fact]
    public async Task Accounts_RecordsReportedPollIntervalAndRaisesPlanCheckedOnlyOnChange()
    {
        await using ConsoleHost host = await ConsoleHost.StartAsync();
        string token = await host.PairAsync();
        int raised = 0;
        host.Server.PlanChecked += (_, _) => raised++;

        host.Server.RequestRefresh(AiQuotaProviderKind.GeminiWeb);

        using (HttpResponseMessage first = await host.GetAccountsAsync(token, pollSeconds: "30"))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        }

        Assert.Equal(30, host.Server.ScriptPollIntervalSeconds);
        Assert.Equal(1, raised);
        Assert.Null(host.Server.LastPlanCheckAt);
        Assert.True(host.Server.IsRefreshAwaitingPlan(AiQuotaProviderKind.GeminiWeb));

        using (HttpResponseMessage same = await host.GetAccountsAsync(token, pollSeconds: "30"))
        {
            Assert.Equal(HttpStatusCode.OK, same.StatusCode);
        }

        Assert.Equal(1, raised);

        using (HttpResponseMessage invalidAlpha = await host.GetAccountsAsync(token, pollSeconds: "abc"))
        {
            Assert.Equal(HttpStatusCode.OK, invalidAlpha.StatusCode);
        }

        using (HttpResponseMessage invalidZero = await host.GetAccountsAsync(token, pollSeconds: "0"))
        {
            Assert.Equal(HttpStatusCode.OK, invalidZero.StatusCode);
        }

        Assert.Equal(30, host.Server.ScriptPollIntervalSeconds);
        Assert.Equal(1, raised);

        using (HttpResponseMessage missingToken = await host.GetAccountsAsync(token: null, pollSeconds: "45"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, missingToken.StatusCode);
        }

        using (HttpResponseMessage wrongToken = await host.GetAccountsAsync("wrong-token", pollSeconds: "45"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, wrongToken.StatusCode);
        }

        Assert.Equal(30, host.Server.ScriptPollIntervalSeconds);
        Assert.Equal(1, raised);
    }

    [Fact]
    public async Task IsRefreshAwaitingPlan_BecomesFalseAfterPlanDispatchWhileQueuedStaysTrue()
    {
        await using ConsoleHost host = await ConsoleHost.StartAsync();
        string token = await host.PairAsync();

        host.Server.RequestRefresh(AiQuotaProviderKind.GeminiWeb);

        Assert.True(host.Server.IsRefreshQueued(AiQuotaProviderKind.GeminiWeb));
        Assert.True(host.Server.IsRefreshAwaitingPlan(AiQuotaProviderKind.GeminiWeb));

        using (HttpResponseMessage plan = await host.GetPlanAsync(token))
        {
            Assert.Equal(HttpStatusCode.OK, plan.StatusCode);
        }

        Assert.False(host.Server.IsRefreshAwaitingPlan(AiQuotaProviderKind.GeminiWeb));
        Assert.True(host.Server.IsRefreshQueued(AiQuotaProviderKind.GeminiWeb));

        using (HttpResponseMessage ingest = await host.PostIngestAsync(
            new QuotaBridgeIngestRequest { Provider = "GeminiWeb", Body = GeminiBody },
            token))
        {
            Assert.Equal(HttpStatusCode.OK, ingest.StatusCode);
        }

        Assert.False(host.Server.IsRefreshAwaitingPlan(AiQuotaProviderKind.GeminiWeb));
        Assert.False(host.Server.IsRefreshQueued(AiQuotaProviderKind.GeminiWeb));
    }

    /// <summary>一套独立运行的测试宿主：可控时钟、真实服务端与直连客户端。</summary>
    private sealed class ConsoleHost : IAsyncDisposable
    {
        private readonly string _directory;
        private readonly HostClock _clock;

        private ConsoleHost(
            string directory,
            QuotaBridgeServer server,
            QuotaBridgeAuth auth,
            AiQuotaSettings settings,
            HttpClient client,
            HostClock clock)
        {
            _directory = directory;
            Server = server;
            Auth = auth;
            Settings = settings;
            Client = client;
            _clock = clock;
        }

        public QuotaBridgeServer Server { get; }

        public QuotaBridgeAuth Auth { get; }

        public AiQuotaSettings Settings { get; }

        public HttpClient Client { get; }

        /// <summary>起一套服务：只启用并接入 Gemini，其余来源按用例自行增删。</summary>
        public static Task<ConsoleHost> StartAsync()
        {
            var clock = new HostClock(Start);
            var settings = new AiQuotaSettings
            {
                GeminiWebEnabled = true,
                AttachedProviders = [AiQuotaProviderKind.GeminiWeb.ToString()],
            };

            string directory = Path.Combine(Path.GetTempPath(), "PawlandTests", Guid.NewGuid().ToString("N"));

            AiQuotaCapsuleService capsules = CreateCapsules(settings, directory, () => clock.Now);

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

            return Task.FromResult(new ConsoleHost(directory, server, auth, settings, client, clock));
        }

        /// <summary>按给定配置装配胶囊服务；测试缓存落在指定临时目录。</summary>
        /// <param name="settings">AI 额度配置。</param>
        /// <param name="directory">测试缓存根目录。</param>
        /// <param name="clock">取当前时间的委托，与桥接服务共用同一个可控时钟。</param>
        public static AiQuotaCapsuleService CreateCapsules(
            AiQuotaSettings settings,
            string directory,
            Func<DateTimeOffset> clock)
        {
            IAiQuotaProvider[] providers =
            [
                new FakeAiQuotaProvider(AiQuotaProviderKind.GeminiWeb, "Gemini") { Transport = AiQuotaProviderTransport.BridgePush },
                new FakeAiQuotaProvider(AiQuotaProviderKind.AntigravityWeb, "Antigravity") { Transport = AiQuotaProviderTransport.BridgePush },
                new FakeAiQuotaProvider(AiQuotaProviderKind.StitchWeb, "Stitch") { Transport = AiQuotaProviderTransport.BridgePush },
                new FakeAiQuotaProvider(AiQuotaProviderKind.WorkBuddy, "WorkBuddy") { Transport = AiQuotaProviderTransport.BridgePush },
                new FakeAiQuotaProvider(AiQuotaProviderKind.DeepSeekWeb, "DeepSeek") { Transport = AiQuotaProviderTransport.BridgePush },
                new FakeAiQuotaProvider(AiQuotaProviderKind.OpenCodeGo, "OpenCode Go") { Transport = AiQuotaProviderTransport.HttpPull },
            ];

            return new AiQuotaCapsuleService(
                settings,
                providers,
                new JsonFileCache<AiQuotaCacheState>(
                    Path.Combine(directory, "ai-quota-cache.json"),
                    CapsulesJsonContext.Default.AiQuotaCacheState),
                clock);
        }

        /// <summary>把五个网页源全部打开。</summary>
        public void EnableAllWebSources()
        {
            Settings.GeminiWebEnabled = true;
            Settings.AntigravityWebEnabled = true;
            Settings.StitchWebEnabled = true;
            Settings.WorkBuddyEnabled = true;
            Settings.DeepSeekWebEnabled = true;
        }

        /// <summary>把来源记进「已接入」清单。</summary>
        /// <param name="kinds">要添加的来源。</param>
        public void Attach(params AiQuotaProviderKind[] kinds)
        {
            foreach (AiQuotaProviderKind kind in kinds)
            {
                Settings.AttachProvider(kind);
            }
        }

        /// <summary>推进可控时钟。</summary>
        /// <param name="delta">要前进的时长。</param>
        public void Advance(TimeSpan delta) => _clock.Now = _clock.Now.Add(delta);

        /// <summary>走一次性配对码拿到持久令牌。</summary>
        public async Task<string> PairAsync()
        {
            string code = Auth.IssuePairingCode(QuotaBridgeAuth.DefaultPairingCodeLifetime);

            using var content = new StringContent(
                JsonSerializer.Serialize(
                    new QuotaBridgePairRequest { Code = code, ScriptVersion = "0.3.0" },
                    BridgeJsonContext.Default.QuotaBridgePairRequest),
                Encoding.UTF8,
                "application/json");

            using HttpResponseMessage response = await Client.PostAsync(
                QuotaBridgeServer.PairApiPath,
                content,
                TestRuntime.Token);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestRuntime.Token));
            return document.RootElement.GetProperty("token").GetString()!;
        }

        /// <summary>发一个 GET 请求，可按需带令牌。</summary>
        /// <param name="path">请求路径。</param>
        /// <param name="token">持久令牌，<see langword="null"/> 表示不带。</param>
        public async Task<HttpResponseMessage> GetAsync(string path, string? token = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);

            if (token is not null)
            {
                request.Headers.TryAddWithoutValidation(QuotaBridgeProtocol.TokenHeaderName, token);
            }

            return await Client.SendAsync(request, TestRuntime.Token).ConfigureAwait(false);
        }

        /// <summary>读一段需要令牌的响应正文。</summary>
        /// <param name="path">请求路径。</param>
        /// <param name="token">持久令牌。</param>
        public async Task<string> ReadRawAsync(string path, string token)
        {
            using HttpResponseMessage response = await GetAsync(path, token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return await response.Content.ReadAsStringAsync(TestRuntime.Token);
        }

        /// <summary>请求刷新计划，可按需带上脚本上报的轮询间隔。</summary>
        /// <param name="token">持久令牌，<see langword="null"/> 表示不带。</param>
        /// <param name="pollSeconds">上报的轮询间隔原文，<see langword="null"/> 表示不带该头。</param>
        public async Task<HttpResponseMessage> GetPlanAsync(string? token, string? pollSeconds = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, QuotaBridgeServer.PlanPath);

            if (token is not null)
            {
                request.Headers.TryAddWithoutValidation(QuotaBridgeProtocol.TokenHeaderName, token);
            }

            if (pollSeconds is not null)
            {
                request.Headers.TryAddWithoutValidation(QuotaBridgeProtocol.PollSecondsHeaderName, pollSeconds);
            }

            return await Client.SendAsync(request, TestRuntime.Token).ConfigureAwait(false);
        }

        /// <summary>请求已接入账号清单，可按需带上脚本上报的轮询间隔。</summary>
        /// <param name="token">持久令牌，<see langword="null"/> 表示不带。</param>
        /// <param name="pollSeconds">上报的轮询间隔原文，<see langword="null"/> 表示不带该头。</param>
        public async Task<HttpResponseMessage> GetAccountsAsync(string? token, string? pollSeconds = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, QuotaBridgeServer.AccountsPath);

            if (token is not null)
            {
                request.Headers.TryAddWithoutValidation(QuotaBridgeProtocol.TokenHeaderName, token);
            }

            if (pollSeconds is not null)
            {
                request.Headers.TryAddWithoutValidation(QuotaBridgeProtocol.PollSecondsHeaderName, pollSeconds);
            }

            return await Client.SendAsync(request, TestRuntime.Token).ConfigureAwait(false);
        }

        /// <summary>推送一份快照，可按需带上脚本上报的轮询间隔。</summary>
        /// <param name="request">摄入请求。</param>
        /// <param name="token">持久令牌。</param>
        /// <param name="pollSeconds">上报的轮询间隔原文，<see langword="null"/> 表示不带该头。</param>
        public async Task<HttpResponseMessage> PostIngestAsync(
            QuotaBridgeIngestRequest request,
            string? token,
            string? pollSeconds = null)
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

            if (pollSeconds is not null)
            {
                message.Headers.TryAddWithoutValidation(QuotaBridgeProtocol.PollSecondsHeaderName, pollSeconds);
            }

            return await Client.SendAsync(message, TestRuntime.Token).ConfigureAwait(false);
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
    }

    /// <summary>可推进的测试时钟。</summary>
    private sealed class HostClock(DateTimeOffset now)
    {
        public DateTimeOffset Now { get; set; } = now;
    }
}
