using System.Diagnostics;
using System.Globalization;
using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;
using Pawland.Core.Diagnostics;
using Pawland.Core.Settings;

namespace Pawland.Core.AiQuota;

/// <summary>
/// 模型用量胶囊调度服务
/// </summary>
public sealed class AiQuotaCapsuleService
{
    public static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(60);

    public static readonly TimeSpan DefaultSourceTimeout = TimeSpan.FromSeconds(30);

    private const string LogScope = "quota/capsule";

    private readonly Lock _gate = new();
    private readonly Lock _cacheGate = new();
    private readonly AiQuotaSettings _settings;
    private readonly List<IAiQuotaProvider> _providers;
    private readonly JsonFileCache<AiQuotaCacheState> _cache;
    private readonly Func<DateTimeOffset> _clock;
    private readonly TimeSpan _sourceTimeout;
    private readonly Log? _log;
    private readonly AiQuotaSyncQueue _syncQueue;

    private readonly Dictionary<QuotaEntryKey, AiQuotaSnapshot> _snapshots = [];
    private readonly Dictionary<QuotaEntryKey, AiQuotaSnapshot> _lastSuccess = [];

    private readonly Dictionary<QuotaEntryKey, long> _syncRevisions = [];

    private readonly Dictionary<RefreshScope, PendingRefresh> _pending = [];
    private DateTimeOffset? _lastAttemptAt;
    private int _consecutiveFailures;

    public AiQuotaCapsuleService(
        AiQuotaSettings settings,
        IEnumerable<IAiQuotaProvider> providers,
        JsonFileCache<AiQuotaCacheState> cache,
        Func<DateTimeOffset>? clock = null,
        TimeSpan? sourceTimeout = null,
        Log? log = null)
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
        _log = log;
        _syncQueue = new AiQuotaSyncQueue(
            () => _settings.Enabled,
            () => _settings.ResolveOrderedEntries(enabledOnly: true),
            kind => FindProvider(kind)?.Transport,
            FindSnapshot,
            () => StaggeredInterval,
            _clock);
    }

    public AiQuotaSyncQueue SyncQueue => _syncQueue;

    public event EventHandler<AiQuotaSnapshotIngestedEventArgs>? SnapshotIngested;

    public IReadOnlyList<AiQuotaSnapshot> CurrentSnapshots
    {
        get
        {
            lock (_gate)
            {
                return BuildCurrentSnapshotList(SelectEnabledEntries());
            }
        }
    }

    public IReadOnlyList<AiQuotaSnapshot> IslandVisibleSnapshots
    {
        get
        {
            lock (_gate)
            {
                return BuildCurrentSnapshotList(_settings.ResolveIslandVisibleEntries());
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

    public DateTimeOffset? NextStaggeredAt => _syncQueue.NextRegularSlotAt;

    public bool IsEnabled(QuotaEntryKey key) => _settings.IsEntryEnabled(key);

    public bool IsEnabled(AiQuotaProviderKind kind) => _settings.IsProviderEnabled(kind);

    public bool IsAttached(QuotaEntryKey key) => _settings.IsEntryAttached(key);

    public bool IsAttached(AiQuotaProviderKind kind) => _settings.IsProviderAttached(kind);

    public string GetAccountLabel(QuotaEntryKey key) => _settings.GetAccountLabel(key);

    public string GetAccountLabel(AiQuotaProviderKind kind)
        => _settings.GetAccountLabel(QuotaEntryKey.Create(QuotaEntryKey.DefaultAccountId, kind));

    /// <summary>
    /// 按自定义展示顺序获取网页推送来源条目
    /// </summary>
    public IReadOnlyList<QuotaEntryKey> GetOrderedWebEntries(bool enabledOnly = false)
    {
        IReadOnlyList<QuotaEntryKey> ordered = _settings.ResolveOrderedEntries(enabledOnly);
        var entries = new List<QuotaEntryKey>(ordered.Count);

        foreach (QuotaEntryKey key in ordered)
        {
            if (key.Provider != AiQuotaProviderKind.OpenCodeGo)
            {
                entries.Add(key);
            }
        }

        return entries;
    }

    /// <summary>
    /// 查找条目所属的账号配置
    /// </summary>
    public QuotaAccountConfig? FindAccountForEntry(QuotaEntryKey key)
        => _settings.FindAccountForEntry(key);

    public bool UsesHttpPull(AiQuotaProviderKind kind)
        => FindProvider(kind)?.Transport == AiQuotaProviderTransport.HttpPull;

    /// <summary>
    /// 判断是否存在直连拉取条目
    /// </summary>
    public bool HasRefreshableEntries()
        => SelectRefreshableEntries().Count > 0;

    public long GetSyncRevision(QuotaEntryKey key)
    {
        QuotaEntryKey normalized = QuotaEntryKey.Create(key.AccountId, key.Provider);

        lock (_gate)
        {
            return _syncRevisions.GetValueOrDefault(normalized);
        }
    }

    public long GetSyncRevision(AiQuotaProviderKind kind)
        => GetSyncRevision(QuotaEntryKey.Create(QuotaEntryKey.DefaultAccountId, kind));

    public AiQuotaSnapshot? FindSnapshot(QuotaEntryKey key)
    {
        QuotaEntryKey normalized = QuotaEntryKey.Create(key.AccountId, key.Provider);

        lock (_gate)
        {
            return _snapshots.GetValueOrDefault(normalized);
        }
    }

    public AiQuotaSnapshot? FindSnapshot(AiQuotaProviderKind kind)
        => FindSnapshot(QuotaEntryKey.Create(QuotaEntryKey.DefaultAccountId, kind));

    public AiQuotaIngestResult IngestSnapshot(AiQuotaSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        QuotaEntryKey key = snapshot.EntryKey;
        if (!Enum.IsDefined(key.Provider)
            || !IsEnabled(key)
            || FindProvider(key.Provider) is not IAiQuotaProvider provider)
        {
            if (_log?.IsEnabled(LogLevel.Debug) == true)
            {
                _log.Write(
                    _clock(),
                    LogLevel.Debug,
                    LogScope,
                    $"忽略外部快照：{key.Provider}:{key.AccountId}（来源未启用或未注册）。");
            }

            return AiQuotaIngestResult.Ignored(snapshot, "该来源未在 Pawland 的「模型用量」中启用，本次同步未生效。");
        }

        DateTimeOffset now = _clock();
        var cacheCandidates = new List<AiQuotaSnapshot>(1);
        AiQuotaSnapshot effective;

        lock (_gate)
        {
            effective = MergeSnapshotCore(key, provider, snapshot, now, cacheCandidates);
        }

        if (_log?.IsEnabled(LogLevel.Debug) == true)
        {
            string outcome = snapshot.Succeeded
                ? "updated"
                : effective.IsStale
                    ? "kept-stale"
                    : "failed";
            _log.Write(
                now,
                LogLevel.Debug,
                LogScope,
                $"合并外部快照：{key.Provider}:{key.AccountId} outcome={outcome} stale={effective.IsStale} windows={effective.Windows.Count.ToString(CultureInfo.InvariantCulture)}。");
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

    public bool Forget(QuotaEntryKey key)
    {
        QuotaEntryKey normalized = QuotaEntryKey.Create(key.AccountId, key.Provider);

        lock (_cacheGate)
        {
            var state = new AiQuotaCacheState();
            bool removed;

            lock (_gate)
            {
                removed = _snapshots.Remove(normalized);
                removed |= _lastSuccess.Remove(normalized);

                if (!removed)
                {
                    return false;
                }

                // 缓存仅保留其他条目的上次成功快照，下次启动不再读取已移除条目的数据。
                state.SavedAt = _clock();
                state.Snapshots = CollectLastSuccess();
            }

            SaveCache(state);
        }

        _syncQueue.Forget(normalized);
        return true;
    }

    public bool Forget(AiQuotaProviderKind kind)
        => Forget(QuotaEntryKey.Create(QuotaEntryKey.DefaultAccountId, kind));

    /// <summary>
    /// 清除指定账号下的全部内存快照与离线缓存
    /// </summary>
    public bool ForgetAccount(string accountId)
        => ForgetAccountCore(accountId, family: null);

    /// <summary>
    /// 清除指定家族与账号下的全部内存快照与离线缓存
    /// </summary>
    public bool ForgetAccount(QuotaAccountFamily family, string accountId)
        => Enum.IsDefined(family) && ForgetAccountCore(accountId, family);

    /// <summary>
    /// 原子同步浏览器账号清单并清理已移除条目缓存
    /// </summary>
    public QuotaBridgeAccountsSyncSummary SyncBridgeAccounts(IReadOnlyList<QuotaAccountConfig> bridgeAccounts)
    {
        ArgumentNullException.ThrowIfNull(bridgeAccounts);

        IReadOnlyList<QuotaEntryKey> removed;
        int accountCount = 0;
        int entryCount = 0;

        lock (_cacheGate)
        {
            AiQuotaCacheState? updatedCache = null;

            lock (_gate)
            {
                removed = _settings.ReplaceBridgeAccounts(bridgeAccounts);

                foreach (QuotaAccountConfig account in _settings.GetAccounts())
                {
                    if (!AiQuotaSettings.IsBridgeFamily(account.Family))
                    {
                        continue;
                    }

                    accountCount++;
                    entryCount += account.Providers?.Count ?? 0;
                }

                bool cacheChanged = false;
                foreach (QuotaEntryKey key in removed)
                {
                    QuotaEntryKey normalized = QuotaEntryKey.Create(key.AccountId, key.Provider);
                    cacheChanged |= _snapshots.Remove(normalized);
                    cacheChanged |= _lastSuccess.Remove(normalized);
                }

                if (cacheChanged)
                {
                    updatedCache = new AiQuotaCacheState
                    {
                        SavedAt = _clock(),
                        Snapshots = CollectLastSuccess(),
                    };
                }
            }

            if (updatedCache is not null)
            {
                SaveCache(updatedCache);
            }
        }

        if (removed.Count > 0)
        {
            _syncQueue.ForgetEntries(removed);
        }

        return new QuotaBridgeAccountsSyncSummary(accountCount, entryCount, removed);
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
                if (cached is null)
                {
                    continue;
                }

                QuotaEntryKey key = cached.EntryKey;
                if (_snapshots.ContainsKey(key))
                {
                    continue;
                }

                AiQuotaSnapshot restored = CloneSnapshot(cached, isStale: false, errorMessage: null);
                _snapshots[key] = restored;
                _lastSuccess[key] = restored;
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
        => HasRefreshableEntries()
            && _syncQueue.HasPendingWork(AiQuotaProviderTransport.HttpPull, now, yieldToOtherTransport: false);

    /// <summary>
    /// 按统一更新队列出队并执行直连拉取来源任务
    /// </summary>
    public async Task<IReadOnlyList<AiQuotaSnapshot>> ProcessHttpPullQueueAsync(
        bool yieldToBridge,
        CancellationToken cancellationToken = default)
    {
        if (!HasRefreshableEntries())
        {
            return [];
        }

        QuotaSyncBatch batch = _syncQueue.DequeueBatch(
            AiQuotaProviderTransport.HttpPull,
            _clock(),
            yieldToOtherTransport: yieldToBridge);

        var targets = new List<QuotaEntryKey>((batch.Regular is null ? 0 : 1) + batch.Manual.Count);
        if (batch.Regular is QuotaSyncDispatchItem regular)
        {
            targets.Add(regular.Entry);
        }

        foreach (QuotaSyncDispatchItem manual in batch.Manual)
        {
            targets.Add(manual.Entry);
        }

        if (targets.Count == 0)
        {
            return [];
        }

        if (targets.Count == 1)
        {
            return await RefreshEntryAsync(targets[0], force: true, cancellationToken).ConfigureAwait(false);
        }

        var tasks = new Task<IReadOnlyList<AiQuotaSnapshot>>[targets.Count];
        for (int index = 0; index < targets.Count; index++)
        {
            tasks[index] = RefreshEntryAsync(targets[index], force: true, cancellationToken);
        }

        IReadOnlyList<AiQuotaSnapshot>[] results = await Task.WhenAll(tasks).ConfigureAwait(false);
        var combined = new List<AiQuotaSnapshot>(results.Length);
        foreach (IReadOnlyList<AiQuotaSnapshot> item in results)
        {
            combined.AddRange(item);
        }

        return combined;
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

    public Task<IReadOnlyList<AiQuotaSnapshot>> RefreshEntryAsync(
        QuotaEntryKey key,
        bool force = true,
        CancellationToken cancellationToken = default)
        => Enum.IsDefined(key.Provider)
            ? RequestRefreshAsync(
                new RefreshScope(RefreshScopeKind.Single, QuotaEntryKey.Create(key.AccountId, key.Provider)),
                force,
                respectDue: false,
                cancellationToken)
            : Task.FromResult<IReadOnlyList<AiQuotaSnapshot>>([]);

    public Task<IReadOnlyList<AiQuotaSnapshot>> RefreshProviderAsync(
        AiQuotaProviderKind kind,
        bool force = true,
        CancellationToken cancellationToken = default)
        => RefreshEntryAsync(
            QuotaEntryKey.Create(QuotaEntryKey.DefaultAccountId, kind),
            force,
            cancellationToken);

    private bool ForgetAccountCore(string accountId, QuotaAccountFamily? family)
    {
        if (string.IsNullOrWhiteSpace(accountId))
        {
            return false;
        }

        string normalized = QuotaEntryKey.NormalizeAccountId(accountId);

        HashSet<QuotaEntryKey>? targets = null;

        lock (_cacheGate)
        {
            var state = new AiQuotaCacheState();
            bool removed = false;

            lock (_gate)
            {
                targets = new HashSet<QuotaEntryKey>();

                foreach (QuotaEntryKey key in _snapshots.Keys)
                {
                    if (MatchesAccount(key, normalized, family))
                    {
                        targets.Add(key);
                    }
                }

                foreach (QuotaEntryKey key in _lastSuccess.Keys)
                {
                    if (MatchesAccount(key, normalized, family))
                    {
                        targets.Add(key);
                    }
                }

                foreach (QuotaEntryKey key in targets)
                {
                    removed |= _snapshots.Remove(key);
                    removed |= _lastSuccess.Remove(key);
                }

                if (!removed)
                {
                    return false;
                }

                state.SavedAt = _clock();
                state.Snapshots = CollectLastSuccess();
            }

            SaveCache(state);
        }

        if (targets is { Count: > 0 })
        {
            _syncQueue.ForgetEntries(targets);
        }

        return true;
    }

    private static bool MatchesAccount(QuotaEntryKey key, string normalizedAccountId, QuotaAccountFamily? family)
        => string.Equals(key.AccountId, normalizedAccountId, StringComparison.Ordinal)
            && (family is null || (Enum.IsDefined(key.Provider) && AiQuotaSettings.FamilyOf(key.Provider) == family.Value));

    private Task<IReadOnlyList<AiQuotaSnapshot>> RequestRefreshAsync(
        RefreshScope scope,
        bool force,
        bool respectDue,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            if (_log?.IsEnabled(LogLevel.Debug) == true)
            {
                _log.Write(
                    _clock(),
                    LogLevel.Debug,
                    LogScope,
                    $"刷新请求已取消：scope={FormatScope(scope)} force={force}。");
            }

            return Task.FromCanceled<IReadOnlyList<AiQuotaSnapshot>>(cancellationToken);
        }

        PendingRefresh? pending = null;
        IReadOnlyList<AiQuotaSnapshot>? cachedSnapshots = null;
        bool isStarter = false;
        int waiterCount = 0;

        lock (_gate)
        {
            if (respectDue && !force && HasAllEnabledSnapshotsCore() && !IsRefreshDueCore(_clock()))
            {
                cachedSnapshots = BuildCurrentSnapshotList(SelectEnabledEntries());
            }
            else if (_pending.TryGetValue(scope, out PendingRefresh? existing))
            {
                pending = existing;
                pending.WaiterCount++;
                waiterCount = pending.WaiterCount;
            }
            else
            {
                pending = new PendingRefresh(scope);
                _pending[scope] = pending;
                isStarter = true;
            }
        }

        if (cachedSnapshots is not null)
        {
            if (_log?.IsEnabled(LogLevel.Debug) == true)
            {
                _log.Write(
                    _clock(),
                    LogLevel.Debug,
                    LogScope,
                    $"刷新跳过（未到期）：scope={FormatScope(scope)}。");
            }

            return Task.FromResult(cachedSnapshots);
        }

        if (isStarter)
        {
            if (_log?.IsEnabled(LogLevel.Debug) == true)
            {
                _log.Write(
                    _clock(),
                    LogLevel.Debug,
                    LogScope,
                    $"触发刷新任务：scope={FormatScope(scope)} force={force}。");
            }

            // 结果统一经 pending 交给所有等待方，这里不必等待它完成。
            _ = CompleteRefreshAsync(pending!);
        }
        else if (_log?.IsEnabled(LogLevel.Debug) == true)
        {
            _log.Write(
                _clock(),
                LogLevel.Debug,
                LogScope,
                $"复用在途刷新任务：scope={FormatScope(scope)} waiters={waiterCount.ToString(CultureInfo.InvariantCulture)}。");
        }

        return AwaitPendingAsync(pending!, cancellationToken);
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

        // 先移除在途标记再完成，等待方被唤醒时看到的就是「本轮已结束」。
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
            if (_log?.IsEnabled(LogLevel.Debug) == true)
            {
                _log.Write(
                    _clock(),
                    LogLevel.Debug,
                    LogScope,
                    $"刷新任务已取消：scope={FormatScope(pending.Scope)}。");
            }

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

        List<RefreshEntry> targets = scope.Kind switch
        {
            RefreshScopeKind.Next => SelectNextEntryCore(),
            RefreshScopeKind.Single => [.. SelectRefreshableEntries().Where(entry => entry.Key == scope.Entry)],
            _ => SelectRefreshableEntries(),
        };

        if (targets.Count == 0)
        {
            if (trackBackoff)
            {
                lock (_gate)
                {
                    _lastAttemptAt = now;
                    _consecutiveFailures = 0;
                }
            }

            if (_log?.IsEnabled(LogLevel.Debug) == true)
            {
                _log.Write(
                    now,
                    LogLevel.Debug,
                    LogScope,
                    $"刷新跳过（无 HTTP 拉取目标）：scope={FormatScope(scope)}。");
            }

            return [];
        }

        if (_log?.IsEnabled(LogLevel.Debug) == true)
        {
            _log.Write(
                now,
                LogLevel.Debug,
                LogScope,
                $"开始本轮拉取：scope={FormatScope(scope)} targets=[{FormatTargets(targets)}]。");
        }

        var tasks = new Task<AiQuotaSnapshot>[targets.Count];
        for (int index = 0; index < targets.Count; index++)
        {
            RefreshEntry target = targets[index];
            var context = new AiQuotaFetchContext(_settings, _clock, target.Key.AccountId);
            tasks[index] = FetchProviderAsync(target.Key, target.Provider, context, cancellationToken);
        }

        AiQuotaSnapshot[] results = await Task.WhenAll(tasks).ConfigureAwait(false);
        return ApplyResults(targets, results, now, trackBackoff);
    }

    private async Task<AiQuotaSnapshot> FetchProviderAsync(
        QuotaEntryKey key,
        IAiQuotaProvider provider,
        AiQuotaFetchContext context,
        CancellationToken cancellationToken)
    {
        bool debugEnabled = _log?.IsEnabled(LogLevel.Debug) == true;
        long startedAt = debugEnabled ? Stopwatch.GetTimestamp() : 0;

        if (debugEnabled)
        {
            _log!.Write(
                context.Now,
                LogLevel.Debug,
                LogScope,
                $"单源拉取开始：{key.Provider}:{key.AccountId}。");
        }

        using CancellationTokenSource timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(_sourceTimeout);

        try
        {
            AiQuotaSnapshot snapshot = await provider.FetchAsync(context, timeoutSource.Token).ConfigureAwait(false);
            AiQuotaSnapshot result = snapshot ?? AiQuotaSnapshot.CreateFailure(
                provider.Kind,
                provider.DisplayName,
                context.Now,
                $"{provider.DisplayName} 未返回额度数据，请稍后重试。",
                key.AccountId);

            if (debugEnabled)
            {
                long elapsedMs = (long)Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;
                string reasonPart = !result.Succeeded && !string.IsNullOrWhiteSpace(result.ErrorMessage)
                    ? string.Concat(" reason=", LogRedactor.RedactSensitiveText(result.ErrorMessage, 120))
                    : string.Empty;
                _log!.Write(
                    _clock(),
                    LogLevel.Debug,
                    LogScope,
                    $"单源拉取完成：{key.Provider}:{key.AccountId} succeeded={result.Succeeded} windows={result.Windows.Count.ToString(CultureInfo.InvariantCulture)} 耗时 {elapsedMs} ms{reasonPart}。");
            }

            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (debugEnabled)
            {
                long elapsedMs = (long)Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;
                _log!.Write(
                    _clock(),
                    LogLevel.Debug,
                    LogScope,
                    $"单源拉取已取消：{key.Provider}:{key.AccountId} 耗时 {elapsedMs} ms。");
            }

            throw;
        }
        catch (OperationCanceledException)
        {
            if (debugEnabled)
            {
                long elapsedMs = (long)Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;
                _log!.Write(
                    _clock(),
                    LogLevel.Debug,
                    LogScope,
                    $"单源拉取超时：{key.Provider}:{key.AccountId} timeout={_sourceTimeout.TotalSeconds.ToString("F0", CultureInfo.InvariantCulture)}s 耗时 {elapsedMs} ms。");
            }

            return AiQuotaSnapshot.CreateFailure(
                provider.Kind,
                provider.DisplayName,
                context.Now,
                $"{provider.DisplayName} 采集超时（{_sourceTimeout.TotalSeconds:F0} 秒），请稍后重试。",
                key.AccountId);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (debugEnabled)
            {
                long elapsedMs = (long)Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;
                _log!.Write(
                    _clock(),
                    LogLevel.Debug,
                    LogScope,
                    $"单源拉取失败：{key.Provider}:{key.AccountId} exception={ex.GetType().Name} 耗时 {elapsedMs} ms。");
            }

            return AiQuotaSnapshot.CreateFailure(
                provider.Kind,
                provider.DisplayName,
                context.Now,
                BuildFailureMessage(provider, ex),
                key.AccountId);
        }
    }

    private List<AiQuotaSnapshot> ApplyResults(
        List<RefreshEntry> targets,
        AiQuotaSnapshot[] results,
        DateTimeOffset now,
        bool trackBackoff)
    {
        int succeeded = 0;
        var cacheCandidates = new List<AiQuotaSnapshot>(targets.Count);

        lock (_gate)
        {
            for (int index = 0; index < targets.Count; index++)
            {
                if (results[index].Succeeded)
                {
                    succeeded++;
                }

                MergeSnapshotCore(targets[index].Key, targets[index].Provider, results[index], now, cacheCandidates);
            }

            if (trackBackoff)
            {
                _lastAttemptAt = now;
                _consecutiveFailures = succeeded > 0 ? 0 : _consecutiveFailures + 1;
            }
        }

        TrySaveCache(cacheCandidates, now);

        // 无论成功或失败均统一记账，清除手动排队与等待租约并更新冷却时间戳。
        foreach (RefreshEntry target in targets)
        {
            _syncQueue.RecordSync(target.Key, now);
        }

        lock (_gate)
        {
            return BuildCurrentSnapshotList(targets.Select(entry => entry.Key));
        }
    }

    private AiQuotaSnapshot MergeSnapshotCore(
        QuotaEntryKey key,
        IAiQuotaProvider provider,
        AiQuotaSnapshot result,
        DateTimeOffset now,
        List<AiQuotaSnapshot> cacheCandidates)
    {
        // 无论成功还是失败，只要这一轮结果被应用就记一次版本：界面的「刷新中」状态据此收尾。
        _syncRevisions[key] = _syncRevisions.GetValueOrDefault(key) + 1;

        string configuredLabel = _settings.GetAccountLabel(key);

        if (result.Succeeded)
        {
            result.AccountId = key.AccountId;
            result.Provider = provider.Kind;
            if (string.IsNullOrWhiteSpace(result.DisplayName))
            {
                result.DisplayName = provider.DisplayName;
            }

            if (configuredLabel.Length > 0)
            {
                result.AccountLabel = configuredLabel;
            }

            if (result.FetchedAt == default)
            {
                result.FetchedAt = now;
            }

            result.IsStale = false;
            result.ErrorMessage = null;

            _snapshots[key] = result;
            _lastSuccess[key] = result;
            cacheCandidates.Add(result);
            return result;
        }

        string message = string.IsNullOrWhiteSpace(result.ErrorMessage)
            ? $"{provider.DisplayName} 采集失败，请稍后重试。"
            : result.ErrorMessage;

        if (_lastSuccess.TryGetValue(key, out AiQuotaSnapshot? previous))
        {
            // 保留上次成功快照与其原始 FetchedAt，只标注过期与本次失败原因。
            AiQuotaSnapshot stale = CloneSnapshot(previous, isStale: true, errorMessage: message);
            if (configuredLabel.Length > 0)
            {
                stale.AccountLabel = configuredLabel;
            }

            _snapshots[key] = stale;
            return stale;
        }

        result.AccountId = key.AccountId;
        result.Provider = provider.Kind;
        if (string.IsNullOrWhiteSpace(result.DisplayName))
        {
            result.DisplayName = provider.DisplayName;
        }

        if (configuredLabel.Length > 0)
        {
            result.AccountLabel = configuredLabel;
        }

        result.Windows = [];
        _snapshots[key] = result;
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
        var added = new HashSet<QuotaEntryKey>();

        foreach (QuotaEntryKey key in _settings.ResolveOrderedEntries(enabledOnly: false))
        {
            if (_lastSuccess.TryGetValue(key, out AiQuotaSnapshot? snapshot) && added.Add(key))
            {
                snapshots.Add(CloneSnapshot(snapshot, isStale: false, errorMessage: null));
            }
        }

        foreach (KeyValuePair<QuotaEntryKey, AiQuotaSnapshot> pair in _lastSuccess)
        {
            if (added.Add(pair.Key))
            {
                snapshots.Add(CloneSnapshot(pair.Value, isStale: false, errorMessage: null));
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

    private List<AiQuotaSnapshot> BuildCurrentSnapshotList(IEnumerable<QuotaEntryKey> keys)
    {
        var list = new List<AiQuotaSnapshot>();

        foreach (QuotaEntryKey key in keys)
        {
            if (_snapshots.TryGetValue(key, out AiQuotaSnapshot? snapshot))
            {
                list.Add(snapshot);
            }
        }

        return list;
    }

    private List<QuotaEntryKey> SelectEnabledEntries()
    {
        IReadOnlyList<QuotaEntryKey> ordered = _settings.ResolveOrderedEntries(enabledOnly: true);
        var entries = new List<QuotaEntryKey>(ordered.Count);

        foreach (QuotaEntryKey key in ordered)
        {
            if (FindProvider(key.Provider) is not null)
            {
                entries.Add(key);
            }
        }

        return entries;
    }

    private List<RefreshEntry> SelectRefreshableEntries()
    {
        IReadOnlyList<QuotaEntryKey> ordered = _settings.ResolveOrderedEntries(enabledOnly: true);
        var entries = new List<RefreshEntry>(ordered.Count);

        foreach (QuotaEntryKey key in ordered)
        {
            if (FindProvider(key.Provider) is IAiQuotaProvider provider
                && provider.Transport == AiQuotaProviderTransport.HttpPull)
            {
                entries.Add(new RefreshEntry(key, provider));
            }
        }

        return entries;
    }

    private List<RefreshEntry> SelectNextEntryCore()
    {
        if (!HasRefreshableEntries())
        {
            return [];
        }

        QuotaEntryKey? selected = _syncQueue.SelectNextForDirectCall(AiQuotaProviderTransport.HttpPull, _clock());
        if (selected is not QuotaEntryKey entry || FindProvider(entry.Provider) is not IAiQuotaProvider provider)
        {
            return [];
        }

        return [new RefreshEntry(entry, provider)];
    }

    private bool HasAllEnabledSnapshotsCore()
        => SelectRefreshableEntries().All(entry => _snapshots.ContainsKey(entry.Key));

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
        AccountId = source.AccountId,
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

    private static string FormatScope(RefreshScope scope) => scope.Kind switch
    {
        RefreshScopeKind.All => "All",
        RefreshScopeKind.Next => "Next",
        RefreshScopeKind.Single => string.Concat("Single(", scope.Entry.Provider, ":", scope.Entry.AccountId, ")"),
        _ => scope.Kind.ToString(),
    };

    private static string FormatTargets(List<RefreshEntry> targets)
        => string.Join(", ", targets.Select(static target => string.Concat(target.Key.Provider, ":", target.Key.AccountId)));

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

    private readonly record struct RefreshScope(RefreshScopeKind Kind, QuotaEntryKey Entry);

    private readonly record struct RefreshEntry(QuotaEntryKey Key, IAiQuotaProvider Provider);

    private sealed class PendingRefresh(RefreshScope scope)
    {
        public RefreshScope Scope { get; } = scope;

        public TaskCompletionSource<IReadOnlyList<AiQuotaSnapshot>> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public CancellationTokenSource Cancellation { get; } = new();

        public int WaiterCount { get; set; } = 1;
    }
}

/// <summary>
/// 外部快照摄入结论
/// </summary>
public readonly record struct AiQuotaIngestResult(bool Applied, AiQuotaSnapshot Snapshot, string? Message)
{
    internal static AiQuotaIngestResult Accepted(AiQuotaSnapshot snapshot) => new(true, snapshot, null);

    internal static AiQuotaIngestResult Ignored(AiQuotaSnapshot snapshot, string message) => new(false, snapshot, message);
}

/// <summary>
/// 外部快照摄入事件参数
/// </summary>
public sealed class AiQuotaSnapshotIngestedEventArgs : EventArgs
{
    public AiQuotaSnapshotIngestedEventArgs(AiQuotaSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        Snapshot = snapshot;
    }

    public AiQuotaSnapshot Snapshot { get; }
}

/// <summary>
/// 浏览器账号同步摘要
/// </summary>
public sealed record QuotaBridgeAccountsSyncSummary(
    int AccountCount,
    int EntryCount,
    IReadOnlyList<QuotaEntryKey> RemovedEntries);
