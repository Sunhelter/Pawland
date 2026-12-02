using Pawland.Core.AiQuota;
using Pawland.Core.AiQuota.Cdp;
using Pawland.Core.Capsules;
using Pawland.Core.Settings;

namespace Pawland.Tests;

/// <summary>
/// 浏览器采集的总开关（ADR-0007）：默认关闭，关闭时不得探测端口、不得连接浏览器，
/// 离开浏览器就没有数据的来源直接跳过刷新。
/// </summary>
public sealed class BrowserCollectionGatingTests
{
    private readonly string _directory;
    private readonly FakeAiQuotaProvider _gemini = new(AiQuotaProviderKind.GeminiWeb, "Gemini");
    private readonly FakeAiQuotaProvider _workBuddy = new(AiQuotaProviderKind.WorkBuddy, "WorkBuddy");

    public BrowserCollectionGatingTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "PawlandTests", Guid.NewGuid().ToString("N"));

        _gemini.Result = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.GeminiWeb,
            DisplayName = "Gemini",
            Succeeded = true,
            Windows = [new QuotaWindow { Label = "当前用量", RemainingPercent = 40.0 }],
        };
        _workBuddy.Result = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.WorkBuddy,
            DisplayName = "WorkBuddy",
            Succeeded = true,
            Windows = [new QuotaWindow { Label = "订阅积分", RemainingAmount = 100, Unit = "积分" }],
        };
    }

    [Fact]
    public void Settings_DefaultToBrowserCollectionDisabled()
    {
        var settings = new AiQuotaSettings();

        Assert.False(settings.BrowserCollectionEnabled);
    }

    [Fact]
    public async Task Refresh_WithoutInteractiveConsent_SkipsBrowserOnlySourcesWithoutProbing()
    {
        _gemini.BrowserOnly = true;
        _workBuddy.RequiresBrowser = false;

        var resolver = new StubChromiumEndpointResolver
        {
            Result = ChromiumEndpointResult.Found(
                new Uri("ws://127.0.0.1:9222/devtools/browser/6f8f5a3e-1c2b-4f6a-9d3e-2b1c0a9f8e7d")),
        };
        var client = new FakeCdpClient();
        AiQuotaCapsuleService service = CreateService(resolver, client);

        IReadOnlyList<AiQuotaSnapshot> snapshots = await service.RefreshAsync(
            allowInteractiveBrowserConnect: false,
            cancellationToken: TestRuntime.Token);

        // 只能靠页面 DOM 的来源在纯 HTTP 刷新里整轮都不参与；WorkBuddy 仍可走 HTTP 会话。
        Assert.Equal(0, _gemini.CallCount);
        Assert.Equal(1, _workBuddy.CallCount);
        Assert.Single(snapshots);
        Assert.Equal(0, resolver.ResolveCount);
        Assert.Equal(0, client.ConnectCount);
    }

    [Fact]
    public async Task Refresh_WhenProviderAsksForBrowserWhileDisabled_ReturnsReasonWithoutConnecting()
    {
        // WorkBuddy 这类来源在会话失效时会申请连接；关闭采集时直接拿不到客户端。
        _gemini.RequiresBrowser = true;
        _gemini.BrowserOnly = false;

        var resolver = new StubChromiumEndpointResolver
        {
            Result = ChromiumEndpointResult.Found(
                new Uri("ws://127.0.0.1:9222/devtools/browser/6f8f5a3e-1c2b-4f6a-9d3e-2b1c0a9f8e7d")),
        };
        var client = new FakeCdpClient();
        AiQuotaCapsuleService service = CreateService(resolver, client);

        await service.RefreshAsync(allowInteractiveBrowserConnect: true, cancellationToken: TestRuntime.Token);

        Assert.Null(_gemini.LastContext!.Cdp);
        Assert.Contains("浏览器采集未开启", _gemini.LastContext.CdpUnavailableReason, StringComparison.Ordinal);
        Assert.Equal(0, resolver.ResolveCount);
        Assert.Equal(0, client.ConnectCount);
    }

    private AiQuotaCapsuleService CreateService(StubChromiumEndpointResolver resolver, FakeCdpClient client)
    {
        var settings = new AiQuotaSettings
        {
            BrowserCollectionEnabled = false,
            GeminiWebEnabled = true,
            WorkBuddyEnabled = true,
        };

        var cache = new JsonFileCache<AiQuotaCacheState>(
            Path.Combine(_directory, "ai-quota.json"),
            CapsulesJsonContext.Default.AiQuotaCacheState);

        return new AiQuotaCapsuleService(
            settings,
            [_gemini, _workBuddy],
            cache,
            resolver,
            _ => client);
    }
}
