using Pawland.Core.AiQuota;
using Pawland.Core.AiQuota.Cdp;
using Pawland.Core.Capsules;
using Pawland.Core.Settings;

namespace Pawland.Tests;

/// <summary>
/// 「添加账号」一次性连接器（ADR-0007）：探测器与 CDP 连接只在这里发生，
/// 连上后让来源读取页面会话并立刻断开。
/// </summary>
public sealed class AiQuotaSessionConnectorTests
{
    private static readonly Uri Endpoint =
        new("ws://127.0.0.1:9222/devtools/browser/6f8f5a3e-1c2b-4f6a-9d3e-2b1c0a9f8e7d");

    private readonly FakeAiQuotaProvider _gemini = new(AiQuotaProviderKind.GeminiWeb, "Gemini");

    public AiQuotaSessionConnectorTests()
    {
        _gemini.Result = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.GeminiWeb,
            DisplayName = "Gemini",
            Succeeded = true,
            Windows = [new QuotaWindow { Label = "当前用量", RemainingPercent = 60.0 }],
        };
    }

    [Fact]
    public async Task Connect_WithoutResolver_ReturnsFailure()
    {
        AiQuotaSessionConnector connector = Create(resolver: null);

        AiQuotaSnapshot? snapshot = await connector.ConnectAsync(AiQuotaProviderKind.GeminiWeb, cancellationToken: TestRuntime.Token);

        Assert.NotNull(snapshot);
        Assert.False(snapshot!.Succeeded);
        Assert.Contains("未配置浏览器远程调试端点", snapshot.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Connect_WhenEndpointMissing_ReturnsResolverReason()
    {
        var resolver = new StubChromiumEndpointResolver
        {
            Result = ChromiumEndpointResult.Failure("未找到 Microsoft Edge 的远程调试端口文件。"),
        };
        AiQuotaSessionConnector connector = Create(resolver);

        AiQuotaSnapshot? snapshot = await connector.ConnectAsync(AiQuotaProviderKind.GeminiWeb, cancellationToken: TestRuntime.Token);

        Assert.False(snapshot!.Succeeded);
        Assert.Equal("未找到 Microsoft Edge 的远程调试端口文件。", snapshot.ErrorMessage);
        Assert.Equal(1, resolver.ResolveCount);
        Assert.Equal(0, _gemini.CallCount);
    }

    [Fact]
    public async Task Connect_WithEndpoint_ConnectsOnceThenDisposes()
    {
        var resolver = new StubChromiumEndpointResolver { Result = ChromiumEndpointResult.Found(Endpoint) };
        var client = new FakeCdpClient();
        AiQuotaSessionConnector connector = Create(resolver, client);

        AiQuotaSnapshot? snapshot = await connector.ConnectAsync(AiQuotaProviderKind.GeminiWeb, cancellationToken: TestRuntime.Token);

        Assert.True(snapshot!.Succeeded);
        Assert.Equal(1, resolver.ResolveCount);
        Assert.Equal(1, client.ConnectCount);
        Assert.Equal(1, client.DisposeCount);
        Assert.Same(client, _gemini.LastContext!.Cdp);
        Assert.True(_gemini.LastContext.AllowInteractiveBrowserConnect);
    }

    [Fact]
    public async Task Connect_WhenConnectFails_ReturnsReasonAndDisposes()
    {
        var resolver = new StubChromiumEndpointResolver { Result = ChromiumEndpointResult.Found(Endpoint) };
        var client = new FakeCdpClient { ConnectFailure = new CdpProtocolException("连接被拒绝。") };
        AiQuotaSessionConnector connector = Create(resolver, client);

        AiQuotaSnapshot? snapshot = await connector.ConnectAsync(AiQuotaProviderKind.GeminiWeb, cancellationToken: TestRuntime.Token);

        Assert.False(snapshot!.Succeeded);
        Assert.Contains("无法连接浏览器", snapshot.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(1, client.DisposeCount);
        Assert.Equal(0, _gemini.CallCount);
    }

    [Fact]
    public async Task Connect_WithUnknownProvider_ReturnsNull()
    {
        var resolver = new StubChromiumEndpointResolver { Result = ChromiumEndpointResult.Found(Endpoint) };
        AiQuotaSessionConnector connector = Create(resolver, new FakeCdpClient());

        AiQuotaSnapshot? snapshot = await connector.ConnectAsync(AiQuotaProviderKind.WorkBuddy, cancellationToken: TestRuntime.Token);

        Assert.Null(snapshot);
    }

    private AiQuotaSessionConnector Create(
        IChromiumEndpointResolver? resolver,
        IChromiumCdpClient? client = null)
    {
        var settings = new AiQuotaSettings { GeminiWebEnabled = true };

        return new AiQuotaSessionConnector(
            settings,
            [_gemini],
            resolver,
            client is null ? null : _ => client);
    }
}
