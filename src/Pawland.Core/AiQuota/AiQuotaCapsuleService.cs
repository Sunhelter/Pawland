using Pawland.Core.AiQuota.Cdp;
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
/// <para>后台与显式两条路径严格分开（ADR-0007 变更记录）：<see cref="RefreshNextAsync"/> 是后台
/// 错峰轮询的唯一入口，恒为纯 HTTP，创建采集上下文时关闭交互式浏览器连接；只有用户显式触发
/// 的全量刷新与单源刷新（<c>allowInteractiveBrowserConnect: true</c>）才允许连一次浏览器并弹授权。</para>
/// </remarks>
public sealed class AiQuotaCapsuleService
{
    /// <summary>全部来源都失败时，退避间隔的上限。</summary>
    public static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(60);

    /// <summary>单个来源的采集超时。</summary>
    public static readonly TimeSpan DefaultSourceTimeout = TimeSpan.FromSeconds(30);

    /// <summary>连接浏览器调试端口的超时上限；握手卡住时不该拖住整轮刷新。</summary>
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);

    /// <summary>用户关闭浏览器采集时返回的统一原因。</summary>
    private const string BrowserCollectionDisabledReason =
        "浏览器采集未开启。请在设置中开启，并按指引打开浏览器远程调试与额度页面。";

    private readonly Lock _gate = new();
    private readonly Lock _cacheGate = new();
    private readonly AiQuotaSettings _settings;
    private readonly List<IAiQuotaProvider> _providers;
    private readonly JsonFileCache<AiQuotaCacheState> _cache;
    private readonly IChromiumEndpointResolver? _resolver;
    private readonly Func<Uri, IChromiumCdpClient> _clientFactory;
    private readonly Func<DateTimeOffset> _clock;
    private readonly TimeSpan _sourceTimeout;
    private readonly TimeSpan _connectTimeout;

    private readonly Dictionary<AiQuotaProviderKind, AiQuotaSnapshot> _snapshots = [];
    private readonly Dictionary<AiQuotaProviderKind, AiQuotaSnapshot> _lastSuccess = [];

    private readonly Dictionary<RefreshScope, PendingRefresh> _pending = [];
    private DateTimeOffset? _lastAttemptAt;
    private DateTimeOffset? _lastStaggeredAttemptAt;
    private int _consecutiveFailures;
    private int _staggeredCursor;

    /// <summary>构造额度调度服务。</summary>
    /// <param name="settings">AI 额度配置，读取时实时取值，设置界面改完立即生效。</param>
    /// <param name="providers">已注册的来源实现；同一来源重复注册时只保留第一个。</param>
    /// <param name="cache">快照缓存，路径由组合根决定。</param>
    /// <param name="endpointResolver">浏览器调试端点解析器；传 <see langword="null"/> 时所有来源都走缓存会话或引导文案。</param>
    /// <param name="cdpClientFactory">CDP 客户端工厂，默认创建 <see cref="WebSocketCdpClient"/>。</param>
    /// <param name="clock">取当前时间的委托，便于测试。</param>
    /// <param name="sourceTimeout">单源超时，默认 30 秒。</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="sourceTimeout"/> 不是正数。</exception>
    public AiQuotaCapsuleService(
        AiQuotaSettings settings,
        IEnumerable<IAiQuotaProvider> providers,
        JsonFileCache<AiQuotaCacheState> cache,
        IChromiumEndpointResolver? endpointResolver = null,
        Func<Uri, IChromiumCdpClient>? cdpClientFactory = null,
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
        _resolver = endpointResolver;
        _clientFactory = cdpClientFactory ?? (uri => new WebSocketCdpClient(uri));
        _clock = clock ?? (() => DateTimeOffset.Now);
        _sourceTimeout = timeout;

        // 连接最多占单源预算的一半：握手卡住时先拿到「连接超时」的原因，
        // 来源还有余量回退到缓存会话，而不是整轮都报采集超时。
        TimeSpan connectBudget = TimeSpan.FromTicks(Math.Min(timeout.Ticks / 2, ConnectTimeout.Ticks));
        _connectTimeout = connectBudget > TimeSpan.Zero ? connectBudget : timeout;
    }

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
    /// <param name="kind">额度来源。</param>
    /// <returns>启用时为 <see langword="true"/>。</returns>
    public bool IsEnabled(AiQuotaProviderKind kind) => _settings.IsProviderEnabled(kind);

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

    /// <summary>判断此刻是否应该发起刷新。</summary>
    /// <param name="now">当前时刻。</param>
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
    /// <param name="now">当前时刻。</param>
    /// <returns>从未推进过或已过错峰间隔时为 <see langword="true"/>。</returns>
    public bool IsStaggeredDue(DateTimeOffset now)
    {
        lock (_gate)
        {
            return _lastStaggeredAttemptAt is not DateTimeOffset last || now - last >= StaggeredInterval;
        }
    }

    /// <summary>刷新所有已启用的来源。</summary>
    /// <param name="force">为 <see langword="true"/> 时忽略刷新间隔，供手动刷新使用。</param>
    /// <param name="allowInteractiveBrowserConnect">
    /// 是否允许本轮建立 CDP 连接。默认 <see langword="false"/>（纯 HTTP），只有用户显式触发的
    /// 手动刷新才由调用方置 <see langword="true"/>；后台循环应走 <see cref="RefreshNextAsync"/>。
    /// </param>
    /// <param name="cancellationToken">取消令牌；调用方主动取消时只影响自己，不打断仍在等待的其他调用方。</param>
    /// <returns>已启用来源的快照列表，按注册顺序排列。</returns>
    public Task<IReadOnlyList<AiQuotaSnapshot>> RefreshAsync(
        bool force = false,
        bool allowInteractiveBrowserConnect = false,
        CancellationToken cancellationToken = default)
        => RequestRefreshAsync(
            new RefreshScope(RefreshScopeKind.All, default, allowInteractiveBrowserConnect),
            force,
            respectDue: true,
            cancellationToken);

    /// <summary>
    /// 后台错峰轮询：每次调度只刷新队列中的下一个已启用来源，轮转游标在并发下也只推进一次。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>本次刷新来源的快照；没有已启用来源时为空列表。</returns>
    /// <remarks>
    /// 本方法恒为纯 HTTP：采集上下文关闭交互式浏览器连接，来源一旦需要 CDP 就只能回退到
    /// 已保存的会话或上一次成功的快照，因此定时轮询不会弹出浏览器的远程调试授权。
    /// </remarks>
    public Task<IReadOnlyList<AiQuotaSnapshot>> RefreshNextAsync(CancellationToken cancellationToken = default)
        => RequestRefreshAsync(
            new RefreshScope(RefreshScopeKind.Next, default, AllowInteractive: false),
            force: true,
            respectDue: false,
            cancellationToken);

    /// <summary>单源手动刷新，不影响其他来源的缓存与错误状态。</summary>
    /// <param name="kind">要刷新的来源。</param>
    /// <param name="force">保留参数以兼容手动刷新入口；单源刷新始终执行。</param>
    /// <param name="allowInteractiveBrowserConnect">
    /// 是否允许这次刷新建立 CDP 连接。默认 <see langword="false"/>；用户点「从浏览器连接 / 刷新」
    /// 的入口须显式置 <see langword="true"/>。
    /// </param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>该来源的快照；来源未启用或标识非法时为空列表。</returns>
    public Task<IReadOnlyList<AiQuotaSnapshot>> RefreshProviderAsync(
        AiQuotaProviderKind kind,
        bool force = true,
        bool allowInteractiveBrowserConnect = false,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(kind))
        {
            return Task.FromResult<IReadOnlyList<AiQuotaSnapshot>>([]);
        }

        return RequestRefreshAsync(
            new RefreshScope(RefreshScopeKind.Single, kind, allowInteractiveBrowserConnect),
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

    /// <summary>刷新主体：按范围选来源、连接浏览器、并发采集、合并结果、写缓存。</summary>
    /// <param name="scope">刷新范围。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    private async Task<IReadOnlyList<AiQuotaSnapshot>> RefreshCoreAsync(
        RefreshScope scope,
        CancellationToken cancellationToken)
    {
        DateTimeOffset now = _clock();
        bool trackBackoff = scope.Kind == RefreshScopeKind.All;
        bool allowInteractive = scope.AllowInteractive;

        List<IAiQuotaProvider> enabled = scope.Kind switch
        {
            RefreshScopeKind.Next => SelectNextProviderCore(),
            RefreshScopeKind.Single => SelectRefreshableProviders(allowInteractive)
                .Where(provider => provider.Kind == scope.Provider)
                .Take(1)
                .ToList(),
            _ => SelectRefreshableProviders(allowInteractive),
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

        // 浏览器连接改为按需：只有来源确实要用时才连一次，本轮内所有来源复用。
        // 后台轮询（allowInteractive=false）下这个入口根本不会被触发。
        IChromiumCdpClient? client = null;
        string unavailableReason = _settings.BrowserCollectionEnabled
            ? string.Empty
            : BrowserCollectionDisabledReason;

        AiQuotaFetchContext? context = null;
        Task<IChromiumCdpClient?>? connectTask = null;
        var connectGate = new Lock();

        async Task<IChromiumCdpClient?> ConnectAsync(CancellationToken token)
        {
            Task<IChromiumCdpClient?> task;
            lock (connectGate)
            {
                connectTask ??= ConnectOnceAsync(token);
                task = connectTask;
            }

            return await task.WaitAsync(token).ConfigureAwait(false);
        }

        async Task<IChromiumCdpClient?> ConnectOnceAsync(CancellationToken token)
        {
            (IChromiumCdpClient? connected, string reason) = await TryConnectAsync(token).ConfigureAwait(false);
            client = connected;
            unavailableReason = reason;
            context?.ReportCdpUnavailable(reason);
            return connected;
        }

        try
        {
            context = new AiQuotaFetchContext(
                _settings,
                cdp: null,
                unavailableReason,
                _clock,
                ConnectAsync,
                allowInteractiveBrowserConnect: allowInteractive);

            var tasks = new Task<AiQuotaSnapshot>[enabled.Count];
            for (int index = 0; index < enabled.Count; index++)
            {
                tasks[index] = FetchProviderAsync(enabled[index], context, cancellationToken);
            }

            AiQuotaSnapshot[] results = await Task.WhenAll(tasks).ConfigureAwait(false);
            return ApplyResults(enabled, results, now, trackBackoff);
        }
        finally
        {
            if (client is not null)
            {
                await client.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>解析端点并连接浏览器；任何失败都只记录原因，不影响缓存会话与页面引导两条路径。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>连接好的客户端（不可用时为 <see langword="null"/>）与中文原因。</returns>
    private async Task<(IChromiumCdpClient? Client, string Reason)> TryConnectAsync(
        CancellationToken cancellationToken)
    {
        if (!_settings.BrowserCollectionEnabled)
        {
            return (null, BrowserCollectionDisabledReason);
        }

        if (_resolver is null)
        {
            return (null, "未配置浏览器远程调试端点，只能读取缓存会话。");
        }

        ChromiumEndpointResult endpoint;
        try
        {
            endpoint = _resolver.Resolve();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return (null, "探测浏览器远程调试端口时出错，请确认浏览器仍在运行后重试。");
        }

        if (!endpoint.Succeeded || endpoint.WebSocketUri is not Uri uri)
        {
            return (null, endpoint.ErrorMessage);
        }

        IChromiumCdpClient? client = null;
        try
        {
            client = _clientFactory(uri);

            using var connectSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            connectSource.CancelAfter(_connectTimeout);

            try
            {
                await client.ConnectAsync(connectSource.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                await DisposeClientQuietlyAsync(client).ConfigureAwait(false);
                return (null, $"连接浏览器调试端口（{uri.Port}）超时，请确认浏览器仍在运行。");
            }

            return (client, string.Empty);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await DisposeClientQuietlyAsync(client).ConfigureAwait(false);
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            await DisposeClientQuietlyAsync(client).ConfigureAwait(false);
            return (null, $"无法连接浏览器的远程调试端口（{uri.Port}），请确认浏览器仍在运行并已开启远程调试。");
        }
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
                    continue;
                }

                string message = string.IsNullOrWhiteSpace(result.ErrorMessage)
                    ? $"{provider.DisplayName} 采集失败，请稍后重试。"
                    : result.ErrorMessage;

                if (_lastSuccess.TryGetValue(provider.Kind, out AiQuotaSnapshot? previous))
                {
                    // 保留上次成功快照与其原始 FetchedAt，只标注过期与本次失败原因。
                    AiQuotaSnapshot stale = CloneSnapshot(previous, isStale: true, errorMessage: message);
                    _snapshots[provider.Kind] = stale;
                    continue;
                }

                result.Provider = provider.Kind;
                if (string.IsNullOrWhiteSpace(result.DisplayName))
                {
                    result.DisplayName = provider.DisplayName;
                }

                result.Windows = [];
                _snapshots[provider.Kind] = result;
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

    /// <summary>把成功快照写入缓存；磁盘错误只影响下次启动的兜底，不影响本次结果。</summary>
    /// <param name="fresh">本轮成功的快照。</param>
    /// <param name="now">本轮时刻。</param>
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

    /// <summary>按注册顺序取已启用来源的当前快照（不加锁，供已持锁的调用方使用）。</summary>
    private List<AiQuotaSnapshot> BuildCurrentCore()
        => BuildCurrentSnapshotList(SelectEnabledProviders());

    /// <summary>按给定顺序取出这些来源的当前快照。</summary>
    /// <param name="providers">来源列表。</param>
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

    /// <summary>取出本轮可以刷新的来源：没有浏览器就拿不到数据的来源只在显式刷新时参与。</summary>
    /// <param name="allowInteractive">
    /// 是否允许建立 CDP 连接。为 <see langword="false"/> 时只保留能靠已保存会话或 API Key 静默刷新的来源。
    /// </param>
    private List<IAiQuotaProvider> SelectRefreshableProviders(bool allowInteractive)
    {
        var list = new List<IAiQuotaProvider>(_providers.Count);

        foreach (IAiQuotaProvider provider in _providers)
        {
            if (IsSelectable(provider, allowInteractive))
            {
                list.Add(provider);
            }
        }

        return list;
    }

    /// <summary>判断某个来源在这一轮里是否参与刷新。</summary>
    /// <param name="provider">来源实现。</param>
    /// <param name="allowInteractive">本轮是否允许建立 CDP 连接。</param>
    private bool IsSelectable(IAiQuotaProvider provider, bool allowInteractive)
        => IsEnabled(provider.Kind) && (!provider.BrowserOnly || allowInteractive);

    /// <summary>取错峰队列中的下一个已启用来源，并把游标推进一位；来源集合变化时游标自动取模。</summary>
    /// <remarks>错峰队列是后台路径，只排能静默刷新的来源，绝不为「只有页面才有数据」的来源连浏览器。</remarks>
    private List<IAiQuotaProvider> SelectNextProviderCore()
    {
        lock (_gate)
        {
            List<IAiQuotaProvider> enabled = SelectRefreshableProviders(allowInteractive: false);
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
            if (IsSelectable(provider, allowInteractive: false) && !_snapshots.ContainsKey(provider.Kind))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>不加锁的到期判定，供已持锁的调用方使用。</summary>
    /// <param name="now">当前时刻。</param>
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
    /// <param name="provider">来源实现。</param>
    /// <param name="now">快照时刻。</param>
    /// <param name="message">中文原因。</param>
    private static AiQuotaSnapshot CreateFailure(IAiQuotaProvider provider, DateTimeOffset now, string message) => new()
    {
        Provider = provider.Kind,
        DisplayName = provider.DisplayName,
        FetchedAt = now,
        Succeeded = false,
        ErrorMessage = message,
    };

    /// <summary>把来源抛出的异常翻译成中文原因。</summary>
    /// <param name="provider">来源实现。</param>
    /// <param name="exception">捕获到的异常。</param>
    private static string BuildFailureMessage(IAiQuotaProvider provider, Exception exception) => exception switch
    {
        CdpProtocolException => $"{provider.DisplayName} 的浏览器调试连接已断开，请确认浏览器仍在运行。",
        TimeoutException => $"{provider.DisplayName} 采集超时，请稍后重试。",
        HttpRequestException => $"{provider.DisplayName} 的网络请求失败，请检查网络后重试。",
        _ => $"{provider.DisplayName} 采集失败，请稍后重试。",
    };

    /// <summary>尽力释放客户端，失败不影响刷新流程。</summary>
    /// <param name="client">待释放的客户端，可以为 <see langword="null"/>。</param>
    private static async Task DisposeClientQuietlyAsync(IChromiumCdpClient? client)
    {
        if (client is null)
        {
            return;
        }

        try
        {
            await client.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 连接已经断开时释放可能抛异常，忽略。
        }
    }

    /// <summary>按来源去重，保留第一次注册的实现。</summary>
    /// <param name="providers">注册的来源。</param>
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
    /// <param name="AllowInteractive">
    /// 是否允许建立 CDP 连接。后台错峰轮询恒为 <see langword="false"/>，
    /// 与显式刷新的同名范围分开，避免复用同一个在途任务。
    /// </param>
    private readonly record struct RefreshScope(
        RefreshScopeKind Kind,
        AiQuotaProviderKind Provider,
        bool AllowInteractive);

    /// <summary>一次在途刷新的共享状态：解耦单个调用方的取消令牌与底层共享请求。</summary>
    private sealed class PendingRefresh(RefreshScope scope)
    {
        /// <summary>本次刷新的范围。</summary>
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
