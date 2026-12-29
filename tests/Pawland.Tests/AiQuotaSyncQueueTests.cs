using Pawland.Core.AiQuota;
using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;
using Pawland.Core.Settings;

namespace Pawland.Tests;

/// <summary>
/// 统一更新队列（浏览器源与 API Key 共用冷却、轮转与手动排队规则）。
/// </summary>
public sealed class AiQuotaSyncQueueTests : IDisposable
{
    private readonly string _directory;
    private readonly string _cachePath;
    private readonly FakeClock _clock = new();
    private readonly AiQuotaSettings _settings = new()
    {
        Enabled = true,
        GeminiWebEnabled = true,
        OpenCodeGoEnabled = true,
        StaggeredPollIntervalMinutes = 2,
    };

    private readonly FakeAiQuotaProvider _gemini = new(AiQuotaProviderKind.GeminiWeb, "Gemini")
    {
        Transport = AiQuotaProviderTransport.BridgePush,
    };

    private readonly FakeAiQuotaProvider _openCode = new(AiQuotaProviderKind.OpenCodeGo, "OpenCode Go")
    {
        Transport = AiQuotaProviderTransport.HttpPull,
    };

    public AiQuotaSyncQueueTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "PawlandTests", Guid.NewGuid().ToString("N"));
        _cachePath = Path.Combine(_directory, "ai-quota.json");

        _openCode.Result = Success(AiQuotaProviderKind.OpenCodeGo, "OpenCode Go", _clock.Now, 50.0);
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
    public void RegularSlot_SharesGlobalCooldownAndAlternatesBetweenBridgeAndHttpPull()
    {
        AiQuotaCapsuleService service = CreateService();
        AiQuotaSyncQueue queue = service.SyncQueue;

        // 展示顺序：GeminiWeb（BridgePush）在 OpenCodeGo（HttpPull）之前。
        QuotaSyncBatch first = queue.DequeueBatch(AiQuotaProviderTransport.BridgePush, _clock.Now, yieldToOtherTransport: true);
        Assert.Equal(AiQuotaProviderKind.GeminiWeb, first.Regular!.Value.Entry.Provider);

        // 全局冷却 2 分钟内，HttpPull 不得抢占第二个常规槽。
        _clock.Advance(TimeSpan.FromSeconds(30));
        QuotaSyncBatch blocked = queue.DequeueBatch(AiQuotaProviderTransport.HttpPull, _clock.Now, yieldToOtherTransport: true);
        Assert.Null(blocked.Regular);
        Assert.False(blocked.RegularAllowed);
        Assert.Equal(TimeSpan.FromSeconds(90), blocked.RemainingCooldown);

        // 冷却到期后，最久未派发的 OpenCodeGo 取得常规槽，此时 BridgePush 应让位。
        _clock.Advance(TimeSpan.FromSeconds(90));
        Assert.False(queue.HasPendingWork(AiQuotaProviderTransport.BridgePush, _clock.Now, yieldToOtherTransport: true));
        Assert.True(queue.HasPendingWork(AiQuotaProviderTransport.HttpPull, _clock.Now, yieldToOtherTransport: true));

        QuotaSyncBatch second = queue.DequeueBatch(AiQuotaProviderTransport.HttpPull, _clock.Now, yieldToOtherTransport: true);
        Assert.Equal(AiQuotaProviderKind.OpenCodeGo, second.Regular!.Value.Entry.Provider);
    }

    [Fact]
    public void RegularSlot_YieldsWhenOtherTransportIsOlderAndDoesNotStarveWhenBridgeOffline()
    {
        AiQuotaCapsuleService service = CreateService();
        AiQuotaSyncQueue queue = service.SyncQueue;

        // Gemini 更久未更新，OpenCodeGo 刚更新但已过 2 分钟冷却。
        QuotaEntryKey geminiKey = QuotaEntryKey.Create(QuotaEntryKey.DefaultAccountId, AiQuotaProviderKind.GeminiWeb);
        QuotaEntryKey openCodeKey = QuotaEntryKey.Create(QuotaEntryKey.DefaultAccountId, AiQuotaProviderKind.OpenCodeGo);
        queue.RecordSync(geminiKey, _clock.Now.AddMinutes(-10));
        queue.RecordSync(openCodeKey, _clock.Now.AddMinutes(-3));

        // 桥接在线：HttpPull 让位给更旧的 Gemini。
        Assert.False(queue.HasPendingWork(AiQuotaProviderTransport.HttpPull, _clock.Now, yieldToOtherTransport: true));
        QuotaSyncBatch yieldedHttp = queue.DequeueBatch(AiQuotaProviderTransport.HttpPull, _clock.Now, yieldToOtherTransport: true);
        Assert.Null(yieldedHttp.Regular);
        Assert.True(yieldedHttp.YieldedToOtherTransport);

        // 桥接离线：HttpPull 不让位，避免 API Key 饿死。
        Assert.True(queue.HasPendingWork(AiQuotaProviderTransport.HttpPull, _clock.Now, yieldToOtherTransport: false));
        QuotaSyncBatch offlineHttp = queue.DequeueBatch(AiQuotaProviderTransport.HttpPull, _clock.Now, yieldToOtherTransport: false);
        Assert.Equal(AiQuotaProviderKind.OpenCodeGo, offlineHttp.Regular!.Value.Entry.Provider);

        // 反过来，OpenCodeGo 更旧时，活跃桥接端也让位给 HttpPull（推进足够时间确保新 sync 晚于旧派发位）。
        _clock.Advance(TimeSpan.FromMinutes(15));
        queue.RecordSync(openCodeKey, _clock.Now.AddMinutes(-10));
        queue.RecordSync(geminiKey, _clock.Now.AddMinutes(-3));

        QuotaSyncBatch yieldedBridge = queue.DequeueBatch(AiQuotaProviderTransport.BridgePush, _clock.Now, yieldToOtherTransport: true);
        Assert.Null(yieldedBridge.Regular);
        Assert.True(yieldedBridge.YieldedToOtherTransport);
    }

    [Fact]
    public void RestoreFromCache_RecentSnapshotsHonorCooldownWhileExpiredOnesAreDueImmediately()
    {
        DateTimeOffset recent = _clock.Now.AddSeconds(-30);
        DateTimeOffset outdated = _clock.Now.AddMinutes(-5);
        CreateCache().Save(new AiQuotaCacheState
        {
            SavedAt = recent,
            Snapshots =
            [
                Success(AiQuotaProviderKind.GeminiWeb, "Gemini", recent, 70.0),
                Success(AiQuotaProviderKind.OpenCodeGo, "OpenCode Go", recent, 80.0),
            ],
        });

        AiQuotaCapsuleService recentService = CreateService();
        recentService.RestoreFromCache();

        Assert.All(recentService.CurrentSnapshots, snapshot => Assert.False(snapshot.IsStale));
        Assert.False(recentService.SyncQueue.HasPendingWork(AiQuotaProviderTransport.BridgePush, _clock.Now, yieldToOtherTransport: false));
        Assert.False(recentService.SyncQueue.HasPendingWork(AiQuotaProviderTransport.HttpPull, _clock.Now, yieldToOtherTransport: false));

        CreateCache().Save(new AiQuotaCacheState
        {
            SavedAt = outdated,
            Snapshots =
            [
                Success(AiQuotaProviderKind.GeminiWeb, "Gemini", outdated, 70.0),
                Success(AiQuotaProviderKind.OpenCodeGo, "OpenCode Go", outdated, 80.0),
            ],
        });

        AiQuotaCapsuleService expiredService = CreateService();
        expiredService.RestoreFromCache();

        Assert.All(expiredService.CurrentSnapshots, snapshot => Assert.False(snapshot.IsStale));
        Assert.True(expiredService.SyncQueue.HasPendingWork(AiQuotaProviderTransport.BridgePush, _clock.Now, yieldToOtherTransport: false));
        Assert.True(expiredService.SyncQueue.HasPendingWork(AiQuotaProviderTransport.HttpPull, _clock.Now, yieldToOtherTransport: false));
    }

    [Fact]
    public async Task ManualQueue_BypassesCooldownForBothTransportsAndClearsOnFailure()
    {
        AiQuotaCapsuleService service = CreateService();
        AiQuotaSyncQueue queue = service.SyncQueue;
        QuotaEntryKey geminiKey = QuotaEntryKey.Create(QuotaEntryKey.DefaultAccountId, AiQuotaProviderKind.GeminiWeb);
        QuotaEntryKey openCodeKey = QuotaEntryKey.Create(QuotaEntryKey.DefaultAccountId, AiQuotaProviderKind.OpenCodeGo);

        // 先占满常规冷却。
        queue.RecordSync(geminiKey, _clock.Now);
        queue.RecordSync(openCodeKey, _clock.Now);
        _ = queue.DequeueBatch(AiQuotaProviderTransport.BridgePush, _clock.Now, yieldToOtherTransport: false);

        // 手动刷新两类来源均不受常规冷却限制。
        queue.EnqueueManual(geminiKey);
        queue.EnqueueManual(openCodeKey);
        Assert.True(queue.IsRefreshQueued(geminiKey));
        Assert.True(queue.IsRefreshQueued(openCodeKey));

        QuotaSyncBatch bridgeBatch = queue.DequeueBatch(AiQuotaProviderTransport.BridgePush, _clock.Now, yieldToOtherTransport: true);
        Assert.Null(bridgeBatch.Regular);
        QuotaSyncDispatchItem manualBridge = Assert.Single(bridgeBatch.Manual);
        Assert.Equal(geminiKey, manualBridge.Entry);
        Assert.True(manualBridge.Manual);
        Assert.True(queue.IsRefreshQueued(geminiKey));

        queue.RecordSync(geminiKey, _clock.Now);
        Assert.False(queue.IsRefreshQueued(geminiKey));

        // API Key 失败时也必须清除手动排队并更新冷却时间戳，防止高频重试。
        _openCode.Throw = true;
        IReadOnlyList<AiQuotaSnapshot> results = await service.ProcessHttpPullQueueAsync(yieldToBridge: true, TestRuntime.Token);
        AiQuotaSnapshot failed = Assert.Single(results);
        Assert.False(failed.Succeeded);
        Assert.Equal(1, _openCode.CallCount);
        Assert.False(queue.IsRefreshQueued(openCodeKey));
        Assert.False(queue.HasPendingWork(AiQuotaProviderTransport.HttpPull, _clock.Now.AddSeconds(30), yieldToOtherTransport: false));
    }

    [Fact]
    public void ModuleDisabled_StopsDispatchForBothTransports()
    {
        _settings.Enabled = false;
        AiQuotaCapsuleService service = CreateService();
        AiQuotaSyncQueue queue = service.SyncQueue;

        queue.EnqueueManualAll();

        Assert.False(queue.HasPendingWork(AiQuotaProviderTransport.BridgePush, _clock.Now, yieldToOtherTransport: false));
        Assert.False(queue.HasPendingWork(AiQuotaProviderTransport.HttpPull, _clock.Now, yieldToOtherTransport: false));
        Assert.Null(queue.DequeueBatch(AiQuotaProviderTransport.BridgePush, _clock.Now, yieldToOtherTransport: false).Regular);
        Assert.Empty(queue.DequeueBatch(AiQuotaProviderTransport.BridgePush, _clock.Now, yieldToOtherTransport: false).Manual);
        Assert.Null(queue.DequeueBatch(AiQuotaProviderTransport.HttpPull, _clock.Now, yieldToOtherTransport: false).Regular);
        Assert.Empty(queue.DequeueBatch(AiQuotaProviderTransport.HttpPull, _clock.Now, yieldToOtherTransport: false).Manual);
    }

    [Fact]
    public void ManualDispatchLease_ClockRollback_ExpiresImmediately()
    {
        AiQuotaCapsuleService service = CreateService();
        AiQuotaSyncQueue queue = service.SyncQueue;
        var geminiKey = QuotaEntryKey.Create(QuotaEntryKey.DefaultAccountId, AiQuotaProviderKind.GeminiWeb);

        queue.EnqueueManual(geminiKey);
        _ = queue.DequeueBatch(AiQuotaProviderTransport.BridgePush, _clock.Now, yieldToOtherTransport: false);
        Assert.True(queue.IsRefreshQueued(geminiKey));

        _clock.Now = _clock.Now.AddMinutes(-1);

        Assert.False(queue.IsManualPending(geminiKey, _clock.Now));
        Assert.False(queue.IsRefreshQueued(geminiKey));
    }

    private AiQuotaCapsuleService CreateService()
        => new(
            _settings,
            [_gemini, _openCode],
            CreateCache(),
            clock: () => _clock.Now,
            sourceTimeout: TimeSpan.FromSeconds(5));

    private JsonFileCache<AiQuotaCacheState> CreateCache()
        => new(_cachePath, CapsulesJsonContext.Default.AiQuotaCacheState);

    private static AiQuotaSnapshot Success(
        AiQuotaProviderKind kind,
        string displayName,
        DateTimeOffset fetchedAt,
        double remainingPercent)
        => new()
        {
            Provider = kind,
            DisplayName = displayName,
            FetchedAt = fetchedAt,
            Succeeded = true,
            IsStale = false,
            Windows = [new QuotaWindow { Label = "滚动", RemainingPercent = remainingPercent }],
        };
}
