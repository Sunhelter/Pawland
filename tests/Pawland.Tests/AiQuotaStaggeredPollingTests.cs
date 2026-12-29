using Pawland.Core.AiQuota;
using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;
using Pawland.Core.Settings;

namespace Pawland.Tests;

/// <summary>
/// 按源错峰轮询与单源手动刷新：轮转、并发去重、异常隔离、过期缓存回退与退避隔离（ADR-0007）。
/// </summary>
public sealed class AiQuotaStaggeredPollingTests : IDisposable
{
    private readonly string _directory;
    private readonly string _cachePath;
    private readonly FakeClock _clock = new();
    private readonly AiQuotaSettings _settings = new()
    {
        GeminiWebEnabled = true,
        WorkBuddyEnabled = true,
        OpenCodeGoEnabled = true,
        AntigravityWebEnabled = true,
        DeepSeekWebEnabled = true,
        RefreshIntervalMinutes = 5,
    };

    private readonly FakeAiQuotaProvider _gemini = new(AiQuotaProviderKind.GeminiWeb, "Gemini");
    private readonly FakeAiQuotaProvider _workBuddy = new(AiQuotaProviderKind.WorkBuddy, "WorkBuddy");
    private readonly FakeAiQuotaProvider _openCode = new(AiQuotaProviderKind.OpenCodeGo, "OpenCode Go");
    private readonly FakeAiQuotaProvider _antigravity = new(AiQuotaProviderKind.AntigravityWeb, "Antigravity");
    private readonly FakeAiQuotaProvider _deepSeek = new(AiQuotaProviderKind.DeepSeekWeb, "DeepSeek");

    public AiQuotaStaggeredPollingTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "PawlandTests", Guid.NewGuid().ToString("N"));
        _cachePath = Path.Combine(_directory, "ai-quota.json");

        _gemini.Result = Success(AiQuotaProviderKind.GeminiWeb, "Gemini", 40.0);
        _workBuddy.Result = Success(AiQuotaProviderKind.WorkBuddy, "WorkBuddy", 70.0);
        _openCode.Result = Success(AiQuotaProviderKind.OpenCodeGo, "OpenCode Go", 20.0);
        _antigravity.Result = Success(AiQuotaProviderKind.AntigravityWeb, "Antigravity", 60.0);
        _deepSeek.Result = Success(AiQuotaProviderKind.DeepSeekWeb, "DeepSeek", 90.0);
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
    public async Task RefreshNext_RefreshesOneProviderPerTickAndRotates()
    {
        AiQuotaCapsuleService service = CreateService();

        IReadOnlyList<AiQuotaSnapshot> first = await service.RefreshNextAsync(TestRuntime.Token);
        IReadOnlyList<AiQuotaSnapshot> second = await service.RefreshNextAsync(TestRuntime.Token);
        IReadOnlyList<AiQuotaSnapshot> third = await service.RefreshNextAsync(TestRuntime.Token);
        IReadOnlyList<AiQuotaSnapshot> fourth = await service.RefreshNextAsync(TestRuntime.Token);
        IReadOnlyList<AiQuotaSnapshot> fifth = await service.RefreshNextAsync(TestRuntime.Token);
        IReadOnlyList<AiQuotaSnapshot> sixth = await service.RefreshNextAsync(TestRuntime.Token);

        Assert.Equal(
            new[]
            {
                AiQuotaProviderKind.GeminiWeb,
                AiQuotaProviderKind.AntigravityWeb,
                AiQuotaProviderKind.WorkBuddy,
                AiQuotaProviderKind.OpenCodeGo,
                AiQuotaProviderKind.DeepSeekWeb,
                AiQuotaProviderKind.GeminiWeb,
            },
            new[]
            {
                Assert.Single(first).Provider,
                Assert.Single(second).Provider,
                Assert.Single(third).Provider,
                Assert.Single(fourth).Provider,
                Assert.Single(fifth).Provider,
                Assert.Single(sixth).Provider,
            });
        Assert.Equal(2, _gemini.CallCount);
        Assert.Equal(1, _workBuddy.CallCount);
        Assert.Equal(1, _openCode.CallCount);
        Assert.Equal(1, _antigravity.CallCount);
        Assert.Equal(1, _deepSeek.CallCount);
        Assert.Equal(5, service.CurrentSnapshots.Count);
    }

    [Fact]
    public async Task RefreshNext_ConcurrentCalls_ShareOneRequest()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _gemini.Gate = gate;
        AiQuotaCapsuleService service = CreateService();

        Task<IReadOnlyList<AiQuotaSnapshot>> first = service.RefreshNextAsync(TestRuntime.Token);
        Task<IReadOnlyList<AiQuotaSnapshot>> second = service.RefreshNextAsync(TestRuntime.Token);
        gate.SetResult();
        await Task.WhenAll(first, second);

        Assert.Equal(1, _gemini.CallCount);
        Assert.Equal(0, _workBuddy.CallCount);
    }

    [Fact]
    public async Task RefreshProvider_RefreshesOnlyRequestedSource()
    {
        AiQuotaCapsuleService service = CreateService();
        await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        IReadOnlyList<AiQuotaSnapshot> result = await service.RefreshProviderAsync(
            AiQuotaProviderKind.WorkBuddy,
            cancellationToken: TestRuntime.Token);

        AiQuotaSnapshot snapshot = Assert.Single(result);
        Assert.Equal(AiQuotaProviderKind.WorkBuddy, snapshot.Provider);
        Assert.Equal(2, _workBuddy.CallCount);
        Assert.Equal(1, _gemini.CallCount);
        Assert.Equal(1, _deepSeek.CallCount);
    }

    [Fact]
    public async Task RefreshProvider_OnFailure_KeepsPreviousSnapshotAndMarksStale()
    {
        AiQuotaCapsuleService service = CreateService();
        await service.RefreshAsync(cancellationToken: TestRuntime.Token);
        DateTimeOffset firstFetch = _clock.Now;

        _clock.Advance(TimeSpan.FromMinutes(3));
        _workBuddy.Throw = true;
        IReadOnlyList<AiQuotaSnapshot> result = await service.RefreshProviderAsync(
            AiQuotaProviderKind.WorkBuddy,
            cancellationToken: TestRuntime.Token);

        AiQuotaSnapshot stale = Assert.Single(result);
        Assert.Equal(AiQuotaProviderKind.WorkBuddy, stale.Provider);
        Assert.True(stale.IsStale);
        Assert.Equal(firstFetch, stale.FetchedAt);
        Assert.Contains("WorkBuddy", stale.ErrorMessage!, StringComparison.Ordinal);
        Assert.Equal(70.0, stale.Windows[0].RemainingPercent!.Value, 6);

        AiQuotaSnapshot gemini = Assert.Single(service.CurrentSnapshots, s => s.Provider == AiQuotaProviderKind.GeminiWeb);
        Assert.False(gemini.IsStale);
    }

    [Fact]
    public async Task RefreshNext_DoesNotChangeFullRefreshBackoff()
    {
        _gemini.Throw = true;
        _workBuddy.Throw = true;
        _openCode.Throw = true;
        _antigravity.Throw = true;
        _deepSeek.Throw = true;
        AiQuotaCapsuleService service = CreateService();

        await service.RefreshAsync(cancellationToken: TestRuntime.Token);
        Assert.Equal(1, service.ConsecutiveFailures);

        await service.RefreshNextAsync(TestRuntime.Token);
        await service.RefreshNextAsync(TestRuntime.Token);
        Assert.Equal(1, service.ConsecutiveFailures);
    }

    [Fact]
    public async Task IsStaggeredDue_UsesConfiguredInterval()
    {
        AiQuotaCapsuleService service = CreateService();
        Assert.True(service.IsStaggeredDue(_clock.Now));
        Assert.Null(service.NextStaggeredAt);

        await service.RefreshNextAsync(TestRuntime.Token);

        Assert.Equal(TimeSpan.FromMinutes(2), service.StaggeredInterval);
        Assert.Equal(_clock.Now.AddMinutes(2), service.NextStaggeredAt);
        Assert.False(service.IsStaggeredDue(_clock.Now.AddMinutes(1)));
        Assert.True(service.IsStaggeredDue(_clock.Now.AddMinutes(2)));
    }

    [Fact]
    public async Task RefreshAsync_StillRefreshesEveryEnabledSource()
    {
        AiQuotaCapsuleService service = CreateService();

        IReadOnlyList<AiQuotaSnapshot> snapshots = await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        Assert.Equal(5, snapshots.Count);
        Assert.All(
            new[] { _gemini, _workBuddy, _openCode, _antigravity, _deepSeek },
            provider => Assert.Equal(1, provider.CallCount));
    }

    [Fact]
    public async Task RefreshNext_WithNoEnabledSource_ReturnsEmptyAndIsNotDue()
    {
        _settings.GeminiWebEnabled = false;
        _settings.WorkBuddyEnabled = false;
        _settings.OpenCodeGoEnabled = false;
        _settings.AntigravityWebEnabled = false;
        _settings.DeepSeekWebEnabled = false;
        AiQuotaCapsuleService service = CreateService();

        Assert.False(service.HasRefreshableEntries());
        Assert.False(service.IsStaggeredDue(_clock.Now));
        Assert.Empty(await service.RefreshNextAsync(TestRuntime.Token));
        Assert.Empty(service.CurrentSnapshots);
        Assert.False(service.IsStaggeredDue(_clock.Now));
        Assert.Equal(0, service.ConsecutiveFailures);
    }

    [Fact]
    public void HasRefreshableEntries_WhenOnlyBridgePushSourcesEnabled_ReturnsFalseAndStaggeredNotDue()
    {
        _gemini.Transport = AiQuotaProviderTransport.BridgePush;
        _antigravity.Transport = AiQuotaProviderTransport.BridgePush;
        _workBuddy.Transport = AiQuotaProviderTransport.BridgePush;
        _deepSeek.Transport = AiQuotaProviderTransport.BridgePush;
        _settings.OpenCodeGoEnabled = false;
        AiQuotaCapsuleService service = CreateService();

        Assert.False(service.HasRefreshableEntries());
        Assert.False(service.IsStaggeredDue(_clock.Now));
    }

    [Fact]
    public void HasRefreshableEntries_WhenDirectHttpSourceEnabled_ReturnsTrueAndStaggeredDue()
    {
        _gemini.Transport = AiQuotaProviderTransport.BridgePush;
        _antigravity.Transport = AiQuotaProviderTransport.BridgePush;
        _workBuddy.Transport = AiQuotaProviderTransport.BridgePush;
        _deepSeek.Transport = AiQuotaProviderTransport.BridgePush;
        _openCode.Transport = AiQuotaProviderTransport.HttpPull;
        _settings.OpenCodeGoEnabled = true;
        AiQuotaCapsuleService service = CreateService();

        Assert.True(service.HasRefreshableEntries());
        Assert.True(service.IsStaggeredDue(_clock.Now));

        _settings.OpenCodeGoEnabled = false;

        Assert.False(service.HasRefreshableEntries());
        Assert.False(service.IsStaggeredDue(_clock.Now));
    }

    [Fact]
    public async Task RefreshProvider_WithInvalidKind_ReturnsEmptyWithoutCallingProviders()
    {
        AiQuotaCapsuleService service = CreateService();

        Assert.Empty(await service.RefreshProviderAsync((AiQuotaProviderKind)99, cancellationToken: TestRuntime.Token));
        Assert.All(
            new[] { _gemini, _workBuddy, _openCode, _antigravity, _deepSeek },
            provider => Assert.Equal(0, provider.CallCount));
    }

    [Fact]
    public async Task ConcurrentScopes_SaveCacheWithoutCorruption()
    {
        AiQuotaCapsuleService service = CreateService();

        await Task.WhenAll(
            service.RefreshAsync(force: true, cancellationToken: TestRuntime.Token),
            service.RefreshNextAsync(TestRuntime.Token),
            service.RefreshProviderAsync(AiQuotaProviderKind.WorkBuddy, cancellationToken: TestRuntime.Token));

        AiQuotaCacheState? state = CreateCache().Load();
        Assert.NotNull(state);
        Assert.NotEmpty(state.Snapshots);
        Assert.Equal(5, service.CurrentSnapshots.Count);
    }

    private static AiQuotaSnapshot Success(AiQuotaProviderKind kind, string displayName, double percent) => new()
    {
        Provider = kind,
        DisplayName = displayName,
        Succeeded = true,
        Windows = [new QuotaWindow { Label = "每周", RemainingPercent = percent }],
    };

    private JsonFileCache<AiQuotaCacheState> CreateCache()
        => new(_cachePath, CapsulesJsonContext.Default.AiQuotaCacheState);

    private AiQuotaCapsuleService CreateService()
        => new(
            _settings,
            [_gemini, _workBuddy, _openCode, _antigravity, _deepSeek],
            CreateCache(),
            _clock.Read);
}
