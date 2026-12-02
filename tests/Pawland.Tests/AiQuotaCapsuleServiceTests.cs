using Pawland.Core.AiQuota;
using Pawland.Core.AiQuota.Cdp;
using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;
using Pawland.Core.Settings;

namespace Pawland.Tests;

/// <summary>
/// AI 额度调度服务的测试：多源并发、单源隔离、缓存回退与并发合并下的取消隔离（ADR-0007）。
/// </summary>
public sealed class AiQuotaCapsuleServiceTests : IDisposable
{
    private readonly string _directory;
    private readonly string _cachePath;
    private readonly FakeClock _clock = new();
    // 本组测试覆盖的是「用户已开启浏览器采集」时的调度行为；关闭时的门控在 BrowserCollectionGatingTests 里。
    private readonly AiQuotaSettings _settings = new()
    {
        RefreshIntervalMinutes = 5,
        BrowserCollectionEnabled = true,
    };
    private readonly FakeAiQuotaProvider _gemini = new(AiQuotaProviderKind.GeminiWeb, "Gemini");
    private readonly FakeAiQuotaProvider _workBuddy = new(AiQuotaProviderKind.WorkBuddy, "WorkBuddy");
    private readonly FakeAiQuotaProvider _openCode = new(AiQuotaProviderKind.OpenCodeGo, "OpenCode Go");
    private readonly FakeAiQuotaProvider _antigravity = new(AiQuotaProviderKind.AntigravityWeb, "Antigravity");

    public AiQuotaCapsuleServiceTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "PawlandTests", Guid.NewGuid().ToString("N"));
        _cachePath = Path.Combine(_directory, "ai-quota.json");

        _gemini.Result = Success(AiQuotaProviderKind.GeminiWeb, "Gemini", 40.0);
        _workBuddy.Result = Success(AiQuotaProviderKind.WorkBuddy, "WorkBuddy", 70.0);
        _openCode.Result = Success(AiQuotaProviderKind.OpenCodeGo, "OpenCode Go", 20.0);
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
    public async Task Refresh_OnlyRefreshesEnabledSources()
    {
        AiQuotaCapsuleService service = CreateService();

        IReadOnlyList<AiQuotaSnapshot> snapshots = await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        Assert.Equal(2, snapshots.Count);
        Assert.Equal([AiQuotaProviderKind.GeminiWeb, AiQuotaProviderKind.WorkBuddy], snapshots.Select(item => item.Provider));
        Assert.Equal(1, _gemini.CallCount);
        Assert.Equal(1, _workBuddy.CallCount);
        Assert.Equal(0, _openCode.CallCount);
        Assert.Equal(0, _antigravity.CallCount);
        Assert.Equal(40.0, service.CurrentAggregate.TightestRemainingPercent!.Value, 6);
        Assert.Equal(AiQuotaProviderKind.GeminiWeb, service.CurrentAggregate.TightestProvider);
    }

    [Fact]
    public async Task Refresh_IsolatesSingleSourceFailure()
    {
        _gemini.Throw = true;
        AiQuotaCapsuleService service = CreateService();

        IReadOnlyList<AiQuotaSnapshot> snapshots = await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        Assert.Equal(2, snapshots.Count);
        Assert.False(snapshots[0].Succeeded);
        Assert.Contains("Gemini", snapshots[0].ErrorMessage!, StringComparison.Ordinal);
        Assert.Empty(snapshots[0].Windows);

        Assert.True(snapshots[1].Succeeded);
        Assert.Equal(70.0, service.CurrentAggregate.TightestRemainingPercent!.Value, 6);
        Assert.Equal(1, service.CurrentAggregate.FailedProviderCount);
    }

    [Fact]
    public async Task Refresh_AfterFailure_KeepsOriginalFetchedAtAndMarksStale()
    {
        AiQuotaCapsuleService service = CreateService();
        DateTimeOffset firstFetch = _clock.Now;
        await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        _clock.Advance(TimeSpan.FromMinutes(6));
        _gemini.Throw = true;

        IReadOnlyList<AiQuotaSnapshot> snapshots = await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        AiQuotaSnapshot stale = snapshots[0];
        Assert.True(stale.IsStale);
        Assert.Equal(firstFetch, stale.FetchedAt);
        Assert.Contains("Gemini", stale.ErrorMessage!, StringComparison.Ordinal);
        Assert.Equal(40.0, stale.Windows[0].RemainingPercent!.Value, 6);

        // 旧数值仍然可信，不会被当成失败或 0%。
        Assert.Equal(40.0, service.CurrentAggregate.TightestRemainingPercent!.Value, 6);

        // 缓存里仍保留原始时间戳与「非过期」标记，失败结果不会写回缓存。
        AiQuotaSnapshot? cached = CreateCache().Load()?.Find(AiQuotaProviderKind.GeminiWeb);
        Assert.NotNull(cached);
        Assert.Equal(firstFetch, cached.FetchedAt);
        Assert.False(cached.IsStale);
    }

    [Fact]
    public async Task Refresh_WhenFailureWithoutPreviousSuccess_ReportsFailureNotZero()
    {
        _gemini.Throw = true;
        _settings.WorkBuddyEnabled = false;
        AiQuotaCapsuleService service = CreateService();

        IReadOnlyList<AiQuotaSnapshot> snapshots = await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        AiQuotaSnapshot failed = Assert.Single(snapshots);
        Assert.False(failed.Succeeded);
        Assert.Empty(failed.Windows);
        Assert.Null(service.CurrentAggregate.TightestRemainingPercent);
        Assert.False(File.Exists(_cachePath));
    }

    [Fact]
    public async Task Refresh_WhenNotDue_ReturnsCurrentWithoutCallingProviders()
    {
        AiQuotaCapsuleService service = CreateService();
        await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        _clock.Advance(TimeSpan.FromMinutes(1));
        await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        Assert.Equal(1, _gemini.CallCount);

        await service.RefreshAsync(force: true, cancellationToken: TestRuntime.Token);
        Assert.Equal(2, _gemini.CallCount);
    }

    [Fact]
    public async Task Refresh_WhenSourceEnabledLater_RefreshesDespiteInterval()
    {
        AiQuotaCapsuleService service = CreateService();
        await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        // 未到刷新间隔，但新启用的来源还没有任何快照，必须补采一次。
        _settings.OpenCodeGoEnabled = true;
        await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        Assert.Equal(1, _openCode.CallCount);
        Assert.Equal(3, service.CurrentSnapshots.Count);
    }

    [Fact]
    public async Task IsRefreshDue_BecomesTrueOnlyAfterInterval()
    {
        AiQuotaCapsuleService service = CreateService();
        await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        Assert.Equal(_clock.Now.AddMinutes(5), service.NextRefreshAt);
        Assert.False(service.IsRefreshDue(_clock.Now.AddMinutes(4)));

        _clock.Advance(TimeSpan.FromMinutes(5));
        Assert.True(service.IsRefreshDue(_clock.Now));
    }

    [Fact]
    public async Task Refresh_WhenAllSourcesFail_BacksOff()
    {
        _gemini.Throw = true;
        _workBuddy.Throw = true;
        AiQuotaCapsuleService service = CreateService();

        await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        Assert.Equal(1, service.ConsecutiveFailures);
        Assert.Equal(_clock.Now.AddMinutes(10), service.NextRefreshAt);

        _clock.Now = _clock.Now.AddMinutes(10);
        await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        Assert.Equal(2, service.ConsecutiveFailures);
        Assert.Equal(_clock.Now.AddMinutes(20), service.NextRefreshAt);
    }

    [Fact]
    public async Task Refresh_WhenNoSourceEnabled_ReturnsEmptyAndKeepsInterval()
    {
        _settings.GeminiWebEnabled = false;
        _settings.WorkBuddyEnabled = false;
        AiQuotaCapsuleService service = CreateService();

        IReadOnlyList<AiQuotaSnapshot> snapshots = await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        Assert.Empty(snapshots);
        Assert.Empty(service.CurrentSnapshots);
        Assert.Equal(0, _gemini.CallCount);
        Assert.Equal(_clock.Now.AddMinutes(5), service.NextRefreshAt);
        Assert.Equal(0, service.ConsecutiveFailures);
    }

    [Fact]
    public async Task Refresh_PassesBrowserUnavailableReasonToProviders()
    {
        var resolver = new StubChromiumEndpointResolver
        {
            Result = ChromiumEndpointResult.Failure("未找到 Microsoft Edge 的远程调试端口文件。"),
        };
        AiQuotaCapsuleService service = CreateService(resolver);

        // 显式刷新才会去连浏览器，才会拿到「端口文件缺失」这类原因。
        await service.RefreshAsync(allowInteractiveBrowserConnect: true, cancellationToken: TestRuntime.Token);

        Assert.NotNull(_gemini.LastContext);
        Assert.Null(_gemini.LastContext!.Cdp);
        Assert.Contains("未找到 Microsoft Edge", _gemini.LastContext.CdpUnavailableReason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Refresh_WithAvailableEndpoint_ConnectsAndDisposesClient()
    {
        var resolver = new StubChromiumEndpointResolver
        {
            Result = ChromiumEndpointResult.Found(
                new Uri("ws://127.0.0.1:9222/devtools/browser/6f8f5a3e-1c2b-4f6a-9d3e-2b1c0a9f8e7d")),
        };
        var client = new FakeCdpClient();
        AiQuotaCapsuleService service = CreateService(resolver, _ => client);

        await service.RefreshAsync(allowInteractiveBrowserConnect: true, cancellationToken: TestRuntime.Token);

        Assert.Equal(1, client.ConnectCount);
        Assert.Equal(1, client.DisposeCount);
        Assert.Same(client, _gemini.LastContext!.Cdp);
    }

    [Fact]
    public async Task Refresh_WhenClientConnectFails_ReportsReasonAndKeepsOtherSourcesWorking()
    {
        var resolver = new StubChromiumEndpointResolver
        {
            Result = ChromiumEndpointResult.Found(
                new Uri("ws://127.0.0.1:9222/devtools/browser/6f8f5a3e-1c2b-4f6a-9d3e-2b1c0a9f8e7d")),
        };
        var client = new FakeCdpClient { ConnectFailure = new CdpProtocolException("连接被拒绝。") };
        AiQuotaCapsuleService service = CreateService(resolver, _ => client);

        IReadOnlyList<AiQuotaSnapshot> snapshots = await service.RefreshAsync(
            allowInteractiveBrowserConnect: true,
            cancellationToken: TestRuntime.Token);

        Assert.Equal(2, snapshots.Count);
        Assert.All(snapshots, snapshot => Assert.True(snapshot.Succeeded));
        Assert.Contains("无法连接浏览器的远程调试端口", _gemini.LastContext!.CdpUnavailableReason, StringComparison.Ordinal);
        Assert.Equal(1, client.DisposeCount);
    }

    [Fact]
    public async Task Refresh_WhenOnlyHttpSourcesEnabled_DoesNotTouchBrowser()
    {
        _settings.GeminiWebEnabled = false;
        _settings.WorkBuddyEnabled = false;
        _settings.OpenCodeGoEnabled = true;
        _openCode.RequiresBrowser = false;

        var resolver = new StubChromiumEndpointResolver
        {
            Result = ChromiumEndpointResult.Found(
                new Uri("ws://127.0.0.1:9222/devtools/browser/6f8f5a3e-1c2b-4f6a-9d3e-2b1c0a9f8e7d")),
        };
        var client = new FakeCdpClient();
        AiQuotaCapsuleService service = CreateService(resolver, _ => client);

        IReadOnlyList<AiQuotaSnapshot> snapshots = await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        Assert.Single(snapshots);
        Assert.Equal(0, resolver.ResolveCount);
        Assert.Equal(0, client.ConnectCount);
    }

    [Fact]
    public async Task Refresh_WhenConnectHangs_TimesOutWithoutBlockingSources()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = new FakeCdpClient { ConnectGate = gate };
        var resolver = new StubChromiumEndpointResolver
        {
            Result = ChromiumEndpointResult.Found(
                new Uri("ws://127.0.0.1:9222/devtools/browser/6f8f5a3e-1c2b-4f6a-9d3e-2b1c0a9f8e7d")),
        };
        // 单源预算给到 2 秒：连接预算取其一半（1 秒）后必然先超时，整轮又不会被并行测试的调度抖动打满。
        AiQuotaCapsuleService service = CreateService(resolver, _ => client, sourceTimeout: TimeSpan.FromSeconds(2));

        IReadOnlyList<AiQuotaSnapshot> snapshots = await service.RefreshAsync(
            allowInteractiveBrowserConnect: true,
            cancellationToken: TestRuntime.Token);

        Assert.All(snapshots, snapshot => Assert.True(snapshot.Succeeded));
        Assert.Contains("超时", _gemini.LastContext!.CdpUnavailableReason, StringComparison.Ordinal);

        gate.SetResult();
    }

    [Fact]
    public async Task Refresh_WhenResolverThrows_IsolatesTheFailure()
    {
        var resolver = new StubChromiumEndpointResolver { Throw = new InvalidOperationException("读取端口文件失败。") };
        AiQuotaCapsuleService service = CreateService(resolver);

        await service.RefreshAsync(allowInteractiveBrowserConnect: true, cancellationToken: TestRuntime.Token);

        Assert.Null(_gemini.LastContext!.Cdp);
        Assert.Contains("探测浏览器远程调试端口时出错", _gemini.LastContext.CdpUnavailableReason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Refresh_WhenOneSourceHangs_TimesOutWithoutBlockingOthers()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _gemini.Gate = gate;
        AiQuotaCapsuleService service = CreateService(sourceTimeout: TimeSpan.FromMilliseconds(120));

        IReadOnlyList<AiQuotaSnapshot> snapshots = await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        Assert.False(snapshots[0].Succeeded);
        Assert.Contains("超时", snapshots[0].ErrorMessage!, StringComparison.Ordinal);
        Assert.True(snapshots[1].Succeeded);

        gate.SetResult();
    }

    [Fact]
    public async Task CurrentSnapshots_ExcludesSourcesDisabledAfterRefresh()
    {
        AiQuotaCapsuleService service = CreateService();
        await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        _settings.WorkBuddyEnabled = false;

        AiQuotaSnapshot remaining = Assert.Single(service.CurrentSnapshots);
        Assert.Equal(AiQuotaProviderKind.GeminiWeb, remaining.Provider);
        Assert.Equal(1, service.CurrentAggregate.ProviderCount);
    }

    [Fact]
    public void Cache_RoundTripsResetCountdownAndPrecision()
    {
        DateTimeOffset resetsAt = _clock.Now.AddHours(3);
        CreateCache().Save(new AiQuotaCacheState
        {
            SavedAt = _clock.Now,
            Snapshots =
            [
                new AiQuotaSnapshot
                {
                    Provider = AiQuotaProviderKind.OpenCodeGo,
                    DisplayName = "OpenCode Go",
                    FetchedAt = _clock.Now,
                    Windows =
                    [
                        new QuotaWindow
                        {
                            Label = "滚动 5 小时",
                            RemainingPercent = 40,
                            ResetsAt = resetsAt,
                            ResetCountdown = TimeSpan.FromHours(3),
                            ResetPrecision = ResetTimePrecision.Second,
                        },
                    ],
                },
            ],
        });

        AiQuotaSnapshot? loaded = CreateCache().Load()?.Find(AiQuotaProviderKind.OpenCodeGo);

        Assert.NotNull(loaded);
        QuotaWindow window = Assert.Single(loaded.Windows);
        Assert.Equal(resetsAt, window.ResetsAt);
        Assert.Equal(TimeSpan.FromHours(3), window.ResetCountdown);
        Assert.Equal(ResetTimePrecision.Second, window.ResetPrecision);
    }

    [Fact]
    public void RestoreFromCache_MarksStaleAndKeepsRefreshDue()
    {
        DateTimeOffset cachedAt = _clock.Now.AddHours(-2);
        CreateCache().Save(new AiQuotaCacheState
        {
            SavedAt = cachedAt,
            Snapshots =
            [
                new AiQuotaSnapshot
                {
                    Provider = AiQuotaProviderKind.WorkBuddy,
                    DisplayName = "WorkBuddy",
                    FetchedAt = cachedAt,
                    Windows = [new QuotaWindow { Label = "套餐基础额度", RemainingAmount = 900, Unit = "积分" }],
                },
            ],
        });
        AiQuotaCapsuleService service = CreateService();

        service.RestoreFromCache();

        AiQuotaSnapshot snapshot = Assert.Single(service.CurrentSnapshots);
        Assert.True(snapshot.IsStale);
        Assert.Equal(cachedAt, snapshot.FetchedAt);
        Assert.True(service.IsRefreshDue(_clock.Now));
        Assert.Null(service.NextRefreshAt);
    }

    [Fact]
    public void RestoreFromCache_WhenCacheCorrupt_LeavesCurrentEmpty()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(_cachePath, "{ broken");
        AiQuotaCapsuleService service = CreateService();

        service.RestoreFromCache();

        Assert.Empty(service.CurrentSnapshots);
    }

    [Fact]
    public async Task RefreshAsync_ConcurrentCalls_ShareOneRequest()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _gemini.Gate = gate;
        AiQuotaCapsuleService service = CreateService();

        Task<IReadOnlyList<AiQuotaSnapshot>> timer = service.RefreshAsync(cancellationToken: TestRuntime.Token);
        Task<IReadOnlyList<AiQuotaSnapshot>> manual = service.RefreshAsync(force: true, cancellationToken: TestRuntime.Token);

        gate.SetResult();
        IReadOnlyList<AiQuotaSnapshot>[] results = await Task.WhenAll(timer, manual);

        Assert.Equal(1, _gemini.CallCount);
        Assert.Equal(2, results[0].Count);
        Assert.Same(results[0][0], results[1][0]);
    }

    [Fact]
    public async Task RefreshAsync_WhenLatecomerCancels_OnlyLatecomerThrows()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _gemini.Gate = gate;
        AiQuotaCapsuleService service = CreateService();

        using var latecomerCts = new CancellationTokenSource();
        Task<IReadOnlyList<AiQuotaSnapshot>> starter = service.RefreshAsync(cancellationToken: TestRuntime.Token);
        Task<IReadOnlyList<AiQuotaSnapshot>> latecomer = service.RefreshAsync(force: true, cancellationToken: latecomerCts.Token);

        latecomerCts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => latecomer);

        gate.SetResult();
        IReadOnlyList<AiQuotaSnapshot> result = await starter;

        Assert.Equal(2, result.Count);
        Assert.Equal(1, _gemini.CallCount);
    }

    [Fact]
    public async Task RefreshAsync_WhenAllWaitersCancel_CancelsUnderlyingRequestAndAllowsRetry()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceledSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _gemini.Gate = gate;
        _gemini.CanceledSignal = canceledSignal;
        AiQuotaCapsuleService service = CreateService();

        using var firstCts = new CancellationTokenSource();
        using var secondCts = new CancellationTokenSource();
        Task<IReadOnlyList<AiQuotaSnapshot>> first = service.RefreshAsync(cancellationToken: firstCts.Token);
        Task<IReadOnlyList<AiQuotaSnapshot>> second = service.RefreshAsync(force: true, cancellationToken: secondCts.Token);

        firstCts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.False(canceledSignal.Task.IsCompleted);

        secondCts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
        await canceledSignal.Task.WaitAsync(TimeSpan.FromSeconds(5), TestRuntime.Token);

        _gemini.Gate = null;
        IReadOnlyList<AiQuotaSnapshot> retried = await service.RefreshAsync(cancellationToken: TestRuntime.Token);

        Assert.Equal(2, retried.Count);
        Assert.Equal(2, _gemini.CallCount);
    }

    [Fact]
    public async Task RefreshAsync_WithPreCanceledToken_ThrowsWithoutCallingProviders()
    {
        AiQuotaCapsuleService service = CreateService();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.RefreshAsync(cancellationToken: cts.Token));
        Assert.Equal(0, _gemini.CallCount);
    }

    [Fact]
    public void Constructor_RejectsMissingDependencies()
    {
        JsonFileCache<AiQuotaCacheState> cache = CreateCache();
        IAiQuotaProvider[] providers = [_gemini];

        Assert.Throws<ArgumentNullException>(() => new AiQuotaCapsuleService(null!, providers, cache));
        Assert.Throws<ArgumentNullException>(() => new AiQuotaCapsuleService(_settings, null!, cache));
        Assert.Throws<ArgumentNullException>(() => new AiQuotaCapsuleService(_settings, providers, null!));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new AiQuotaCapsuleService(_settings, providers, cache, sourceTimeout: TimeSpan.Zero));
    }

    /// <summary>构造一个成功快照。</summary>
    /// <param name="kind">来源。</param>
    /// <param name="displayName">展示名称。</param>
    /// <param name="percent">剩余百分比。</param>
    private static AiQuotaSnapshot Success(AiQuotaProviderKind kind, string displayName, double percent) => new()
    {
        Provider = kind,
        DisplayName = displayName,
        Succeeded = true,
        Windows = [new QuotaWindow { Label = "每周", RemainingPercent = percent }],
    };

    private JsonFileCache<AiQuotaCacheState> CreateCache()
        => new(_cachePath, CapsulesJsonContext.Default.AiQuotaCacheState);

    /// <summary>构造服务；默认不带端点解析器，所有来源都走「无浏览器」路径。</summary>
    /// <param name="resolver">端点解析器。</param>
    /// <param name="clientFactory">CDP 客户端工厂。</param>
    /// <param name="sourceTimeout">单源超时。</param>
    private AiQuotaCapsuleService CreateService(
        IChromiumEndpointResolver? resolver = null,
        Func<Uri, IChromiumCdpClient>? clientFactory = null,
        TimeSpan? sourceTimeout = null)
        => new(
            _settings,
            [_gemini, _workBuddy, _openCode, _antigravity],
            CreateCache(),
            resolver,
            clientFactory,
            _clock.Read,
            sourceTimeout);
}
