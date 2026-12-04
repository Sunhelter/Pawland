using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;
using Pawland.Core.Settings;

namespace Pawland.Core.AiQuota;

/// <summary>
/// AI 额度胶囊的统一调度服务（ADR-0007）：按配置并发刷新已启用来源、隔离单源故障、
/// 把成功快照原子写入磁盘缓存，并在失败时回退到该来源上次成功的快照。
/// </summary>
/// <remarks>
/// <para>刷新节奏与天气胶囊一致：只暴露 <see cref="IsRefreshDue"/> 与 <see cref="NextRefreshAt"/>，
/// 定时器由宿主层用 <c>PeriodicTimer</c> 推动，便于单元测试直接推进时间。</para>
/// <para>同一时刻只允许一次刷新在途：定时刷新与手动刷新重叠时复用同一个任务，
/// 但每个调用方按自己的取消令牌等待，互不误伤（与 <c>WeatherCapsuleService</c> 同一套模式）。</para>
/// <para>单个来源失败不会中断其他来源：失败来源返回带 <see cref="AiQuotaSnapshot.IsStale"/>
/// 与 <see cref="AiQuotaSnapshot.ErrorMessage"/> 的旧快照，或带失败原因的占位快照。</para>
/// <para>本服务只管主动 HTTP 拉取源（ADR-0008）：全量、单源与后台错峰三条刷新路径都只对
/// <see cref="AiQuotaProviderTransport.HttpPull"/> 的来源发请求（当前只有 OpenCode Go，用个人 API Key）。
/// 网页源的数据由篡改猴脚本经本地回环桥接推送，刷新路径对它们只做「排进手动更新队列」，
/// 绝不用一次空采集覆盖脚本刚推来的快照。</para>
/// </remarks>
public sealed class AiQuotaCapsuleService
{
    /// <summary>全部来源都失败时，退避间隔的上限。</summary>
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

    /// <summary>
    /// 每个来源「应用过多少轮结果」的计数：成功、失败、外部摄入都会加一。
    /// 设置页据此判断点击「立即刷新」之后到底有没有新结果回来，避免用定时器空转。
    /// </summary>
    private readonly Dictionary<AiQuotaProviderKind, long> _syncRevisions = [];

    private readonly Dictionary<RefreshScope, PendingRefresh> _pending = [];
    private DateTimeOffset? _lastAttemptAt;
    private DateTimeOffset? _lastStaggeredAttemptAt;
    private int _consecutiveFailures;
    private int _staggeredCursor;

    /// <param name="settings">AI 额度配置，读取时实时取值，设置界面改完立即生效。</param>
    /// <param name="providers">已注册的来源实现；同一来源重复注册时只保留第一个。</param>
    /// <param name="cache">快照缓存，路径由组合根决定。</param>
    /// <param name="clock">取当前时间的委托，便于测试。</param>
    /// <param name="sourceTimeout">单源超时，默认 30 秒。</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="sourceTimeout"/> 不是正数。</exception>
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

    /// <summary>
    /// 外部通道送来的快照生效后触发（ADR-0008 的篡改猴桥接），宿主据此即时重绘灵动岛与设置页。
    /// </summary>
    /// <remarks>在锁外触发，处理器里读 <see cref="CurrentSnapshots"/> 不会死锁；处理器抛异常只影响自己，不影响摄入。</remarks>
    public event EventHandler<AiQuotaSnapshotIngestedEventArgs>? SnapshotIngested;

    /// <summary>已启用来源的当前快照，按注册顺序排列；从未采集过的来源不会出现在列表里。</summary>
    public IReadOnlyList<AiQuotaSnapshot> CurrentSnapshots
    {
        get
        {
            lock (_gate)
            {
                return BuildCurrentCore();
            }
        }
    }

    /// <summary>已启用来源的聚合结果，收起态胶囊据此显示最紧剩余比例。</summary>
    public AiQuotaAggregate CurrentAggregate => AiQuotaAggregate.Create(CurrentSnapshots);

    /// <summary>当前配置对应的刷新间隔。</summary>
    public TimeSpan RefreshInterval => TimeSpan.FromMinutes(Math.Clamp(
        _settings.RefreshIntervalMinutes,
        AiQuotaSettings.MinRefreshIntervalMinutes,
        AiQuotaSettings.MaxRefreshIntervalMinutes));

    /// <summary>错峰轮询间隔：每次调度只刷新队列中的下一个已启用来源。</summary>
    public TimeSpan StaggeredInterval => TimeSpan.FromMinutes(Math.Clamp(
        _settings.StaggeredPollIntervalMinutes,
        AiQuotaSettings.MinStaggeredPollIntervalMinutes,
        AiQuotaSettings.MaxStaggeredPollIntervalMinutes));

    /// <summary>连续「所有来源都失败」的次数，任一次刷新有来源成功即归零。</summary>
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

    /// <summary>下一次允许刷新的时刻；从未尝试过时为 <see langword="null"/>。</summary>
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

    /// <summary>判断某个来源在当前配置下是否启用。</summary>
    /// <returns>启用时为 <see langword="true"/>。</returns>
    public bool IsEnabled(AiQuotaProviderKind kind) => _settings.IsProviderEnabled(kind);

    /// <summary>
    /// 判断某个来源是否已接入（添加过账号）；关掉开关只表示暂停更新，不影响这个结论。
    /// </summary>
    /// <param name="kind">AI 额度来源。</param>
    /// <returns>添加过账号时为 <see langword="true"/>。</returns>
    /// <remarks>网页源的账号清单（<c>GET /v1/bridge/accounts</c>）据此决定卡片去留。</remarks>
    public bool IsAttached(AiQuotaProviderKind kind) => _settings.IsProviderAttached(kind);

    /// <summary>
    /// 读取某个来源的备注别名，供账号清单与脚本设置页区分同名账号。
    /// </summary>
    /// <param name="kind">AI 额度来源。</param>
    /// <returns>用户填的备注；Google 子产品读共享备注，都没填过时为空串。</returns>
    /// <remarks>三个 Google 子产品共享同一套登录态与备注，各自回读会让同一账号显示出三种说法。</remarks>
    public string GetAccountLabel(AiQuotaProviderKind kind)
        => AiQuotaSettingsText.IsGoogleProvider(kind)
            ? _settings.GetGoogleAccountLabel()
            : _settings.GetAccountLabel(kind);

    /// <summary>
    /// 判断某个来源是否由应用主动发 HTTP 请求；为 <see langword="false"/> 时数据只能等篡改猴脚本推送。
    /// </summary>
    /// <param name="kind">AI 额度来源。</param>
    /// <returns>主动 HTTP 拉取源（OpenCode Go）为 <see langword="true"/>。</returns>
    public bool UsesHttpPull(AiQuotaProviderKind kind)
        => FindProvider(kind)?.Transport == AiQuotaProviderTransport.HttpPull;

    /// <summary>
    /// 取某个来源「已应用结果」的版本号：每应用一轮结果（成功、失败或外部摄入）加一。
    /// </summary>
    /// <param name="kind">AI 额度来源。</param>
    /// <returns>从未应用过结果时为 0。</returns>
    /// <remarks>设置页在点击「立即刷新」时记下当前版本，等这个数字变化即代表本轮已有结果回来。</remarks>
    public long GetSyncRevision(AiQuotaProviderKind kind)
    {
        lock (_gate)
        {
            return _syncRevisions.TryGetValue(kind, out long revision) ? revision : 0;
        }
    }

    /// <summary>
    /// 取某个来源的当前快照，不区分开关状态：关掉开关的来源不再参与刷新，
    /// 但设置页仍要把它上次的数据按过期样式展示出来。
    /// </summary>
    /// <param name="kind">AI 额度来源。</param>
    /// <returns>该来源的快照；从未采集过时为 <see langword="null"/>。</returns>
    public AiQuotaSnapshot? FindSnapshot(AiQuotaProviderKind kind)
    {
        lock (_gate)
        {
            return _snapshots.TryGetValue(kind, out AiQuotaSnapshot? snapshot) ? snapshot : null;
        }
    }

    /// <summary>
    /// 摄入一份由外部通道（篡改猴脚本桥接）采集到的快照（ADR-0008）。线程安全，可随时从网络请求线程调用。
    /// </summary>
    /// <param name="snapshot">外部解析出的快照，成功与否以 <see cref="AiQuotaSnapshot.Succeeded"/> 为准。</param>
    /// <returns>是否生效以及生效后的快照；来源未启用时返回 <see cref="AiQuotaIngestResult.Applied"/> 为 <see langword="false"/> 的结论。</returns>
    /// <remarks>
    /// <para>合并与缓存语义完全复用刷新路径（<c>ApplyResults</c>）：成功则替换内存快照并清错，
    /// 失败且已有历史成功快照则保留历史窗口、保留原始 <see cref="AiQuotaSnapshot.FetchedAt"/> 并标记过期，
    /// 只有成功快照写进 <c>ai-quota-cache.json</c>。</para>
    /// <para>只接收已注册且已启用的来源：脚本推来一个没在「模型用量」里启用的账号时直接回绝，
    /// 避免未接入的账号静默出现在胶囊列表里。</para>
    /// <para>不推进刷新与退避节奏：脚本同步是额外通道，不应改变错峰轮询的计时。</para>
    /// </remarks>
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
        RaiseSnapshotIngested(effective);

        return AiQuotaIngestResult.Accepted(effective);
    }

    /// <summary>触发外部摄入事件；订阅方抛出的异常只丢弃，不影响已经落库的快照。</summary>
    /// <param name="snapshot">本次生效后的快照。</param>
    private void RaiseSnapshotIngested(AiQuotaSnapshot snapshot)
    {
        EventHandler<AiQuotaSnapshotIngestedEventArgs>? handler = SnapshotIngested;
        if (handler is null)
        {
            return;
        }

        try
        {
            handler(this, new AiQuotaSnapshotIngestedEventArgs(snapshot));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 订阅方（界面刷新）出错不该让桥接请求变成 500，快照已经生效。
        }
    }

    /// <summary>按来源查已注册的实现，用于外部摄入时补全展示名并确认来源确实接入。</summary>
    /// <param name="kind">AI 额度来源。</param>
    private IAiQuotaProvider? FindProvider(AiQuotaProviderKind kind)
    {
        foreach (IAiQuotaProvider provider in _providers)
        {
            if (provider.Kind == kind)
            {
                return provider;
            }
        }

        return null;
    }

    /// <summary>
    /// 删除某个来源在本进程与磁盘缓存里的额度数据，用于「移除账号」时彻底移除该账号。
    /// </summary>
    /// <param name="kind">AI 额度来源。</param>
    /// <returns>确实删掉了内存中的快照时为 <see langword="true"/>。</returns>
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

                // 缓存只保留其他来源的上次成功快照，下次启动不会再把这个账号的数据读回来。
                state.SavedAt = _clock();

                var all = new List<AiQuotaSnapshot>(_lastSuccess.Count);
                foreach (IAiQuotaProvider provider in _providers)
                {
                    if (_lastSuccess.TryGetValue(provider.Kind, out AiQuotaSnapshot? snapshot))
                    {
                        all.Add(CloneSnapshot(snapshot, isStale: false, errorMessage: null));
                    }
                }

                state.Snapshots = all;
            }

            try
            {
                _cache.Save(state);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 缓存写不进去只影响下次启动的回退数据，本次运行仍然已经丢弃该来源。
            }

            return true;
        }
    }

    /// <summary>
    /// 用磁盘缓存预填当前快照，供启动时先展示上次数据。缓存内容一律标记为过期，
    /// 直到该来源刷新成功；缓存文件缺失或损坏时什么也不做。
    /// </summary>
    public void RestoreFromCache()
    {
        AiQuotaCacheState? state = _cache.Load();
        if (state is null)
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

    /// <returns>从未尝试过、已过刷新间隔或已过退避时刻时为 <see langword="true"/>。</returns>
    public bool IsRefreshDue(DateTimeOffset now)
    {
        lock (_gate)
        {
            return IsRefreshDueCore(now);
        }
    }

    /// <summary>下一次错峰轮询的时刻；从未推进过时为 <see langword="null"/>。</summary>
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

    /// <summary>判断此刻是否应推进一次错峰轮询。</summary>
    /// <returns>从未推进过或已过错峰间隔时为 <see langword="true"/>。</returns>
    public bool IsStaggeredDue(DateTimeOffset now)
    {
        lock (_gate)
        {
            return _lastStaggeredAttemptAt is not DateTimeOffset last || now - last >= StaggeredInterval;
        }
    }

    /// <summary>刷新所有可主动拉取的已启用来源；网页源由桥接推送，不在这里刷新。</summary>
    /// <param name="force">为 <see langword="true"/> 时忽略刷新间隔，供手动刷新使用。</param>
    /// <param name="cancellationToken">取消令牌；调用方主动取消时只影响自己，不打断仍在等待的其他调用方。</param>
    /// <returns>已启用来源的快照列表，按注册顺序排列。</returns>
    public Task<IReadOnlyList<AiQuotaSnapshot>> RefreshAsync(
        bool force = false,
        CancellationToken cancellationToken = default)
        => RequestRefreshAsync(
            new RefreshScope(RefreshScopeKind.All, default),
            force,
            respectDue: true,
            cancellationToken);

    /// <summary>
    /// 后台错峰轮询：每次调度只刷新队列中的下一个已启用来源，轮转游标在并发下也只推进一次。
    /// </summary>
    /// <returns>本次刷新来源的快照；没有已启用来源时为空列表。</returns>
    /// <remarks>
    /// 队列只排 <see cref="AiQuotaProviderTransport.HttpPull"/> 的已启用来源：网页源的数据来自
    /// 篡改猴脚本的推送计划，进这个队列只会白白消耗一次网络请求并把推送来的快照冲淡。
    /// </remarks>
    public Task<IReadOnlyList<AiQuotaSnapshot>> RefreshNextAsync(CancellationToken cancellationToken = default)
        => RequestRefreshAsync(
            new RefreshScope(RefreshScopeKind.Next, default),
            force: true,
            respectDue: false,
            cancellationToken);

    /// <summary>单源手动刷新，不影响其他来源的缓存与错误状态；只对主动拉取源发请求。</summary>
    /// <param name="kind">要刷新的来源。</param>
    /// <param name="force">保留参数以兼容手动刷新入口；单源刷新始终执行。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>该来源的快照；来源未启用或标识非法时为空列表。</returns>
    public Task<IReadOnlyList<AiQuotaSnapshot>> RefreshProviderAsync(
        AiQuotaProviderKind kind,
        bool force = true,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(kind))
        {
            return Task.FromResult<IReadOnlyList<AiQuotaSnapshot>>([]);
        }

        return RequestRefreshAsync(
            new RefreshScope(RefreshScopeKind.Single, kind),
            force,
            respectDue: false,
            cancellationToken);
    }

    /// <summary>统一的在途刷新入口：相同范围去重，不同范围各自独立。</summary>
    /// <param name="scope">刷新范围。</param>
    /// <param name="force">是否忽略全量刷新间隔。</param>
    /// <param name="respectDue">是否检查全量刷新间隔。</param>
    /// <param name="cancellationToken">调用方取消令牌。</param>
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
        bool isStarter;

        lock (_gate)
        {
            if (respectDue && !force && HasAllEnabledSnapshotsCore() && !IsRefreshDueCore(_clock()))
            {
                return Task.FromResult<IReadOnlyList<AiQuotaSnapshot>>(BuildCurrentCore());
            }

            if (_pending.TryGetValue(scope, out PendingRefresh? existing))
            {
                pending = existing;
                pending.WaiterCount++;
                isStarter = false;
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

    /// <summary>按调用方自身的取消令牌等待在途刷新；仅当全部等待方都退出时才取消底层共享请求。</summary>
    /// <param name="pending">共享的在途刷新状态。</param>
    /// <param name="cancellationToken">当前调用方的取消令牌。</param>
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

    /// <summary>执行一次刷新，并把结果（或异常、取消）交给在途任务的所有等待方。</summary>
    /// <param name="pending">在途刷新的共享状态。</param>
    private async Task CompleteRefreshAsync(PendingRefresh pending)
    {
        IReadOnlyList<AiQuotaSnapshot>? snapshots = null;
        Exception? failure = null;

        try
        {
            snapshots = await RefreshCoreAsync(pending.Scope, pending.Cancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            lock (_gate)
            {
                if (_pending.TryGetValue(pending.Scope, out PendingRefresh? current)
                    && ReferenceEquals(current, pending))
                {
                    _pending.Remove(pending.Scope);
                }
            }

            pending.Completion.TrySetCanceled(pending.Cancellation.Token);
            pending.Cancellation.Dispose();
            return;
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

        if (failure is not null)
        {
            pending.Completion.TrySetException(failure);
        }
        else
        {
            pending.Completion.TrySetResult(snapshots ?? []);
        }

        pending.Cancellation.Dispose();
    }

    /// <summary>刷新主体：按范围选来源、并发采集、合并结果、写缓存。</summary>
    private async Task<IReadOnlyList<AiQuotaSnapshot>> RefreshCoreAsync(
        RefreshScope scope,
        CancellationToken cancellationToken)
    {
        DateTimeOffset now = _clock();
        bool trackBackoff = scope.Kind == RefreshScopeKind.All;

        List<IAiQuotaProvider> enabled = scope.Kind switch
        {
            RefreshScopeKind.Next => SelectNextProviderCore(),
            RefreshScopeKind.Single => SelectRefreshableProviders()
                .Where(provider => provider.Kind == scope.Provider)
                .Take(1)
                .ToList(),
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

    /// <summary>采集单个来源，把超时与异常都转换成失败快照，保证不影响其他来源。</summary>
    /// <param name="provider">来源实现。</param>
    /// <param name="context">采集上下文。</param>
    /// <param name="cancellationToken">本轮刷新的取消令牌。</param>
    private async Task<AiQuotaSnapshot> FetchProviderAsync(
        IAiQuotaProvider provider,
        AiQuotaFetchContext context,
        CancellationToken cancellationToken)
    {
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(_sourceTimeout);

        try
        {
            AiQuotaSnapshot snapshot = await provider.FetchAsync(context, timeoutSource.Token).ConfigureAwait(false);
            return snapshot ?? CreateFailure(
                provider,
                context.Now,
                $"{provider.DisplayName} 没有返回额度数据，请稍后重试。");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return CreateFailure(
                provider,
                context.Now,
                $"{provider.DisplayName} 采集超时（{_sourceTimeout.TotalSeconds:F0} 秒），请稍后重试。");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return CreateFailure(provider, context.Now, BuildFailureMessage(provider, ex));
        }
    }

    /// <summary>把本轮结果合并进状态，只有成功快照写缓存，失败时回退该来源上次成功的快照。</summary>
    /// <param name="enabled">本轮参与采集的来源。</param>
    /// <param name="results">各来源的采集结果。</param>
    /// <param name="now">本轮开始时刻。</param>
    /// <param name="trackBackoff">是否计入全量刷新的退避统计；错峰与单源刷新不改变退避节奏。</param>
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
                IAiQuotaProvider provider = enabled[index];
                AiQuotaSnapshot result = results[index];

                if (result.Succeeded)
                {
                    succeeded++;
                }

                // 合并语义与外部摄入共用一份实现，避免两条通道对「成功 / 失败回退」各写一遍。
                MergeSnapshotCore(provider, result, now, cacheCandidates);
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

    /// <summary>
    /// 把单个来源的采集结果合并进状态：成功则替换并清错，失败时回退该来源上次成功的快照。
    /// </summary>
    /// <param name="provider">来源实现，用于补全展示名。</param>
    /// <param name="result">本轮采集结果。</param>
    /// <param name="now">本轮开始时刻，结果没有带采集时刻时用它。</param>
    /// <param name="cacheCandidates">成功快照的收集列表，由调用方交给 <see cref="TrySaveCache"/>。</param>
    /// <returns>合并后实际生效的快照。</returns>
    /// <remarks>调用方必须已持有 <see cref="_gate"/>。</remarks>
    private AiQuotaSnapshot MergeSnapshotCore(
        IAiQuotaProvider provider,
        AiQuotaSnapshot result,
        DateTimeOffset now,
        List<AiQuotaSnapshot> cacheCandidates)
    {
        // 无论成功还是失败，只要这一轮结果被应用就记一次版本：界面的「刷新中」状态据此收尾。
        _syncRevisions[provider.Kind] = GetSyncRevisionCore(provider.Kind) + 1;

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

    /// <summary>把成功快照写入缓存；磁盘错误只影响下次启动的缓存回退，不影响本次结果。</summary>
    /// <param name="fresh">本轮成功的快照。</param>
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
                var all = new List<AiQuotaSnapshot>(_lastSuccess.Count);
                foreach (IAiQuotaProvider provider in _providers)
                {
                    if (_lastSuccess.TryGetValue(provider.Kind, out AiQuotaSnapshot? snapshot))
                    {
                        all.Add(CloneSnapshot(snapshot, isStale: false, errorMessage: null));
                    }
                }

                state.Snapshots = all;
            }

            try
            {
                _cache.Save(state);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 缓存写不进去时继续运行，下次刷新仍会尝试。
            }
        }
    }

    /// <summary>不加锁地读版本号，供已持有 <see cref="_gate"/> 的调用方使用。</summary>
    private long GetSyncRevisionCore(AiQuotaProviderKind kind)
        => _syncRevisions.TryGetValue(kind, out long revision) ? revision : 0;

    /// <summary>按注册顺序取已启用来源的当前快照（不加锁，供已持锁的调用方使用）。</summary>
    private List<AiQuotaSnapshot> BuildCurrentCore()
        => BuildCurrentSnapshotList(SelectEnabledProviders());

    /// <summary>按给定顺序取出这些来源的当前快照。</summary>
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

    /// <summary>取出当前配置下已启用的来源，保持注册顺序（含只展示缓存、本轮不刷新的来源）。</summary>
    private List<IAiQuotaProvider> SelectEnabledProviders()
    {
        var list = new List<IAiQuotaProvider>(_providers.Count);

        foreach (IAiQuotaProvider provider in _providers)
        {
            if (IsEnabled(provider.Kind))
            {
                list.Add(provider);
            }
        }

        return list;
    }

    /// <summary>取出本轮可以刷新的来源：只保留主动 HTTP 拉取源，网页源一律跳过。</summary>
    private List<IAiQuotaProvider> SelectRefreshableProviders()
    {
        var list = new List<IAiQuotaProvider>(_providers.Count);

        foreach (IAiQuotaProvider provider in _providers)
        {
            if (IsSelectable(provider))
            {
                list.Add(provider);
            }
        }

        return list;
    }

    /// <summary>判断某个来源在这一轮里是否参与刷新：已启用且通道是主动 HTTP 拉取。</summary>
    /// <param name="provider">来源实现。</param>
    private bool IsSelectable(IAiQuotaProvider provider)
        => IsEnabled(provider.Kind) && provider.Transport == AiQuotaProviderTransport.HttpPull;

    /// <summary>取错峰队列中的下一个已启用来源，并把游标推进一位；来源集合变化时游标自动取模。</summary>
    /// <remarks>错峰队列只排主动拉取源；网页源由篡改猴脚本的推送计划驱动，不进这个队列。</remarks>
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

    /// <summary>判断每个可静默刷新的已启用来源是否都已有快照；新启用的来源需要先采集一次。</summary>
    /// <remarks>
    /// 调用方必须已持有 <see cref="_gate"/>。这里的口径与后台队列一致：只有页面数据的来源
    /// 本来就不会在后台自动刷新，不能因为它没有快照就让全量刷新一直判为「未采集完」。
    /// </remarks>
    private bool HasAllEnabledSnapshotsCore()
    {
        foreach (IAiQuotaProvider provider in _providers)
        {
            if (IsSelectable(provider) && !_snapshots.ContainsKey(provider.Kind))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>不加锁的到期判定，供已持锁的调用方使用。</summary>
    private bool IsRefreshDueCore(DateTimeOffset now)
    {
        if (_lastAttemptAt is null)
        {
            return true;
        }

        DateTimeOffset? next = ComputeNextCore();
        return next is null || now >= next;
    }

    /// <summary>不加锁地计算下次刷新时刻。</summary>
    private DateTimeOffset? ComputeNextCore()
    {
        if (_lastAttemptAt is not DateTimeOffset last)
        {
            return null;
        }

        TimeSpan interval = RefreshInterval;
        DateTimeOffset next = last + interval;

        if (_consecutiveFailures > 0)
        {
            // 全部来源连续失败时指数退避，避免断网期间高频重试。
            double factor = Math.Pow(2.0, Math.Min(_consecutiveFailures, 6));
            TimeSpan backoff = TimeSpan.FromTicks((long)Math.Min(interval.Ticks * factor, MaxBackoff.Ticks));
            DateTimeOffset retry = last + backoff;
            if (retry > next)
            {
                next = retry;
            }
        }

        return next;
    }

    /// <summary>复制快照并改写过期标记，避免把缓存里的原件标脏。</summary>
    /// <param name="source">源快照。</param>
    /// <param name="isStale">是否标记为过期。</param>
    /// <param name="errorMessage">本轮失败原因；为 <see langword="null"/> 时清空。</param>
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

    /// <summary>构造带中文原因的失败快照。</summary>
    private static AiQuotaSnapshot CreateFailure(IAiQuotaProvider provider, DateTimeOffset now, string message) => new()
    {
        Provider = provider.Kind,
        DisplayName = provider.DisplayName,
        FetchedAt = now,
        Succeeded = false,
        ErrorMessage = message,
    };

    /// <summary>把来源抛出的异常翻译成中文原因。</summary>
    private static string BuildFailureMessage(IAiQuotaProvider provider, Exception exception) => exception switch
    {
        TimeoutException => $"{provider.DisplayName} 采集超时，请稍后重试。",
        HttpRequestException => $"{provider.DisplayName} 的网络请求失败，请检查网络后重试。",
        _ => $"{provider.DisplayName} 采集失败，请稍后重试。",
    };

    /// <summary>按来源去重，保留第一次注册的实现。</summary>
    private static List<IAiQuotaProvider> Deduplicate(IEnumerable<IAiQuotaProvider> providers)
    {
        var seen = new HashSet<AiQuotaProviderKind>();
        var list = new List<IAiQuotaProvider>();

        foreach (IAiQuotaProvider provider in providers)
        {
            if (provider is not null && seen.Add(provider.Kind))
            {
                list.Add(provider);
            }
        }

        return list;
    }

    /// <summary>刷新范围的类型：全量、错峰下一个、单源手动。</summary>
    private enum RefreshScopeKind
    {
        /// <summary>刷新全部已启用来源。</summary>
        All = 0,

        /// <summary>只刷新错峰队列中的下一个来源。</summary>
        Next = 1,

        /// <summary>只刷新指定来源。</summary>
        Single = 2,
    }

    /// <summary>在途刷新的范围；相同范围的请求共用同一个任务。</summary>
    /// <param name="Kind">刷新类型。</param>
    /// <param name="Provider">单源刷新时的来源，其余类型忽略。</param>
    private readonly record struct RefreshScope(
        RefreshScopeKind Kind,
        AiQuotaProviderKind Provider);

    /// <summary>一次在途刷新的共享状态：解耦单个调用方的取消令牌与底层共享请求。</summary>
    private sealed class PendingRefresh(RefreshScope scope)
    {
        public RefreshScope Scope { get; } = scope;

        /// <summary>所有等待方共享的完成信号。</summary>
        public TaskCompletionSource<IReadOnlyList<AiQuotaSnapshot>> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>底层共享请求的取消源。</summary>
        public CancellationTokenSource Cancellation { get; } = new();

        /// <summary>仍在等待的调用方数量。</summary>
        public int WaiterCount { get; set; } = 1;
    }
}
