using Pawland.Core.AiQuota;
using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;
using Pawland.Core.Settings;

namespace Pawland.Tests;

/// <summary>
/// 刷新边界（ADR-0008）：应用只对主动 HTTP 拉取源发请求，五个网页源的快照只能由篡改猴脚本推送，
/// 后台刷新不得用一次空采集把它们覆盖掉。
/// </summary>
public sealed class QuotaBridgeRefreshBoundaryTests : IDisposable
{
    private readonly string _directory;
    private readonly string _cachePath;
    private readonly FakeClock _clock = new();

    private readonly AiQuotaSettings _settings = new()
    {
        GeminiWebEnabled = true,
        OpenCodeGoEnabled = true,
        RefreshIntervalMinutes = 5,
    };

    private readonly FakeAiQuotaProvider _gemini = new(AiQuotaProviderKind.GeminiWeb, "Gemini")
    {
        Transport = AiQuotaProviderTransport.BridgePush,
    };

    private readonly FakeAiQuotaProvider _openCode = new(AiQuotaProviderKind.OpenCodeGo, "OpenCode Go")
    {
        Transport = AiQuotaProviderTransport.HttpPull,
    };

    public QuotaBridgeRefreshBoundaryTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "PawlandTests", Guid.NewGuid().ToString("N"));
        _cachePath = Path.Combine(_directory, "ai-quota-cache.json");

        _openCode.Result = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.OpenCodeGo,
            DisplayName = "OpenCode Go",
            FetchedAt = _clock.Now,
            Succeeded = true,
            Windows = [new QuotaWindow { Label = "本日", RemainingPercent = 20.0 }],
        };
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
    public async Task FullRefresh_KeepsBridgeSnapshotAndOnlyPullsHttpSource()
    {
        AiQuotaCapsuleService service = CreateService();

        // 脚本先推来一份新鲜快照，随后后台全量刷新。
        AiQuotaSnapshot pushed = Snapshot(remaining: 64.0);
        service.IngestSnapshot(pushed);
        await service.RefreshAsync(force: true, TestRuntime.Token).WaitAsync(TestRuntime.Token);

        // 网页源一次都没被采集，快照仍是脚本推来的那份。
        Assert.Equal(0, _gemini.CallCount);
        Assert.Null(_gemini.LastContext);

        AiQuotaSnapshot kept = Assert.IsType<AiQuotaSnapshot>(service.FindSnapshot(AiQuotaProviderKind.GeminiWeb));
        Assert.Same(pushed, kept);
        Assert.Equal(64.0, Assert.Single(kept.Windows).RemainingPercent!.Value, 6);
        Assert.False(kept.IsStale);

        // 主动拉取源照常刷新。
        Assert.Equal(1, _openCode.CallCount);
        Assert.True(service.UsesHttpPull(AiQuotaProviderKind.OpenCodeGo));
        Assert.False(service.UsesHttpPull(AiQuotaProviderKind.GeminiWeb));
    }

    [Fact]
    public async Task StaggeredQueue_NeverPicksBridgePushSource()
    {
        AiQuotaCapsuleService service = CreateService();

        for (int round = 0; round < 4; round++)
        {
            await service.RefreshNextAsync(TestRuntime.Token).WaitAsync(TestRuntime.Token);
        }

        Assert.Equal(0, _gemini.CallCount);
        Assert.Equal(4, _openCode.CallCount);
    }

    [Fact]
    public async Task SingleRefresh_OnBridgeSource_DoesNotTouchSnapshot()
    {
        AiQuotaCapsuleService service = CreateService();
        AiQuotaSnapshot pushed = Snapshot(remaining: 48.0);
        service.IngestSnapshot(pushed);

        await service
            .RefreshProviderAsync(AiQuotaProviderKind.GeminiWeb, force: true, TestRuntime.Token)
            .WaitAsync(TestRuntime.Token);

        Assert.Equal(0, _gemini.CallCount);
        Assert.Same(pushed, service.FindSnapshot(AiQuotaProviderKind.GeminiWeb));
    }

    /// <summary>构造一份脚本推送的成功快照。</summary>
    /// <param name="remaining">剩余百分比。</param>
    private AiQuotaSnapshot Snapshot(double remaining) => new()
    {
        Provider = AiQuotaProviderKind.GeminiWeb,
        DisplayName = "Gemini",
        FetchedAt = _clock.Now,
        Succeeded = true,
        Windows = [new QuotaWindow { Label = "本周", RemainingPercent = remaining }],
    };

    /// <summary>
    /// Stitch 与其余网页源同一口径：只接受脚本推送的快照，应用自己的刷新不会去拉它。
    /// </summary>
    [Fact]
    public async Task StitchWeb_IsBridgePushOnly_AndKeepsIngestedSnapshot()
    {
        var settings = new AiQuotaSettings
        {
            StitchWebEnabled = true,
            RefreshIntervalMinutes = 5,
        };

        var stitch = new FakeAiQuotaProvider(AiQuotaProviderKind.StitchWeb, "Stitch")
        {
            Transport = AiQuotaProviderTransport.BridgePush,
        };

        var service = new AiQuotaCapsuleService(
            settings,
            [stitch],
            new JsonFileCache<AiQuotaCacheState>(_cachePath, CapsulesJsonContext.Default.AiQuotaCacheState),
            _clock.Read);

        AiQuotaSnapshot pushed = new()
        {
            Provider = AiQuotaProviderKind.StitchWeb,
            DisplayName = "Stitch",
            FetchedAt = _clock.Now,
            Succeeded = true,
            Windows =
            [
                new QuotaWindow
                {
                    Label = "今日积分",
                    RemainingPercent = 83.75,
                    UsedAmount = 65,
                    TotalAmount = 400,
                    RemainingAmount = 335,
                    Unit = "积分",
                },
            ],
        };

        Assert.True(service.IngestSnapshot(pushed).Applied);

        await service.RefreshAsync(force: true, TestRuntime.Token).WaitAsync(TestRuntime.Token);
        await service
            .RefreshProviderAsync(AiQuotaProviderKind.StitchWeb, force: true, TestRuntime.Token)
            .WaitAsync(TestRuntime.Token);

        Assert.Equal(0, stitch.CallCount);
        Assert.Same(pushed, service.FindSnapshot(AiQuotaProviderKind.StitchWeb));
        Assert.False(service.UsesHttpPull(AiQuotaProviderKind.StitchWeb));
    }

    private AiQuotaCapsuleService CreateService()
        => new(
            _settings,
            [_gemini, _openCode],
            new JsonFileCache<AiQuotaCacheState>(_cachePath, CapsulesJsonContext.Default.AiQuotaCacheState),
            _clock.Read);
}
