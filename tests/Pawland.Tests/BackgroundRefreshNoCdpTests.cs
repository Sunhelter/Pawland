using Pawland.Core.AiQuota;
using Pawland.Core.AiQuota.Cdp;
using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;
using Pawland.Core.Settings;

namespace Pawland.Tests;

/// <summary>
/// 后台零 CDP 的回归测试（ADR-0007 变更记录）：定时错峰轮询与非显式刷新一律不探测端口、
/// 不建立浏览器连接，只有用户显式触发时才允许连一次。
/// </summary>
public sealed class BackgroundRefreshNoCdpTests : IDisposable
{
    private readonly string _directory;
    private readonly FakeClock _clock = new();
    private readonly AiQuotaSettings _settings = new()
    {
        BrowserCollectionEnabled = true,
        GeminiWebEnabled = true,
        WorkBuddyEnabled = true,
        AntigravityWebEnabled = true,
        RefreshIntervalMinutes = 5,
    };

    private readonly FakeAiQuotaProvider _gemini = new(AiQuotaProviderKind.GeminiWeb, "Gemini");
    private readonly FakeAiQuotaProvider _workBuddy = new(AiQuotaProviderKind.WorkBuddy, "WorkBuddy");
    private readonly FakeAiQuotaProvider _antigravity = new(AiQuotaProviderKind.AntigravityWeb, "Antigravity");

    public BackgroundRefreshNoCdpTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "PawlandTests", Guid.NewGuid().ToString("N"));

        _gemini.Result = Success(AiQuotaProviderKind.GeminiWeb, "Gemini", 40.0);
        _workBuddy.Result = Success(AiQuotaProviderKind.WorkBuddy, "WorkBuddy", 70.0);
        _antigravity.Result = Success(AiQuotaProviderKind.AntigravityWeb, "Antigravity", 60.0);
    }

    public void Dispose()
    {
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

    [Fact]
    public async Task StaggeredRefresh_NeverProbesOrConnects()
    {
        var resolver = Found();
        var client = new FakeCdpClient();
        AiQuotaCapsuleService service = CreateService(resolver, client);

        await service.RefreshNextAsync(TestRuntime.Token);
        await service.RefreshNextAsync(TestRuntime.Token);

        // 后台队列整轮跑完也不该探测端口、更不该连浏览器——那正是远程调试授权弹窗的来源。
        Assert.Equal(0, resolver.ResolveCount);
        Assert.Equal(0, client.ConnectCount);
        Assert.Equal(0, client.AttachCount);
    }

    [Fact]
    public async Task StaggeredRefresh_TellsProviderBrowserIsNotAllowed()
    {
        var client = new FakeCdpClient();
        AiQuotaCapsuleService service = CreateService(Found(), client);

        await service.RefreshNextAsync(TestRuntime.Token);

        Assert.NotNull(_gemini.LastContext);
        Assert.False(_gemini.LastContext!.AllowInteractiveBrowserConnect);
        Assert.Null(_gemini.LastContext.Cdp);
        Assert.Contains(
            AiQuotaFetchContext.BackgroundNoBrowserReason,
            _gemini.LastContext.CdpUnavailableReason,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task FullRefresh_WithoutInteractiveConsent_DoesNotConnect()
    {
        var resolver = Found();
        var client = new FakeCdpClient();
        AiQuotaCapsuleService service = CreateService(resolver, client);

        await service.RefreshAsync(
            force: true,
            allowInteractiveBrowserConnect: false,
            TestRuntime.Token);

        Assert.Equal(0, resolver.ResolveCount);
        Assert.Equal(0, client.ConnectCount);
        Assert.Null(_workBuddy.LastContext!.Cdp);
    }

    [Fact]
    public async Task FullRefresh_WithInteractiveConsent_ConnectsOnceAndReusesIt()
    {
        var resolver = Found();
        var client = new FakeCdpClient();
        AiQuotaCapsuleService service = CreateService(resolver, client);

        await service.RefreshAsync(
            force: true,
            allowInteractiveBrowserConnect: true,
            TestRuntime.Token);

        // 同一轮内多个来源复用同一个连接，不能每家各连一次。
        Assert.Equal(1, resolver.ResolveCount);
        Assert.Equal(1, client.ConnectCount);
        Assert.Same(client, _gemini.LastContext!.Cdp);
        Assert.Same(client, _workBuddy.LastContext!.Cdp);
    }

    [Fact]
    public async Task SingleProviderRefresh_AllowsExactlyOneConnect()
    {
        var resolver = Found();
        var client = new FakeCdpClient();
        AiQuotaCapsuleService service = CreateService(resolver, client);

        await service.RefreshProviderAsync(
            AiQuotaProviderKind.AntigravityWeb,
            force: true,
            allowInteractiveBrowserConnect: true,
            TestRuntime.Token);

        Assert.Equal(1, client.ConnectCount);
        Assert.Same(client, _antigravity.LastContext!.Cdp);
    }

    [Fact]
    public async Task StaggeredQueue_SkipsSourcesThatOnlyHavePageData()
    {
        // 只有页面数据的来源不进后台队列：逐轮推进也不会轮到它。
        _antigravity.BrowserOnly = true;
        AiQuotaCapsuleService service = CreateService(Found(), new FakeCdpClient());

        await service.RefreshNextAsync(TestRuntime.Token);
        await service.RefreshNextAsync(TestRuntime.Token);
        await service.RefreshNextAsync(TestRuntime.Token);

        Assert.Equal(0, _antigravity.CallCount);
        Assert.Equal(2, _gemini.CallCount);
        Assert.Equal(1, _workBuddy.CallCount);
    }

    [Fact]
    public async Task InteractiveRefresh_StillIncludesPageOnlySources()
    {
        _antigravity.BrowserOnly = true;
        AiQuotaCapsuleService service = CreateService(Found(), new FakeCdpClient());

        await service.RefreshAsync(
            force: true,
            allowInteractiveBrowserConnect: true,
            TestRuntime.Token);

        Assert.Equal(1, _antigravity.CallCount);
    }

    private static StubChromiumEndpointResolver Found() => new()
    {
        Result = ChromiumEndpointResult.Found(
            new Uri("ws://127.0.0.1:9222/devtools/browser/6f8f5a3e-1c2b-4f6a-9d3e-2b1c0a9f8e7d")),
    };

    private static AiQuotaSnapshot Success(AiQuotaProviderKind kind, string displayName, double percent) => new()
    {
        Provider = kind,
        DisplayName = displayName,
        Succeeded = true,
        Windows = [new QuotaWindow { Label = "每周", RemainingPercent = percent }],
    };

    private AiQuotaCapsuleService CreateService(
        IChromiumEndpointResolver resolver,
        IChromiumCdpClient client)
    {
        var cache = new JsonFileCache<AiQuotaCacheState>(
            Path.Combine(_directory, "ai-quota.json"),
            CapsulesJsonContext.Default.AiQuotaCacheState);

        return new AiQuotaCapsuleService(
            _settings,
            [_gemini, _workBuddy, _antigravity],
            cache,
            resolver,
            _ => client,
            _clock.Read);
    }
}
