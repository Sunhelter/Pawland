using System.Diagnostics.CodeAnalysis;
using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;
using Pawland.Core.Settings;

namespace Pawland.Core.AiQuota;

/// <summary>
/// 统一更新队列单条派发项
/// </summary>
public readonly record struct QuotaSyncDispatchItem(
    QuotaEntryKey Entry,
    DateTimeOffset? LastSyncAt,
    bool Manual);

/// <summary>
/// 统一更新队列单次出队结果
/// </summary>
public readonly record struct QuotaSyncBatch(
    QuotaSyncDispatchItem? Regular,
    IReadOnlyList<QuotaSyncDispatchItem> Manual,
    int EnabledCount,
    int DueCount,
    bool RegularAllowed,
    TimeSpan RemainingCooldown,
    bool YieldedToOtherTransport);

/// <summary>
/// 模型用量统一更新队列（浏览器源与 API Key 共用同一套冷却、轮转与手动排队规则）
/// </summary>
[SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "模型用量统一调度队列类型名按领域术语固定。")]
public sealed class AiQuotaSyncQueue
{
    public static readonly TimeSpan ManualDispatchLease = TimeSpan.FromMinutes(3);

    private readonly Lock _gate = new();
    private readonly Func<bool> _isModuleEnabled;
    private readonly Func<IReadOnlyList<QuotaEntryKey>> _getOrderedEnabledEntries;
    private readonly Func<AiQuotaProviderKind, AiQuotaProviderTransport?> _resolveTransport;
    private readonly Func<QuotaEntryKey, AiQuotaSnapshot?> _findSnapshot;
    private readonly Func<TimeSpan> _getUpdateInterval;
    private readonly Func<DateTimeOffset> _clock;

    // 最近一次有效回传或直连拉取完成时刻（含失败），防止鉴权失效来源高频重试。
    private readonly Dictionary<QuotaEntryKey, DateTimeOffset> _syncStamps = [];

    // 手动「立即刷新」待派发条目与入队时刻；派发或完成后清除。
    private readonly Dictionary<QuotaEntryKey, DateTimeOffset> _manualQueue = [];

    // 已派发但尚未回传的手动任务时刻，仅用于界面展示等待态。
    private readonly Dictionary<QuotaEntryKey, DateTimeOffset> _manualDispatchedAt = [];

    // 队列轮转位：排序键取「上次同步」与「上次派发」的较晚者，派发即让位防队头阻塞。
    private readonly Dictionary<QuotaEntryKey, DateTimeOffset> _lastDispatchedAt = [];

    // 全局最近一次常规任务派发时刻：全部来源合计每个更新周期最多派发 1 条常规任务。
    private DateTimeOffset? _lastRegularDispatchedAt;

    public AiQuotaSyncQueue(
        Func<bool> isModuleEnabled,
        Func<IReadOnlyList<QuotaEntryKey>> getOrderedEnabledEntries,
        Func<AiQuotaProviderKind, AiQuotaProviderTransport?> resolveTransport,
        Func<QuotaEntryKey, AiQuotaSnapshot?> findSnapshot,
        Func<TimeSpan> getUpdateInterval,
        Func<DateTimeOffset> clock)
    {
        ArgumentNullException.ThrowIfNull(isModuleEnabled);
        ArgumentNullException.ThrowIfNull(getOrderedEnabledEntries);
        ArgumentNullException.ThrowIfNull(resolveTransport);
        ArgumentNullException.ThrowIfNull(findSnapshot);
        ArgumentNullException.ThrowIfNull(getUpdateInterval);
        ArgumentNullException.ThrowIfNull(clock);

        _isModuleEnabled = isModuleEnabled;
        _getOrderedEnabledEntries = getOrderedEnabledEntries;
        _resolveTransport = resolveTransport;
        _findSnapshot = findSnapshot;
        _getUpdateInterval = getUpdateInterval;
        _clock = clock;
    }

    public DateTimeOffset? NextRegularSlotAt
    {
        get
        {
            TimeSpan interval = NormalizeInterval(_getUpdateInterval());

            lock (_gate)
            {
                return _lastRegularDispatchedAt?.Add(interval);
            }
        }
    }

    public DateTimeOffset? ResolveLastSyncAt(QuotaEntryKey entry)
    {
        QuotaEntryKey normalized = Normalize(entry);

        lock (_gate)
        {
            return ResolveLastSyncAtCore(normalized);
        }
    }

    public int EnqueueManual(QuotaEntryKey entry)
    {
        if (!Enum.IsDefined(entry.Provider))
        {
            return 0;
        }

        QuotaEntryKey normalized = Normalize(entry);
        DateTimeOffset now = _clock();

        lock (_gate)
        {
            _manualQueue[normalized] = now;
            return _manualQueue.Count;
        }
    }

    public (int AddedCount, int QueueCount) EnqueueManualAccount(
        string accountId,
        AiQuotaProviderTransport? transport = null)
    {
        if (string.IsNullOrWhiteSpace(accountId))
        {
            lock (_gate)
            {
                return (0, _manualQueue.Count);
            }
        }

        string normalizedAccount = QuotaEntryKey.NormalizeAccountId(accountId);
        IReadOnlyList<QuotaEntryKey> enabled = _getOrderedEnabledEntries();
        DateTimeOffset now = _clock();
        int added = 0;

        lock (_gate)
        {
            foreach (QuotaEntryKey entry in enabled)
            {
                if (!string.Equals(entry.AccountId, normalizedAccount, StringComparison.Ordinal))
                {
                    continue;
                }

                if (transport is AiQuotaProviderTransport filter && _resolveTransport(entry.Provider) != filter)
                {
                    continue;
                }

                _manualQueue[Normalize(entry)] = now;
                added++;
            }

            return (added, _manualQueue.Count);
        }
    }

    public (int AddedCount, int QueueCount) EnqueueManualAll()
        => EnqueueManualMatching(transport: null);

    public (int AddedCount, int QueueCount) EnqueueManualForTransport(AiQuotaProviderTransport transport)
        => EnqueueManualMatching(transport);

    public (int ClearedQueued, int ClearedDispatched) ClearManualQueue(AiQuotaProviderTransport? transport = null)
    {
        lock (_gate)
        {
            if (transport is null)
            {
                int queued = _manualQueue.Count;
                int dispatched = _manualDispatchedAt.Count;
                _manualQueue.Clear();
                _manualDispatchedAt.Clear();
                return (queued, dispatched);
            }

            int clearedQueued = RemoveMatching(_manualQueue, transport.Value);
            int clearedDispatched = RemoveMatching(_manualDispatchedAt, transport.Value);
            return (clearedQueued, clearedDispatched);
        }
    }

    public bool IsRefreshQueued(QuotaEntryKey entry)
    {
        if (!Enum.IsDefined(entry.Provider))
        {
            return false;
        }

        QuotaEntryKey normalized = Normalize(entry);
        DateTimeOffset now = _clock();

        lock (_gate)
        {
            if (_manualQueue.ContainsKey(normalized))
            {
                return true;
            }

            if (!_manualDispatchedAt.TryGetValue(normalized, out DateTimeOffset dispatchedAt))
            {
                return false;
            }

            if (now >= dispatchedAt && now - dispatchedAt <= ManualDispatchLease)
            {
                return true;
            }

            _manualDispatchedAt.Remove(normalized);
            return false;
        }
    }

    public bool IsRefreshAwaitingDispatch(QuotaEntryKey entry)
    {
        if (!Enum.IsDefined(entry.Provider))
        {
            return false;
        }

        QuotaEntryKey normalized = Normalize(entry);

        lock (_gate)
        {
            return _manualQueue.ContainsKey(normalized);
        }
    }

    public bool IsManualPending(QuotaEntryKey entry, DateTimeOffset now)
    {
        if (!Enum.IsDefined(entry.Provider))
        {
            return false;
        }

        QuotaEntryKey normalized = Normalize(entry);

        lock (_gate)
        {
            if (_manualQueue.ContainsKey(normalized))
            {
                return true;
            }

            return _manualDispatchedAt.TryGetValue(normalized, out DateTimeOffset dispatchedAt)
                && now >= dispatchedAt
                && now - dispatchedAt <= ManualDispatchLease;
        }
    }

    public void RecordSync(QuotaEntryKey entry, DateTimeOffset now)
    {
        if (!Enum.IsDefined(entry.Provider))
        {
            return;
        }

        QuotaEntryKey normalized = Normalize(entry);

        lock (_gate)
        {
            _syncStamps[normalized] = now;
            _manualQueue.Remove(normalized);
            _manualDispatchedAt.Remove(normalized);
        }
    }

    public void Forget(QuotaEntryKey entry)
    {
        QuotaEntryKey normalized = Normalize(entry);

        lock (_gate)
        {
            _syncStamps.Remove(normalized);
            _manualQueue.Remove(normalized);
            _manualDispatchedAt.Remove(normalized);
            _lastDispatchedAt.Remove(normalized);
        }
    }

    public void ForgetEntries(IEnumerable<QuotaEntryKey> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        lock (_gate)
        {
            foreach (QuotaEntryKey entry in entries)
            {
                QuotaEntryKey normalized = Normalize(entry);
                _syncStamps.Remove(normalized);
                _manualQueue.Remove(normalized);
                _manualDispatchedAt.Remove(normalized);
                _lastDispatchedAt.Remove(normalized);
            }
        }
    }

    /// <summary>
    /// 只读判断指定执行方式当前是否存在待处理的手动或常规任务
    /// </summary>
    public bool HasPendingWork(
        AiQuotaProviderTransport transport,
        DateTimeOffset now,
        bool yieldToOtherTransport)
    {
        if (!_isModuleEnabled())
        {
            return false;
        }

        IReadOnlyList<QuotaEntryKey> enabledEntries = _getOrderedEnabledEntries();
        if (enabledEntries.Count == 0)
        {
            return false;
        }

        TimeSpan interval = NormalizeInterval(_getUpdateInterval());

        lock (_gate)
        {
            if (HasQueuedManualForTransportCore(enabledEntries, transport))
            {
                return true;
            }

            if (ComputeRemainingCooldownCore(now, interval) > TimeSpan.Zero)
            {
                return false;
            }

            Candidate? bestOverall = null;
            Candidate? bestForTransport = null;

            foreach (QuotaEntryKey raw in enabledEntries)
            {
                QuotaEntryKey entry = Normalize(raw);
                AiQuotaProviderTransport? entryTransport = _resolveTransport(entry.Provider);
                if (entryTransport is null)
                {
                    continue;
                }

                DateTimeOffset? lastSyncAt = ResolveLastSyncAtCore(entry);
                if (IsInCooldown(lastSyncAt, now, interval))
                {
                    continue;
                }

                var candidate = new Candidate(
                    entry,
                    entryTransport.Value,
                    lastSyncAt,
                    QueueRankCore(entry, lastSyncAt),
                    _lastDispatchedAt.ContainsKey(entry));

                if (IsBetterCandidate(candidate, bestOverall))
                {
                    bestOverall = candidate;
                }

                if (candidate.Transport == transport && IsBetterCandidate(candidate, bestForTransport))
                {
                    bestForTransport = candidate;
                }
            }

            if (bestForTransport is not Candidate selected)
            {
                return false;
            }

            return !yieldToOtherTransport || bestOverall is Candidate overall && overall.Entry == selected.Entry;
        }
    }

    /// <summary>
    /// 为指定执行方式原子出队至多 1 条常规任务与全部已入队手动任务
    /// </summary>
    public QuotaSyncBatch DequeueBatch(
        AiQuotaProviderTransport transport,
        DateTimeOffset now,
        bool yieldToOtherTransport)
    {
        if (!_isModuleEnabled())
        {
            return new QuotaSyncBatch(null, [], 0, 0, RegularAllowed: false, TimeSpan.Zero, YieldedToOtherTransport: false);
        }

        IReadOnlyList<QuotaEntryKey> enabledEntries = _getOrderedEnabledEntries();
        TimeSpan interval = NormalizeInterval(_getUpdateInterval());

        lock (_gate)
        {
            TimeSpan remainingCooldown = ComputeRemainingCooldownCore(now, interval);
            bool regularAllowed = remainingCooldown == TimeSpan.Zero;

            int enabledCount = 0;
            int dueCount = 0;
            Candidate? bestOverall = null;
            Candidate? bestForTransport = null;
            var enabledSet = new HashSet<QuotaEntryKey>(enabledEntries.Count);
            var orderLookup = new Dictionary<QuotaEntryKey, int>(enabledEntries.Count);

            for (int index = 0; index < enabledEntries.Count; index++)
            {
                QuotaEntryKey entry = Normalize(enabledEntries[index]);
                enabledSet.Add(entry);
                orderLookup.TryAdd(entry, index);

                AiQuotaProviderTransport? entryTransport = _resolveTransport(entry.Provider);
                if (entryTransport is null)
                {
                    continue;
                }

                if (entryTransport.Value == transport)
                {
                    enabledCount++;
                }

                DateTimeOffset? lastSyncAt = ResolveLastSyncAtCore(entry);
                if (IsInCooldown(lastSyncAt, now, interval))
                {
                    continue;
                }

                if (entryTransport.Value == transport)
                {
                    dueCount++;
                }

                if (!regularAllowed)
                {
                    continue;
                }

                var candidate = new Candidate(
                    entry,
                    entryTransport.Value,
                    lastSyncAt,
                    QueueRankCore(entry, lastSyncAt),
                    _lastDispatchedAt.ContainsKey(entry));

                if (IsBetterCandidate(candidate, bestOverall))
                {
                    bestOverall = candidate;
                }

                if (candidate.Transport == transport && IsBetterCandidate(candidate, bestForTransport))
                {
                    bestForTransport = candidate;
                }
            }

            QuotaSyncDispatchItem? regular = null;
            bool yielded = false;

            if (regularAllowed && bestForTransport is Candidate selected)
            {
                if (!yieldToOtherTransport || (bestOverall is Candidate overall && overall.Entry == selected.Entry))
                {
                    // 派发即记账：无论执行端是否回传，都不影响下一轮轮转与下次全局门控计算。
                    _lastRegularDispatchedAt = now;
                    _lastDispatchedAt[selected.Entry] = now;
                    regular = new QuotaSyncDispatchItem(selected.Entry, selected.LastSyncAt, Manual: false);
                }
                else
                {
                    yielded = true;
                }
            }

            List<QuotaSyncDispatchItem> manualItems = [];
            foreach (QuotaEntryKey entry in OrderedManualEntriesCore(transport, orderLookup))
            {
                _manualQueue.Remove(entry);
                _manualDispatchedAt.Remove(entry);

                if (!enabledSet.Contains(entry))
                {
                    continue;
                }

                if (regular is QuotaSyncDispatchItem dispatched && dispatched.Entry == entry)
                {
                    _manualDispatchedAt[entry] = now;
                    continue;
                }

                DateTimeOffset? lastSyncAt = ResolveLastSyncAtCore(entry);
                manualItems.Add(new QuotaSyncDispatchItem(entry, lastSyncAt, Manual: true));
                _lastDispatchedAt[entry] = now;
                _manualDispatchedAt[entry] = now;
            }

            return new QuotaSyncBatch(
                regular,
                manualItems,
                enabledCount,
                dueCount,
                regularAllowed,
                remainingCooldown,
                yielded);
        }
    }

    /// <summary>
    /// 供显式单步轮询调用按统一轮转规则选取 1 条指定传输方式的条目
    /// </summary>
    public QuotaEntryKey? SelectNextForDirectCall(AiQuotaProviderTransport transport, DateTimeOffset now)
    {
        IReadOnlyList<QuotaEntryKey> enabledEntries = _getOrderedEnabledEntries();
        if (enabledEntries.Count == 0)
        {
            return null;
        }

        lock (_gate)
        {
            Candidate? best = null;

            foreach (QuotaEntryKey raw in enabledEntries)
            {
                QuotaEntryKey entry = Normalize(raw);
                if (_resolveTransport(entry.Provider) != transport)
                {
                    continue;
                }

                DateTimeOffset? lastSyncAt = ResolveLastSyncAtCore(entry);
                var candidate = new Candidate(
                    entry,
                    transport,
                    lastSyncAt,
                    QueueRankCore(entry, lastSyncAt),
                    _lastDispatchedAt.ContainsKey(entry));

                if (IsBetterCandidate(candidate, best))
                {
                    best = candidate;
                }
            }

            if (best is not Candidate selected)
            {
                return null;
            }

            _lastRegularDispatchedAt = now;
            _lastDispatchedAt[selected.Entry] = now;
            return selected.Entry;
        }
    }

    private (int AddedCount, int QueueCount) EnqueueManualMatching(AiQuotaProviderTransport? transport)
    {
        IReadOnlyList<QuotaEntryKey> enabled = _getOrderedEnabledEntries();
        DateTimeOffset now = _clock();
        int added = 0;

        lock (_gate)
        {
            foreach (QuotaEntryKey entry in enabled)
            {
                if (transport is AiQuotaProviderTransport filter && _resolveTransport(entry.Provider) != filter)
                {
                    continue;
                }

                _manualQueue[Normalize(entry)] = now;
                added++;
            }

            return (added, _manualQueue.Count);
        }
    }

    private bool HasQueuedManualForTransportCore(
        IReadOnlyList<QuotaEntryKey> enabledEntries,
        AiQuotaProviderTransport transport)
    {
        if (_manualQueue.Count == 0)
        {
            return false;
        }

        foreach (QuotaEntryKey raw in enabledEntries)
        {
            QuotaEntryKey entry = Normalize(raw);
            if (_resolveTransport(entry.Provider) == transport && _manualQueue.ContainsKey(entry))
            {
                return true;
            }
        }

        return false;
    }

    private int RemoveMatching(Dictionary<QuotaEntryKey, DateTimeOffset> map, AiQuotaProviderTransport transport)
    {
        if (map.Count == 0)
        {
            return 0;
        }

        List<QuotaEntryKey>? targets = null;
        foreach (QuotaEntryKey key in map.Keys)
        {
            if (_resolveTransport(key.Provider) == transport)
            {
                targets ??= [];
                targets.Add(key);
            }
        }

        if (targets is null)
        {
            return 0;
        }

        foreach (QuotaEntryKey key in targets)
        {
            map.Remove(key);
        }

        return targets.Count;
    }

    private QuotaEntryKey[] OrderedManualEntriesCore(
        AiQuotaProviderTransport transport,
        Dictionary<QuotaEntryKey, int> orderLookup)
    {
        if (_manualQueue.Count == 0)
        {
            return [];
        }

        return
        [
            .. _manualQueue
                .Where(pair => _resolveTransport(pair.Key.Provider) == transport)
                .OrderBy(pair => pair.Value)
                .ThenBy(pair => orderLookup.GetValueOrDefault(pair.Key, int.MaxValue))
                .ThenBy(pair => pair.Key.AccountId, StringComparer.Ordinal)
                .ThenBy(pair => (int)pair.Key.Provider)
                .Select(pair => pair.Key),
        ];
    }

    private DateTimeOffset? ResolveLastSyncAtCore(QuotaEntryKey entry)
    {
        DateTimeOffset? stamped = _syncStamps.TryGetValue(entry, out DateTimeOffset recorded) ? recorded : null;
        AiQuotaSnapshot? snapshot = _findSnapshot(entry);
        DateTimeOffset? applied = snapshot is { Succeeded: true, IsStale: false } && snapshot.FetchedAt != default
            ? snapshot.FetchedAt
            : null;

        return (stamped, applied) switch
        {
            (DateTimeOffset left, DateTimeOffset right) => left > right ? left : right,
            (DateTimeOffset left, null) => left,
            (null, DateTimeOffset right) => right,
            _ => null,
        };
    }

    private DateTimeOffset QueueRankCore(QuotaEntryKey entry, DateTimeOffset? lastSyncAt)
    {
        DateTimeOffset rank = lastSyncAt ?? DateTimeOffset.MinValue;

        if (_lastDispatchedAt.TryGetValue(entry, out DateTimeOffset dispatched) && dispatched > rank)
        {
            rank = dispatched;
        }

        return rank;
    }

    private TimeSpan ComputeRemainingCooldownCore(DateTimeOffset now, TimeSpan interval)
    {
        if (_lastRegularDispatchedAt is not DateTimeOffset last || last > now)
        {
            return TimeSpan.Zero;
        }

        TimeSpan elapsed = now - last;
        return elapsed >= interval ? TimeSpan.Zero : interval - elapsed;
    }

    private static bool IsInCooldown(DateTimeOffset? lastSyncAt, DateTimeOffset now, TimeSpan interval)
        => lastSyncAt is DateTimeOffset synced && synced <= now && now < synced.Add(interval);

    private static bool IsBetterCandidate(Candidate current, Candidate? best)
    {
        if (best is not Candidate other)
        {
            return true;
        }

        if (current.Rank != other.Rank)
        {
            return current.Rank < other.Rank;
        }

        // 同秩时优先未曾派发过的条目；其余维持用户展示顺序。
        return !current.Served && other.Served;
    }

    private static TimeSpan NormalizeInterval(TimeSpan interval)
        => interval <= TimeSpan.Zero
            ? TimeSpan.FromMinutes(AiQuotaSettings.DefaultStaggeredPollIntervalMinutes)
            : interval;

    private static QuotaEntryKey Normalize(QuotaEntryKey entry)
        => QuotaEntryKey.Create(entry.AccountId, entry.Provider);

    private readonly record struct Candidate(
        QuotaEntryKey Entry,
        AiQuotaProviderTransport Transport,
        DateTimeOffset? LastSyncAt,
        DateTimeOffset Rank,
        bool Served);
}
