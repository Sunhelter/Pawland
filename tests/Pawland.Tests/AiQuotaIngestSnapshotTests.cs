using Pawland.Core.AiQuota;
using Pawland.Core.Capsules;
using Pawland.Core.Settings;

namespace Pawland.Tests;

/// <summary>
/// 外部快照摄入的测试（ADR-0008）：篡改猴桥接送来的快照复用刷新路径的合并语义——
/// 成功替换并落盘、失败保留历史窗口并标过期、未启用来源不污染胶囊列表，且不改变轮询节奏。
/// </summary>
public sealed class AiQuotaIngestSnapshotTests : IDisposable
{
    private readonly string _directory;
    private readonly string _cachePath;
    private readonly FakeClock _clock = new();
    private readonly AiQuotaSettings _settings = new() { GeminiWebEnabled = true, WorkBuddyEnabled = true };
    private readonly FakeAiQuotaProvider _gemini = new(AiQuotaProviderKind.GeminiWeb, "Gemini");
    private readonly FakeAiQuotaProvider _workBuddy = new(AiQuotaProviderKind.WorkBuddy, "WorkBuddy");

    public AiQuotaIngestSnapshotTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "PawlandTests", Guid.NewGuid().ToString("N"));
        _cachePath = Path.Combine(_directory, "ai-quota-cache.json");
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
    public void Ingest_Success_UpdatesSnapshotAndWritesCache()
    {
        AiQuotaCapsuleService service = CreateService();
        AiQuotaSnapshot incoming = Snapshot(AiQuotaProviderKind.GeminiWeb, remaining: 64.0);

        AiQuotaIngestResult result = service.IngestSnapshot(incoming);

        Assert.True(result.Applied);
        Assert.Null(result.Message);
        Assert.Same(incoming, result.Snapshot);
        Assert.Same(incoming, service.FindSnapshot(AiQuotaProviderKind.GeminiWeb));
        Assert.True(incoming.Succeeded);
        Assert.False(incoming.IsStale);

        AiQuotaSnapshot cached = Assert.IsType<AiQuotaSnapshot>(CreateCache().Load()?.Find(AiQuotaProviderKind.GeminiWeb));
        Assert.Equal(64.0, cached.Windows[0].RemainingPercent!.Value, 6);
        Assert.False(cached.IsStale);
    }

    [Fact]
    public void Ingest_Failure_KeepsPreviousWindowsAndMarksStale()
    {
        AiQuotaCapsuleService service = CreateService();
        AiQuotaSnapshot first = Snapshot(AiQuotaProviderKind.GeminiWeb, remaining: 64.0);
        service.IngestSnapshot(first);

        _clock.Advance(TimeSpan.FromMinutes(8));
        var failure = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.GeminiWeb,
            DisplayName = "Gemini",
            FetchedAt = _clock.Now,
            Succeeded = false,
            ErrorMessage = "Gemini 网页登录已失效，请在浏览器中重新登录 gemini.google.com 后重新同步。",
        };

        AiQuotaIngestResult result = service.IngestSnapshot(failure);

        Assert.True(result.Applied);
        AiQuotaSnapshot effective = result.Snapshot;
        Assert.True(effective.IsStale);
        Assert.Equal(first.FetchedAt, effective.FetchedAt);
        Assert.Equal(64.0, Assert.Single(effective.Windows).RemainingPercent!.Value, 6);
        Assert.Contains("重新登录", effective.ErrorMessage!, StringComparison.Ordinal);

        // 失败不覆盖缓存，下次启动仍能回退到这份成功数据。
        AiQuotaSnapshot cached = Assert.IsType<AiQuotaSnapshot>(CreateCache().Load()?.Find(AiQuotaProviderKind.GeminiWeb));
        Assert.Equal(first.FetchedAt, cached.FetchedAt);
        Assert.False(cached.IsStale);
    }

    [Fact]
    public void Ingest_FailureWithoutHistory_StoresFailureWithNoWindows()
    {
        AiQuotaCapsuleService service = CreateService();

        AiQuotaIngestResult result = service.IngestSnapshot(new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.WorkBuddy,
            Succeeded = false,
            ErrorMessage = "WorkBuddy 额度接口返回 HTTP 500，请稍后重试。",
        });

        Assert.True(result.Applied);
        AiQuotaSnapshot effective = result.Snapshot;
        Assert.False(effective.Succeeded);
        Assert.Empty(effective.Windows);
        Assert.Equal("WorkBuddy", effective.DisplayName);
        Assert.Null(CreateCache().Load());
    }

    [Fact]
    public void Ingest_DisabledProvider_IsIgnored()
    {
        _settings.GeminiWebEnabled = false;
        AiQuotaCapsuleService service = CreateService();

        AiQuotaIngestResult result = service.IngestSnapshot(Snapshot(AiQuotaProviderKind.GeminiWeb, remaining: 50.0));

        Assert.False(result.Applied);
        Assert.Contains("「模型用量」中启用", result.Message!, StringComparison.Ordinal);
        Assert.Null(service.FindSnapshot(AiQuotaProviderKind.GeminiWeb));
        Assert.Empty(service.CurrentSnapshots);
        Assert.Null(CreateCache().Load());
    }

    [Fact]
    public void Ingest_UnregisteredProvider_IsIgnored()
    {
        var service = new AiQuotaCapsuleService(
            _settings,
            [_workBuddy],
            CreateCache(),
            _clock.Read);

        AiQuotaIngestResult result = service.IngestSnapshot(Snapshot(AiQuotaProviderKind.GeminiWeb, remaining: 50.0));

        Assert.False(result.Applied);
        Assert.Null(service.FindSnapshot(AiQuotaProviderKind.GeminiWeb));
    }

    [Fact]
    public void Ingest_UndefinedProvider_IsIgnored()
    {
        AiQuotaCapsuleService service = CreateService();

        AiQuotaIngestResult result = service.IngestSnapshot(new AiQuotaSnapshot
        {
            Provider = (AiQuotaProviderKind)99,
            Succeeded = true,
        });

        Assert.False(result.Applied);
    }

    [Fact]
    public void Ingest_AdvancesSyncRevisionEvenWhenFailed()
    {
        AiQuotaCapsuleService service = CreateService();
        long initial = service.GetSyncRevision(AiQuotaProviderKind.GeminiWeb);

        service.IngestSnapshot(Snapshot(AiQuotaProviderKind.GeminiWeb, remaining: 64.0));
        long afterSuccess = service.GetSyncRevision(AiQuotaProviderKind.GeminiWeb);
        Assert.True(afterSuccess > initial);

        // 失败同样算「这一轮有结果」：按钮据此恢复，不必等下一次成功。
        service.IngestSnapshot(new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.GeminiWeb,
            Succeeded = false,
            ErrorMessage = "Gemini 网页登录已失效。",
        });

        Assert.True(service.GetSyncRevision(AiQuotaProviderKind.GeminiWeb) > afterSuccess);
    }

    [Fact]
    public void Ingest_RaisesEventWithEffectiveSnapshot()
    {
        AiQuotaCapsuleService service = CreateService();
        var received = new List<AiQuotaSnapshot>();
        service.SnapshotIngested += (_, args) => received.Add(args.Snapshot);

        AiQuotaSnapshot incoming = Snapshot(AiQuotaProviderKind.GeminiWeb, remaining: 42.0);
        service.IngestSnapshot(incoming);

        AiQuotaSnapshot notified = Assert.Single(received);
        Assert.Same(incoming, notified);
    }

    [Fact]
    public void Ingest_HandlerThrows_DoesNotBlockIngestion()
    {
        AiQuotaCapsuleService service = CreateService();
        service.SnapshotIngested += (_, _) => throw new InvalidOperationException("界面刷新失败。");

        AiQuotaIngestResult result = service.IngestSnapshot(Snapshot(AiQuotaProviderKind.GeminiWeb, remaining: 42.0));

        Assert.True(result.Applied);
        Assert.NotNull(service.FindSnapshot(AiQuotaProviderKind.GeminiWeb));
    }

    [Fact]
    public void Ingest_DoesNotAdvanceRefreshSchedule()
    {
        AiQuotaCapsuleService service = CreateService();

        Assert.True(service.IsRefreshDue(_clock.Now));
        Assert.Null(service.NextRefreshAt);

        service.IngestSnapshot(Snapshot(AiQuotaProviderKind.GeminiWeb, remaining: 42.0));

        // 脚本同步是额外通道，不改错峰与退避的计时。
        Assert.Null(service.NextRefreshAt);
        Assert.Equal(0, service.ConsecutiveFailures);
        Assert.True(service.IsRefreshDue(_clock.Now));
    }

    [Fact]
    public void Ingest_DefaultFetchedAt_UsesServiceClock()
    {
        AiQuotaCapsuleService service = CreateService();
        var incoming = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.GeminiWeb,
            Windows = [new QuotaWindow { Label = "本周", RemainingPercent = 80.0 }],
        };

        AiQuotaIngestResult result = service.IngestSnapshot(incoming);

        Assert.Equal(_clock.Now, result.Snapshot.FetchedAt);
    }

    [Fact]
    public void Ingest_DisplayNameFilledFromProviderWhenMissing()
    {
        AiQuotaCapsuleService service = CreateService();
        var incoming = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.WorkBuddy,
            Windows = [new QuotaWindow { Label = "套餐基础积分", RemainingAmount = 900.0, Unit = "积分" }],
        };

        AiQuotaIngestResult result = service.IngestSnapshot(incoming);

        Assert.Equal("WorkBuddy", result.Snapshot.DisplayName);
    }

    [Fact]
    public async Task Ingest_ConcurrentSources_AllApplied()
    {
        AiQuotaCapsuleService service = CreateService();
        var snapshots = new List<AiQuotaSnapshot>();
        service.SnapshotIngested += (_, args) =>
        {
            lock (snapshots)
            {
                snapshots.Add(args.Snapshot);
            }
        };

        const int rounds = 10;
        var tasks = new List<Task>(rounds * 2);

        for (int index = 0; index < rounds; index++)
        {
            tasks.Add(Task.Run(() => service.IngestSnapshot(Snapshot(AiQuotaProviderKind.GeminiWeb, remaining: 50.0))));
            tasks.Add(Task.Run(() => service.IngestSnapshot(Snapshot(AiQuotaProviderKind.WorkBuddy, remaining: 70.0))));
        }

        await Task.WhenAll(tasks).WaitAsync(TestRuntime.Token);

        Assert.Equal(rounds * 2, snapshots.Count);
        Assert.Equal(2, service.CurrentSnapshots.Count);
        Assert.NotNull(CreateCache().Load()?.Find(AiQuotaProviderKind.GeminiWeb));
        Assert.NotNull(CreateCache().Load()?.Find(AiQuotaProviderKind.WorkBuddy));
    }

    /// <summary>构造一份成功的额度快照。</summary>
    /// <param name="kind">来源。</param>
    /// <param name="remaining">剩余百分比。</param>
    private AiQuotaSnapshot Snapshot(AiQuotaProviderKind kind, double remaining) => new()
    {
        Provider = kind,
        DisplayName = kind == AiQuotaProviderKind.GeminiWeb ? "Gemini" : "WorkBuddy",
        FetchedAt = _clock.Now,
        Windows = [new QuotaWindow { Label = "本周", RemainingPercent = remaining }],
    };

    private JsonFileCache<AiQuotaCacheState> CreateCache()
        => new(_cachePath, CapsulesJsonContext.Default.AiQuotaCacheState);

    private AiQuotaCapsuleService CreateService()
        => new(_settings, [_gemini, _workBuddy], CreateCache(), _clock.Read);
}
