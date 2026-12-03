using Pawland.Core.AiQuota;
using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;
using Pawland.Core.Settings;

namespace Pawland.Tests;

/// <summary>
/// 刷新路径零浏览器（ADR-0007）：全量、单源与后台错峰三条路径都只读已保存的会话或 API Key，
/// 浏览器连接只发生在「添加账号」弹窗里。
/// </summary>
public sealed class BackgroundRefreshNoCdpTests : IDisposable
{
    private readonly string _directory;
    private readonly FakeClock _clock = new();
    private readonly AiQuotaSettings _settings = new()
    {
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
    public async Task StaggeredRefresh_TellsProviderBrowserIsNotAllowed()
    {
        AiQuotaCapsuleService service = CreateService();

        await service.RefreshNextAsync(TestRuntime.Token);

        Assert.NotNull(_gemini.LastContext);
        Assert.False(_gemini.LastContext!.AllowInteractiveBrowserConnect);
        Assert.Null(_gemini.LastContext.Cdp);
    }

    [Fact]
    public async Task FullRefresh_NeverOffersBrowserToProviders()
    {
        AiQuotaCapsuleService service = CreateService();

        await service.RefreshAsync(force: true, TestRuntime.Token);

        Assert.Null(_gemini.LastContext!.Cdp);
        Assert.Null(_workBuddy.LastContext!.Cdp);
    }

    [Fact]
    public async Task SingleRefresh_NeverOffersBrowserToProvider()
    {
        AiQuotaCapsuleService service = CreateService();

        await service.RefreshProviderAsync(AiQuotaProviderKind.AntigravityWeb, force: true, TestRuntime.Token);

        Assert.Null(_antigravity.LastContext!.Cdp);
    }

    [Fact]
    public async Task StaggeredQueue_SkipsSourcesThatOnlyHavePageData()
    {
        // 只有页面数据的来源不进后台队列：逐轮推进也不会轮到它。
        _antigravity.BrowserOnly = true;
        AiQuotaCapsuleService service = CreateService();

        await service.RefreshNextAsync(TestRuntime.Token);
        await service.RefreshNextAsync(TestRuntime.Token);
        await service.RefreshNextAsync(TestRuntime.Token);

        Assert.Equal(0, _antigravity.CallCount);
        Assert.Equal(2, _gemini.CallCount);
        Assert.Equal(1, _workBuddy.CallCount);
    }

    [Fact]
    public async Task FullRefresh_SkipsPageOnlySources()
    {
        // 没有可静默刷新的路径时，全量刷新也不为它连浏览器，只在「添加账号」里由用户手动处理。
        _antigravity.BrowserOnly = true;
        AiQuotaCapsuleService service = CreateService();

        await service.RefreshAsync(force: true, TestRuntime.Token);

        Assert.Equal(0, _antigravity.CallCount);
        Assert.Equal(1, _gemini.CallCount);
    }

    private static AiQuotaSnapshot Success(AiQuotaProviderKind kind, string displayName, double percent) => new()
    {
        Provider = kind,
        DisplayName = displayName,
        Succeeded = true,
        Windows = [new QuotaWindow { Label = "每周", RemainingPercent = percent }],
    };

    private AiQuotaCapsuleService CreateService()
    {
        var cache = new JsonFileCache<AiQuotaCacheState>(
            Path.Combine(_directory, "ai-quota.json"),
            CapsulesJsonContext.Default.AiQuotaCacheState);

        return new AiQuotaCapsuleService(
            _settings,
            [_gemini, _workBuddy, _antigravity],
            cache,
            _clock.Read);
    }
}
