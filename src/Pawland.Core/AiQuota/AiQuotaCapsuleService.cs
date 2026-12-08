using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;
using Pawland.Core.Settings;

namespace Pawland.Core.AiQuota;

/// <summary>模型用量胶囊的调度服务：并发刷新已启用来源、隔离单源故障、成功快照落盘、失败回退上次成功快照。</summary>
public sealed class AiQuotaCapsuleService
{
    public static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(60);

    public static readonly TimeSpan DefaultSourceTimeout = TimeSpan.FromSeconds(30);

    private readonly Lock _gate = new();
    private readonly Lock _cacheGate = new();
    private readonly AiQuotaSettings _settings;
    private readonly List<IAiQuotaProvider> _providers;
    private readonly JsonFileCache<AiQuotaCacheState> _cache;
    private readonly Func<DateTimeOffset> _clock;
    private readonly TimeSpan _sourceTimeout;

    private readonly Dictionary<AiQuotaProviderKind, AiQuotaSnapshot> _snapshots = [];
    private readonly Dictionary<AiQuotaProviderKind, AiQuotaSnapshot> _lastSuccess = [];

    private readonly Dictionary<AiQuotaProviderKind, long> _syncRevisions = [];

    private readonly Dictionary<RefreshScope, PendingRefresh> _pending = [];
    private DateTimeOffset? _lastAttemptAt;
    private DateTimeOffset? _lastStaggeredAttemptAt;
    private int _consecutiveFailures;
    private int _staggeredCursor;

    public AiQuotaCapsuleService(
        AiQuotaSettings settings,
        IEnumerable<IAiQuotaProvider> providers,
        JsonFileCache<AiQuotaCacheState> cache,
        Func<DateTimeOffset>? clock = null,
        TimeSpan? sourceTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(providers);
        ArgumentNullException.ThrowIfNull(cache);

        TimeSpan timeout = sourceTimeout ?? DefaultSourceTimeout;
        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceTimeout), timeout, "单源超时必须大于 0。");
        }

        _settings = settings;
        _providers = Deduplicate(providers);
        _cache = cache;
        _clock = clock ?? (() => DateTimeOffset.Now);
        _sourceTimeout = timeout;
    }

    public event EventHandler<AiQuotaSnapshotIngestedEventArgs>? SnapshotIngested;

    public IReadOnlyList<AiQuotaSnapshot> CurrentSnapshots
    {
        get
        {
            lock (_gate)
            {
                return BuildCurrentSnapshotList(SelectEnabledProviders());
            }
        }
    }

    public AiQuotaAggregate CurrentAggregate => AiQuotaAggregate.Create(CurrentSnapshots);

    public TimeSpan RefreshInterval => TimeSpan.FromMinutes(Math.Clamp(
        _settings.RefreshIntervalMinutes,
        AiQuotaSettings.MinRefreshIntervalMinutes,
        AiQuotaSettings.MaxRefreshIntervalMinutes));

    public TimeSpan StaggeredInterval => TimeSpan.FromMinutes(Math.Clamp(
        _settings.StaggeredPollIntervalMinutes,
        AiQuotaSettings.MinStaggeredPollIntervalMinutes,
        AiQuotaSettings.MaxStaggeredPollIntervalMinutes));

    public int ConsecutiveFailures
    {
        get
        {
            lock (_gate)
            {
                return _consecutiveFailures;
            }
        }
    }

    public DateTimeOffset? NextRefreshAt
    {
        get
        {
            lock (_gate)
            {
                return ComputeNextCore();
            }
        }
    }

    public DateTimeOffset? NextStaggeredAt
    {
        get
        {
            lock (_gate)
            {
                return _lastStaggeredAttemptAt?.Add(StaggeredInterval);
            }
        }
    }

    public bool IsEnabled(AiQuotaProviderKind kind) => _settings.IsProviderEnabled(kind);

    public bool IsAttached(AiQuotaProviderKind kind) => _settings.IsProviderAttached(kind);

    public string GetAccountLabel(AiQuotaProviderKind kind)
        => AiQuotaSettingsText.IsGoogleProvider(kind)
            ? _settings.GetGoogleAccountLabel()
            : _settings.GetAccountLabel(kind);

    public bool UsesHttpPull(AiQuotaProviderKind kind)
        => FindProvider(kind)?.Transport == AiQuotaProviderTransport.HttpPull;

    public long GetSyncRevision(AiQuotaProviderKind kind)
    {
        lock (_gate)
        {
            return _syncRevisions.GetValueOrDefault(kind);
        }
    }

    public AiQuotaSnapshot? FindSnapshot(AiQuotaProviderKind kind)
    {
        lock (_gate)
        {
            return _snapshots.GetValueOrDefault(kind);
        }
    }

    public AiQuotaIngestResult IngestSnapshot(AiQuotaSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        AiQuotaProviderKind kind = snapshot.Provider;
        if (!Enum.IsDefined(kind) || !IsEnabled(kind) || FindProvider(kind) is not IAiQuotaProvider provider)
        {
            return AiQuotaIngestResult.Ignored(snapshot, "该来源未在 Pawland 的「模型用量」中启用，本次同步未生效。");
        }

        DateTimeOffset now = _clock();
        var cacheCandidates = new List<AiQuotaSnapshot>(1);
        AiQuotaSnapshot effective;

        lock (_gate)
        {
            effective = MergeSnapshotCore(provider, snapshot, now, cacheCandidates);
        }

        TrySaveCache(cacheCandidates, now);

        try
        {
            SnapshotIngested?.Invoke(this, new AiQuotaSnapshotIngestedEventArgs(effective));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 订阅方（界面刷新）异常不应导致桥接请求返回 500，快照已生效。
        }

        return AiQuotaIngestResult.Accepted(effective);
    }

    private IAiQuotaProvider? FindProvider(AiQuotaProviderKind kind)
        => _providers.Find(provider => provider.Kind == kind);

    public bool Forget(AiQuotaProviderKind kind)
    {
        lock (_cacheGate)
        {
            var state = new AiQuotaCacheState();
            bool removed;

            lock (_gate)
            {
                removed = _snapshots.Remove(kind);
                removed |= _lastSuccess.Remove(kind);

                if (!removed)
                {
                    return false;
                }

                // 缓存仅保留其他来源的上次成功快照，下次启动不再读取该已移除来源的数据。
                state.SavedAt = _clock();
                state.Snapshots = CollectLastSuccess();
            }

            SaveCache(state);
            return true;
        }
    }

    public void RestoreFromCache()
    {
        if (_cache.Load() is not AiQuotaCacheState state)
        {
            return;
        }

        lock (_gate)
        {
            foreach (AiQuotaSnapshot cached in state.Snapshots)
            {
                if (cached is null || _snapshots.ContainsKey(cached.Provider))
                {
                    continue;
                }

                AiQuotaSnapshot restored = CloneSnapshot(cached, isStale: true, errorMessage: null);
                _snapshots[cached.Provider] = restored;
                _lastSuccess[cached.Provider] = restored;
            }
        }
    }

    public bool IsRefreshDue(DateTimeOffset now)
    {
        lock (_gate)
        {
            return IsRefreshDueCore(now);
        }
    }

    public bool IsStaggeredDue(DateTimeOffset now)
    {
        lock (_gate)
        {
            return _lastStaggeredAttemptAt is not DateTimeOffset last || now - last >= StaggeredInterval;
        }
    }

    public Task<IReadOnlyList<AiQuotaSnapshot>> RefreshAsync(
        bool force = false,
        CancellationToken cancellationToken = default)
        => RequestRefreshAsync(
            new RefreshScope(RefreshScopeKind.All, default),
            force,
            respectDue: true,
            cancellationToken);

    public Task<IReadOnlyList<AiQuotaSnapshot>> RefreshNextAsync(CancellationToken cancellationToken = default)
        => RequestRefreshAsync(
            new RefreshScope(RefreshScopeKind.Next, default),
            force: true,
            respectDue: false,
            cancellationToken);

    public Task<IReadOnlyList<AiQuotaSnapshot>> RefreshProviderAsync(
        AiQuotaProviderKind kind,
        bool force = true,
        CancellationToken cancellationToken = default)
        => Enum.IsDefined(kind)
            ? RequestRefreshAsync(
                new RefreshScope(RefreshScopeKind.Single, kind),
                force,
                respectDue: false,
                cancellationToken)
            : Task.FromResult<IReadOnlyList<AiQuotaSnapshot>>([]);

    private Task<IReadOnlyList<AiQuotaSnapshot>> RequestRefreshAsync(
        RefreshScope scope,
        bool force,
        bool respectDue,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<IReadOnlyList<AiQuotaSnapshot>>(cancellationToken);
        }

        PendingRefresh pending;
        bool isStarter = false;

        lock (_gate)
        {
            if (respectDue && !force && HasAllEnabledSnapshotsCore() && !IsRefreshDueCore(_clock()))
            {
                return Task.FromResult<IReadOnlyList<AiQuotaSnapshot>>(BuildCurrentSnapshotList(SelectEnabledProviders()));
            }

            if (_pending.TryGetValue(scope, out PendingRefresh? existing))
            {
                pending = existing;
                pending.WaiterCount++;
            }
            else
            {
                pending = new PendingRefresh(scope);
                _pending[scope] = pending;
                isStarter = true;
            }
        }

        if (isStarter)
        {
            // 结果统一经 pending 交给所有等待方，这里不必等待它完成。
            _ = CompleteRefreshAsync(pending);
        }

        return AwaitPendingAsync(pending, cancellationToken);
    }

    private async Task<IReadOnlyList<AiQuotaSnapshot>> AwaitPendingAsync(
        PendingRefresh pending,
        CancellationToken cancellationToken)
    {
        try
        {
            return cancellationToken.CanBeCanceled
                ? await pending.Completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false)
                : await pending.Completion.Task.ConfigureAwait(false);
        }
        finally
        {
            bool shouldCancel = false;
            lock (_gate)
            {
                pending.WaiterCount--;
                if (pending.WaiterCount == 0
                    && _pending.TryGetValue(pending.Scope, out PendingRefresh? current)
                    && ReferenceEquals(current, pending))
                {
                    _pending.Remove(pending.Scope);
                    shouldCancel = true;
                }
            }

            if (shouldCancel)
            {
                try
                {
                    await pending.Cancellation.CancelAsync().ConfigureAwait(false);
                }
                catch (ObjectDisposedException)
                {
                    // 底层请求恰好已完成并释放了取消源，忽略即可。
                }
            }
        }
    }

    private async Task CompleteRefreshAsync(PendingRefresh pending)
    {
        IReadOnlyList<AiQuotaSnapshot>? snapshots = null;
        Exception? failure = null;
        bool canceled = false;

        try
        {
            snapshots = await RefreshCoreAsync(pending.Scope, pending.Cancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            canceled = true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            failure = ex;
        }

        // 先摘掉在途标记再完成，等待方被唤醒时看到的就是「本轮已结束」。
        lock (_gate)
        {
            if (_pending.TryGetValue(pending.Scope, out PendingRefresh? current)
                && ReferenceEquals(current, pending))
            {
                _pending.Remove(pending.Scope);
            }
        }

        if (canceled)
        {
            pending.Completion.TrySetCanceled(pending.Cancellation.Token);
        }
        else if (failure is not null)
        {
            pending.Completion.TrySetException(failure);
        }
        else
        {
            pending.Completion.TrySetResult(snapshots ?? []);
        }

        pending.Cancellation.Dispose();
    }

    private async Task<IReadOnlyList<AiQuotaSnapshot>> RefreshCoreAsync(
        RefreshScope scope,
        CancellationToken cancellationToken)
    {
        DateTimeOffset now = _clock();
        bool trackBackoff = scope.Kind == RefreshScopeKind.All;

        List<IAiQuotaProvider> enabled = scope.Kind switch
        {
            RefreshScopeKind.Next => SelectNextProviderCore(),
            RefreshScopeKind.Single => [.. SelectRefreshableProviders().Where(provider => provider.Kind == scope.Provider)],
            _ => SelectRefreshableProviders(),
        };

        if (enabled.Count == 0)
        {
            if (trackBackoff)
            {
                lock (_gate)
                {
                    _lastAttemptAt = now;
                    _consecutiveFailures = 0;
                }
            }

            return [];
        }

        if (scope.Kind == RefreshScopeKind.Next)
        {
            lock (_gate)
            {
                _lastStaggeredAttemptAt = now;
            }
        }

        var context = new AiQuotaFetchContext(_settings, _clock);
        var tasks = new Task<AiQuotaSnapshot>[enabled.Count];
        for (int index = 0; index < enabled.Count; index++)
        {
            tasks[index] = FetchProviderAsync(enabled[index], context, cancellationToken);
        }

        AiQuotaSnapshot[] results = await Task.WhenAll(tasks).ConfigureAwait(false);
        return ApplyResults(enabled, results, now, trackBackoff);
    }

    private async Task<AiQuotaSnapshot> FetchProviderAsync(
        IAiQuotaProvider provider,
        AiQuotaFetchContext context,
        CancellationToken cancellationToken)
    {
        using CancellationTokenSource timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(_sourceTimeout);

        try
        {
            AiQuotaSnapshot snapshot = await provider.FetchAsync(context, timeoutSource.Token).ConfigureAwait(false);
            return snapshot ?? AiQuotaSnapshot.CreateFailure(
                provider.Kind,
                provider.DisplayName,
                context.Now,
                $"{provider.DisplayName} 未返回额度数据，请稍后重试。");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return AiQuotaSnapshot.CreateFailure(
                provider.Kind,
                provider.DisplayName,
                context.Now,
                $"{provider.DisplayName} 采集超时（{_sourceTimeout.TotalSeconds:F0} 秒），请稍后重试。");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return AiQuotaSnapshot.CreateFailure(
                provider.Kind,
                provider.DisplayName,
                context.Now,
                BuildFailureMessage(provider, ex));
        }
    }

    private List<AiQuotaSnapshot> ApplyResults(
        List<IAiQuotaProvider> enabled,
        AiQuotaSnapshot[] results,
        DateTimeOffset now,
        bool trackBackoff)
    {
        int succeeded = 0;
        var cacheCandidates = new List<AiQuotaSnapshot>(enabled.Count);

        lock (_gate)
        {
            for (int index = 0; index < enabled.Count; index++)
            {
                if (results[index].Succeeded)
                {
                    succeeded++;
                }

                MergeSnapshotCore(enabled[index], results[index], now, cacheCandidates);
            }

            if (trackBackoff)
            {
                _lastAttemptAt = now;
                _consecutiveFailures = succeeded > 0 ? 0 : _consecutiveFailures + 1;
            }
        }

        TrySaveCache(cacheCandidates, now);

        lock (_gate)
        {
            return BuildCurrentSnapshotList(enabled);
        }
    }

    private AiQuotaSnapshot MergeSnapshotCore(
        IAiQuotaProvider provider,
        AiQuotaSnapshot result,
        DateTimeOffset now,
        List<AiQuotaSnapshot> cacheCandidates)
    {
        // 无论成功还是失败，只要这一轮结果被应用就记一次版本：界面的「刷新中」状态据此收尾。
        _syncRevisions[provider.Kind] = _syncRevisions.GetValueOrDefault(provider.Kind) + 1;

        if (result.Succeeded)
        {
            result.Provider = provider.Kind;
            if (string.IsNullOrWhiteSpace(result.DisplayName))
            {
                result.DisplayName = provider.DisplayName;
            }

            if (result.FetchedAt == default)
            {
                result.FetchedAt = now;
            }

            result.IsStale = false;
            result.ErrorMessage = null;

            _snapshots[result.Provider] = result;
            _lastSuccess[result.Provider] = result;
            cacheCandidates.Add(result);
            return result;
        }

        string message = string.IsNullOrWhiteSpace(result.ErrorMessage)
            ? $"{provider.DisplayName} 采集失败，请稍后重试。"
            : result.ErrorMessage;

        if (_lastSuccess.TryGetValue(provider.Kind, out AiQuotaSnapshot? previous))
        {
            // 保留上次成功快照与其原始 FetchedAt，只标注过期与本次失败原因。
            AiQuotaSnapshot stale = CloneSnapshot(previous, isStale: true, errorMessage: message);
            _snapshots[provider.Kind] = stale;
            return stale;
        }

        result.Provider = provider.Kind;
        if (string.IsNullOrWhiteSpace(result.DisplayName))
        {
            result.DisplayName = provider.DisplayName;
        }

        result.Windows = [];
        _snapshots[provider.Kind] = result;
        return result;
    }

    private void TrySaveCache(List<AiQuotaSnapshot> fresh, DateTimeOffset now)
    {
        if (fresh.Count == 0)
        {
            return;
        }

        // All / Next / Single 可以并发落盘：取快照与写文件必须串行，
        // 否则较早组装的状态可能晚于较新的状态写回，缓存反而倒退。
        lock (_cacheGate)
        {
            var state = new AiQuotaCacheState { SavedAt = now };

            lock (_gate)
            {
                state.Snapshots = CollectLastSuccess();
            }

            SaveCache(state);
        }
    }

    private List<AiQuotaSnapshot> CollectLastSuccess()
    {
        var snapshots = new List<AiQuotaSnapshot>(_lastSuccess.Count);

        foreach (IAiQuotaProvider provider in _providers)
        {
            if (_lastSuccess.TryGetValue(provider.Kind, out AiQuotaSnapshot? snapshot))
            {
                snapshots.Add(CloneSnapshot(snapshot, isStale: false, errorMessage: null));
            }
        }

        return snapshots;
    }

    private void SaveCache(AiQuotaCacheState state)
    {
        try
        {
            _cache.Save(state);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 缓存写入失败时继续运行，下次刷新仍会尝试。
        }
    }

    private List<AiQuotaSnapshot> BuildCurrentSnapshotList(List<IAiQuotaProvider> providers)
    {
        var list = new List<AiQuotaSnapshot>(providers.Count);

        foreach (IAiQuotaProvider provider in providers)
        {
            if (_snapshots.TryGetValue(provider.Kind, out AiQuotaSnapshot? snapshot))
            {
                list.Add(snapshot);
            }
        }

        return list;
    }

    private List<IAiQuotaProvider> SelectEnabledProviders()
        => _providers.Where(provider => IsEnabled(provider.Kind)).ToList();

    private List<IAiQuotaProvider> SelectRefreshableProviders()
        => _providers.Where(IsSelectable).ToList();

    private bool IsSelectable(IAiQuotaProvider provider)
        => IsEnabled(provider.Kind) && provider.Transport == AiQuotaProviderTransport.HttpPull;

    private List<IAiQuotaProvider> SelectNextProviderCore()
    {
        lock (_gate)
        {
            List<IAiQuotaProvider> enabled = SelectRefreshableProviders();
            if (enabled.Count == 0)
            {
                return [];
            }

            int index = _staggeredCursor % enabled.Count;
            _staggeredCursor = (index + 1) % enabled.Count;
            return [enabled[index]];
        }
    }

    private bool HasAllEnabledSnapshotsCore()
        => _providers.All(provider => !IsSelectable(provider) || _snapshots.ContainsKey(provider.Kind));

    private bool IsRefreshDueCore(DateTimeOffset now)
    {
        if (_lastAttemptAt is null)
        {
            return true;
        }

        DateTimeOffset? next = ComputeNextCore();
        return next is null || now >= next;
    }

    private DateTimeOffset? ComputeNextCore()
        => _lastAttemptAt is DateTimeOffset last
            ? BackoffCalculator.ComputeNextAttempt(last, RefreshInterval, _consecutiveFailures, MaxBackoff)
            : null;

    private static AiQuotaSnapshot CloneSnapshot(AiQuotaSnapshot source, bool isStale, string? errorMessage) => new()
    {
        Provider = source.Provider,
        DisplayName = source.DisplayName,
        PlanName = source.PlanName,
        AccountLabel = source.AccountLabel,
        FetchedAt = source.FetchedAt,
        Windows = source.Windows,
        Succeeded = source.Succeeded,
        IsStale = isStale,
        ErrorMessage = errorMessage,
    };

    private static string BuildFailureMessage(IAiQuotaProvider provider, Exception exception) => exception switch
    {
        TimeoutException => $"{provider.DisplayName} 采集超时，请稍后重试。",
        HttpRequestException => $"{provider.DisplayName} 网络请求失败，请检查网络后重试。",
        _ => $"{provider.DisplayName} 采集失败，请稍后重试。",
    };

    private static List<IAiQuotaProvider> Deduplicate(IEnumerable<IAiQuotaProvider> providers)
    {
        var seen = new HashSet<AiQuotaProviderKind>();
        return [.. providers.Where(provider => provider is not null && seen.Add(provider.Kind))];
    }

    private enum RefreshScopeKind
    {
        All = 0,
        Next = 1,
        Single = 2,
    }

    private readonly record struct RefreshScope(RefreshScopeKind Kind, AiQuotaProviderKind Provider);

    private sealed class PendingRefresh(RefreshScope scope)
    {
        public RefreshScope Scope { get; } = scope;

        public TaskCompletionSource<IReadOnlyList<AiQuotaSnapshot>> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public CancellationTokenSource Cancellation { get; } = new();

        public int WaiterCount { get; set; } = 1;
    }
}

/// <summary>一次外部快照摄入的结论：是否生效，以及生效后的快照。</summary>
public readonly record struct AiQuotaIngestResult(bool Applied, AiQuotaSnapshot Snapshot, string? Message)
{
    internal static AiQuotaIngestResult Accepted(AiQuotaSnapshot snapshot) => new(true, snapshot, null);

    internal static AiQuotaIngestResult Ignored(AiQuotaSnapshot snapshot, string message) => new(false, snapshot, message);
}

/// <summary>外部通道送入快照并生效后的事件参数，供宿主即时重绘界面。</summary>
public sealed class AiQuotaSnapshotIngestedEventArgs : EventArgs
{
    public AiQuotaSnapshotIngestedEventArgs(AiQuotaSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        Snapshot = snapshot;
    }

    public AiQuotaSnapshot Snapshot { get; }
}
