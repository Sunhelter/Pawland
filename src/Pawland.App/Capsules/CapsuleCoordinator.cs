using System.Diagnostics;
using System.Windows.Threading;
using Pawland.Core.AiQuota;
using Pawland.Core.Capsules;
using Pawland.Core.Settings;
using Pawland.Core.Weather;

namespace Pawland.App.Capsules;

/// <summary>
/// 信息胶囊的后台调度器（ADR-0007）：天气定时刷新、AI 额度错峰轮询与收起态单源轮播。
/// </summary>
/// <remarks>
/// <para>天气与额度各跑一条 <see cref="PeriodicTimer"/> 循环，真正的刷新节奏由服务自身的
/// <c>IsRefreshDue</c> / <c>IsStaggeredDue</c>（含失败退避）决定，改间隔不需要重建定时器。</para>
/// <para>岛体隐藏、全屏避让或应用退出时通过 <see cref="SetActive"/> 取消本轮会话的
/// <see cref="CancellationToken"/> 并停掉轮播定时器，重新可见时再恢复，保证空闲零功耗（AGENTS.md）。</para>
/// <para>所有界面通知都切回 UI 线程；界面只按最新快照整体重绘，不做增量更新。</para>
/// </remarks>
internal sealed class CapsuleCoordinator : IDisposable
{
    /// <summary>判定天气「是否到期」的轮询间隔。</summary>
    private static readonly TimeSpan WeatherPollInterval = TimeSpan.FromSeconds(20);

    /// <summary>判定错峰轮询「是否到期」的轮询间隔。</summary>
    private static readonly TimeSpan AiPollInterval = TimeSpan.FromSeconds(15);

    private readonly object _gate = new();

    /// <summary>轮播状态的互斥锁：后台错峰刷新与 UI 定时器都会改它，必须串行。</summary>
    private readonly object _carouselGate = new();
    private readonly PawlandSettings _settings;
    private readonly CapsuleComposition _composition;
    private readonly Dispatcher _dispatcher;
    private readonly CancellationTokenSource _lifetime = new();

    /// <summary>会话取消源：取消但不立即释放，避免在途等待拿到已释放的令牌。</summary>
    private readonly List<CancellationTokenSource> _sessionSources = [];

    private readonly AiQuotaCarouselState _carousel;
    private readonly DispatcherTimer _carouselTimer;

    private WeatherCapsuleService _weather;
    private AiQuotaCapsuleService _quota;
    private string _weatherSignature;

    private CancellationTokenSource? _session;
    private Task? _weatherTask;
    private Task? _quotaTask;
    private int _inFlight;
    private bool _disposed;

    /// <param name="settings">已加载的配置，开关与数据源实时取值。</param>
    /// <param name="composition">组合根，提供凭据、HTTP 与两个服务的装配能力。</param>
    /// <param name="dispatcher">UI 线程调度器，用于把刷新结果切回界面。</param>
    public CapsuleCoordinator(PawlandSettings settings, CapsuleComposition composition, Dispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(composition);
        ArgumentNullException.ThrowIfNull(dispatcher);

        _settings = settings;
        _composition = composition;
        _dispatcher = dispatcher;

        _weatherSignature = BuildWeatherSignature();
        _weather = composition.CreateWeatherService();
        _quota = composition.CreateAiQuotaService();
        _carousel = new AiQuotaCarouselState(settings.Island.AiQuota);

        _carouselTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = CarouselInterval,
        };
        _carouselTimer.Tick += OnCarouselTick;
    }

    /// <summary>任一胶囊的数据或轮播来源变化后触发，已在 UI 线程上调起。</summary>
    public event EventHandler? Updated;

    /// <summary>刷新开始与结束时触发，供刷新按钮展示「刷新中」状态。</summary>
    public event EventHandler? RefreshStateChanged;

    /// <summary>当前天气服务。</summary>
    public WeatherCapsuleService Weather => _weather;

    /// <summary>当前额度服务。</summary>
    public AiQuotaCapsuleService Quota => _quota;

    /// <summary>收起态当前轮播到的来源；没有可用来源时为 <see langword="null"/>。</summary>
    public AiQuotaProviderKind? CurrentProviderKind
    {
        get
        {
            lock (_carouselGate)
            {
                return _carousel.CurrentProvider;
            }
        }
    }

    /// <summary>当前天气快照；没有任何数据时为 <see langword="null"/>。</summary>
    public WeatherSnapshot? CurrentWeather => _weather.Current;

    /// <summary>已启用来源的当前快照，按来源注册顺序排列。</summary>
    public IReadOnlyList<AiQuotaSnapshot> CurrentSnapshots => _quota.CurrentSnapshots;

    /// <summary>收起态 AI 槽位当前展示的快照；没有可用来源时为 <see langword="null"/>。</summary>
    public AiQuotaSnapshot? CurrentAiSnapshot
    {
        get
        {
            if (CurrentProviderKind is not AiQuotaProviderKind provider)
            {
                return null;
            }

            foreach (AiQuotaSnapshot snapshot in _quota.CurrentSnapshots)
            {
                if (snapshot.Provider == provider)
                {
                    return snapshot;
                }
            }

            return null;
        }
    }

    /// <summary>是否有刷新正在进行。</summary>
    public bool IsRefreshing => Volatile.Read(ref _inFlight) > 0;

    /// <summary>是否处于轮询会话中（岛体可见且未被全屏遮挡）。</summary>
    public bool IsActive
    {
        get
        {
            lock (_gate)
            {
                return _session is not null;
            }
        }
    }

    /// <summary>启动调度：先用磁盘缓存预填上次快照，轮询等 <see cref="SetActive"/> 再开始。</summary>
    public void Start()
    {
        if (_disposed)
        {
            return;
        }

        _weather.RestoreFromCache();
        _quota.RestoreFromCache();
        PublishUpdated();
    }

    /// <summary>
    /// 按岛体可见性启停轮询与轮播：隐藏时取消本会话的所有在途请求与定时器，重新可见时恢复。
    /// </summary>
    /// <param name="active">岛体是否应当继续刷新。</param>
    public void SetActive(bool active)
    {
        if (_disposed)
        {
            return;
        }

        CancellationTokenSource? session;
        bool changed;

        lock (_gate)
        {
            changed = active != (_session is not null);
            if (!changed)
            {
                return;
            }

            if (active)
            {
                session = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                _sessionSources.Add(session);
                _session = session;
            }
            else
            {
                session = _session;
                _session = null;
            }
        }

        if (active)
        {
            StartLoops(session!.Token);
            UpdateCarouselTimer();
            PublishUpdated();
            return;
        }

        session?.Cancel();
        _carouselTimer.Stop();

        // 旧循环在取消后自行退出；这里先解除引用，重新可见时才能立刻启动新会话的循环。
        lock (_gate)
        {
            _weatherTask = null;
            _quotaTask = null;
        }
    }

    /// <summary>
    /// 配置变化后重新应用：天气数据源变化时重建服务，补启新打开的胶囊循环，并按新间隔重设轮播计时。
    /// 已经在跑的循环不会被取消，避免设置页连续调参时不断抛取消异常。
    /// </summary>
    public void ApplySettings()
    {
        if (_disposed)
        {
            return;
        }

        string signature = BuildWeatherSignature();
        if (!string.Equals(signature, _weatherSignature, StringComparison.Ordinal))
        {
            _weatherSignature = signature;
            _weather = _composition.CreateWeatherService();
            _weather.RestoreFromCache();
        }

        // 这里不再「先停会话再恢复」：两条循环每轮都会重新读开关与间隔，天气服务也是每次刷新时现取，
        // 取消会话只会白白让在途的 PeriodicTimer 等待抛一批 OperationCanceledException
        // （调试器里表现为满屏「操作已取消」），还会把已经发出的请求作废。
        // 需要补的只有两件事：新打开的胶囊要补上循环，轮播计时按新配置重设。
        _carouselTimer.Interval = CarouselInterval;

        if (IsActive)
        {
            CancellationToken token;
            lock (_gate)
            {
                token = _session is { } session ? session.Token : _lifetime.Token;
            }

            StartLoops(token);
        }

        UpdateCarouselTimer();
        PublishUpdated();
    }

    /// <summary>
    /// 手动刷新全部已开启的胶囊，忽略刷新间隔。供卡片上的刷新按钮使用。
    /// </summary>
    /// <remarks>
    /// 这是用户显式动作，允许每个来源在本轮最多建立一次 CDP 连接；后台错峰轮询走
    /// <see cref="RunAiQuotaLoopAsync"/>，那条路径恒为纯 HTTP，不会弹浏览器授权。
    /// </remarks>
    /// <returns>刷新任务；两个胶囊都关闭时立即完成。</returns>
    public Task RefreshAllAsync()
    {
        if (_disposed)
        {
            return Task.CompletedTask;
        }

        CancellationToken token = _lifetime.Token;
        var tasks = new List<Task>(2);

        if (_settings.Island.WeatherCapsuleEnabled)
        {
            tasks.Add(RefreshWeatherAsync(force: true, token));
        }

        if (_settings.Island.AiQuotaCapsuleEnabled)
        {
            tasks.Add(RefreshAiQuotaAsync(force: true, token));
        }

        return tasks.Count == 0 ? Task.CompletedTask : Task.WhenAll(tasks);
    }

    /// <summary>
    /// 手动刷新天气，忽略刷新间隔。供设置页天气分组的「立即刷新」入口使用。
    /// </summary>
    /// <param name="cancellationToken">调用方取消令牌；窗口关闭时据此放弃在途请求。</param>
    /// <returns>刷新任务。</returns>
    public async Task RefreshWeatherNowAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed || cancellationToken.IsCancellationRequested)
        {
            return;
        }

        // 链接到生命周期令牌：应用退出与窗口关闭两条路径都能取消在途请求。
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
        await RefreshWeatherAsync(force: true, linked.Token).ConfigureAwait(false);
    }

    /// <summary>
    /// 手动刷新单个 AI 来源，用于设置页 Phase 2C 的单源「从浏览器刷新 / 连接」入口。
    /// </summary>
    /// <param name="kind">要刷新的来源。</param>
    /// <param name="cancellationToken">调用方取消令牌；窗口关闭时据此放弃在途连接。</param>
    /// <returns>刷新任务。</returns>
    public async Task RefreshProviderAsync(AiQuotaProviderKind kind, CancellationToken cancellationToken = default)
    {
        if (_disposed || cancellationToken.IsCancellationRequested)
        {
            return;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
        BeginRefresh();
        DateTimeOffset? savedAtBefore = AiQuotaSessionMetadata.TryReadSavedAt(_composition.Secrets, kind);

        try
        {
            IReadOnlyList<AiQuotaSnapshot> snapshots = await _quota
                .RefreshProviderAsync(
                    kind,
                    force: true,
                    allowInteractiveBrowserConnect: true,
                    linked.Token)
                .ConfigureAwait(false);

            LogFailedSnapshots(snapshots, "manual-single", savedAtBefore is DateTimeOffset ts
                ? new Dictionary<AiQuotaProviderKind, DateTimeOffset> { [kind] = ts }
                : null);

            if (snapshots.Count > 0)
            {
                lock (_carouselGate)
                {
                    _carousel.OnProviderRefreshed(_quota.CurrentSnapshots, kind, DateTimeOffset.Now);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 退出或隐藏时的正常取消。
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Debug.WriteLine($"单源额度刷新失败：{ex.Message}");
            _composition.ErrorLog.Append(DateTimeOffset.Now, kind, "manual-single", ex.Message, savedAtBefore);
        }
        finally
        {
            EndRefresh();
            PublishUpdated();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        // 先取消：定时器等待与在途请求都会立即返回，随后循环自然结束。
        _lifetime.Cancel();
        _carouselTimer.Stop();
        _carouselTimer.Tick -= OnCarouselTick;

        lock (_gate)
        {
            _session = null;
            _weatherTask = null;
            _quotaTask = null;
        }

        foreach (CancellationTokenSource source in _sessionSources)
        {
            source.Dispose();
        }

        _sessionSources.Clear();
        _lifetime.Dispose();
    }

    /// <summary>按开关启停两条轮询循环；同一会话内重复调用不会启动第二条。</summary>
    /// <param name="token">本会话的取消令牌。</param>
    private void StartLoops(CancellationToken token)
    {
        if (_settings.Island.WeatherCapsuleEnabled && _weatherTask is not { IsCompleted: false })
        {
            _weatherTask = Task.Run(() => RunWeatherLoopAsync(token), CancellationToken.None);
        }

        if (_settings.Island.AiQuotaCapsuleEnabled && _quotaTask is not { IsCompleted: false })
        {
            _quotaTask = Task.Run(() => RunAiQuotaLoopAsync(token), CancellationToken.None);
        }
    }

    /// <summary>按轮播模式启停 UI 定时器：只有自定义间隔模式才需要外部时钟推进。</summary>
    private void UpdateCarouselTimer()
    {
        if (_disposed || !IsActive)
        {
            _carouselTimer.Stop();
            return;
        }

        bool needsTimer = _settings.Island.AiQuotaCapsuleEnabled
            && _settings.Island.AiQuota.CarouselMode == AiQuotaCarouselMode.Timed;

        _carouselTimer.Interval = CarouselInterval;

        if (needsTimer)
        {
            _carouselTimer.Start();
        }
        else
        {
            _carouselTimer.Stop();
        }
    }

    private async Task RunWeatherLoopAsync(CancellationToken token)
    {
        try
        {
            if (_weather.IsRefreshDue(DateTimeOffset.Now))
            {
                await RefreshWeatherAsync(force: false, token).ConfigureAwait(false);
            }

            using var timer = new PeriodicTimer(WeatherPollInterval);
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                if (!_settings.Island.WeatherCapsuleEnabled || !_weather.IsRefreshDue(DateTimeOffset.Now))
                {
                    continue;
                }

                await RefreshWeatherAsync(force: false, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // 隐藏或退出时的正常取消。
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 后台线程上的未捕获异常会结束进程，这里必须兜住。
            Debug.WriteLine($"天气轮询异常：{ex.Message}");
        }
    }

    private async Task RunAiQuotaLoopAsync(CancellationToken token)
    {
        try
        {
            if (_quota.IsStaggeredDue(DateTimeOffset.Now))
            {
                await RefreshStaggeredAsync(token).ConfigureAwait(false);
            }

            using var timer = new PeriodicTimer(AiPollInterval);
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                if (!_settings.Island.AiQuotaCapsuleEnabled || !_quota.IsStaggeredDue(DateTimeOffset.Now))
                {
                    continue;
                }

                await RefreshStaggeredAsync(token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // 隐藏或退出时的正常取消。
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Debug.WriteLine($"AI 额度轮询异常：{ex.Message}");
        }
    }

    /// <summary>刷新一次天气，任何异常都收敛在这里，不影响轮询循环与界面。</summary>
    /// <param name="force">是否忽略刷新间隔。</param>
    /// <param name="token">取消令牌。</param>
    private async Task RefreshWeatherAsync(bool force, CancellationToken token)
    {
        WeatherCapsuleService service = _weather;
        BeginRefresh();

        try
        {
            await service.RefreshAsync(force, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 取消由调用方决定，不当作失败。
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Debug.WriteLine($"天气刷新失败：{ex.Message}");
        }
        finally
        {
            EndRefresh();
            PublishUpdated();
        }
    }

    /// <summary>错峰刷新队列中的下一个来源，并让轮播切到刚完成刷新的来源。</summary>
    /// <remarks>
    /// 后台路径：服务层创建的采集上下文关闭交互式浏览器连接，来源只能读已保存的会话，
    /// 因此这里无论刷新多少个来源都不会触发浏览器的远程调试授权弹窗。
    /// </remarks>
    /// <param name="token">取消令牌。</param>
    private async Task RefreshStaggeredAsync(CancellationToken token)
    {
        Dictionary<AiQuotaProviderKind, DateTimeOffset> savedAtBefore = CaptureSessionSavedAtMap();

        try
        {
            IReadOnlyList<AiQuotaSnapshot> refreshed = await _quota
                .RefreshNextAsync(token)
                .ConfigureAwait(false);

            LogFailedSnapshots(refreshed, "staggered", savedAtBefore);

            if (refreshed.Count > 0)
            {
                lock (_carouselGate)
                {
                    _carousel.OnProviderRefreshed(_quota.CurrentSnapshots, refreshed[0].Provider, DateTimeOffset.Now);
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Debug.WriteLine($"错峰额度刷新失败：{ex.Message}");
            _composition.ErrorLog.Append(DateTimeOffset.Now, provider: null, "staggered", ex.Message);
        }
    }

    /// <summary>全量刷新 AI 额度（手动刷新入口），单源故障已由服务层隔离。</summary>
    /// <param name="force">是否忽略刷新间隔。</param>
    /// <param name="token">取消令牌。</param>
    private async Task RefreshAiQuotaAsync(bool force, CancellationToken token)
    {
        BeginRefresh();
        Dictionary<AiQuotaProviderKind, DateTimeOffset> savedAtBefore = CaptureSessionSavedAtMap();

        try
        {
            // 手动刷新是显式动作：允许来源各连一次浏览器，与后台轮询的纯 HTTP 路径分开。
            IReadOnlyList<AiQuotaSnapshot> snapshots = await _quota
                .RefreshAsync(force, allowInteractiveBrowserConnect: true, token)
                .ConfigureAwait(false);

            LogFailedSnapshots(snapshots, "manual-all", savedAtBefore);

            lock (_carouselGate)
            {
                _carousel.Tick(_quota.CurrentSnapshots, DateTimeOffset.Now);
            }
        }
        catch (OperationCanceledException)
        {
            // 取消由调用方决定，不当作失败。
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Debug.WriteLine($"AI 额度刷新失败：{ex.Message}");
            _composition.ErrorLog.Append(DateTimeOffset.Now, provider: null, "manual-all", ex.Message);
        }
        finally
        {
            EndRefresh();
            PublishUpdated();
        }
    }

    /// <summary>刷新前采样各网页来源的会话保存时刻，避免失效清槽后丢失会话存活时长。</summary>
    private Dictionary<AiQuotaProviderKind, DateTimeOffset> CaptureSessionSavedAtMap()
    {
        var map = new Dictionary<AiQuotaProviderKind, DateTimeOffset>();

        foreach (AiQuotaProviderKind kind in Enum.GetValues<AiQuotaProviderKind>())
        {
            DateTimeOffset? savedAt = AiQuotaSessionMetadata.TryReadSavedAt(_composition.Secrets, kind);
            if (savedAt is DateTimeOffset ts)
            {
                map[kind] = ts;
            }
        }

        return map;
    }

    /// <summary>将本轮刷新中失败或带错误摘要的快照写入本地错误日志，便于长期观察会话有效期。</summary>
    /// <param name="snapshots">本轮返回的快照。</param>
    /// <param name="trigger">触发路径标识。</param>
    /// <param name="savedAtBefore">刷新前采样到的会话保存时刻。</param>
    private void LogFailedSnapshots(
        IReadOnlyList<AiQuotaSnapshot> snapshots,
        string trigger,
        Dictionary<AiQuotaProviderKind, DateTimeOffset>? savedAtBefore)
    {
        DateTimeOffset now = DateTimeOffset.Now;

        foreach (AiQuotaSnapshot snapshot in snapshots)
        {
            if (snapshot.Succeeded && string.IsNullOrWhiteSpace(snapshot.ErrorMessage))
            {
                continue;
            }

            DateTimeOffset? savedAt = savedAtBefore is not null
                && savedAtBefore.TryGetValue(snapshot.Provider, out DateTimeOffset ts)
                ? ts
                : null;

            string message = !string.IsNullOrWhiteSpace(snapshot.ErrorMessage)
                ? snapshot.ErrorMessage
                : "未知采集失败";

            _composition.ErrorLog.Append(now, snapshot.Provider, trigger, message, savedAt);
        }
    }

    private void OnCarouselTick(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        AiQuotaProviderKind? before;
        AiQuotaProviderKind? after;

        lock (_carouselGate)
        {
            before = _carousel.CurrentProvider;
            _carousel.Tick(_quota.CurrentSnapshots, DateTimeOffset.Now);
            after = _carousel.CurrentProvider;
        }

        if (after != before)
        {
            PublishUpdated();
        }
    }

    private void BeginRefresh()
    {
        if (Interlocked.Increment(ref _inFlight) == 1)
        {
            PublishRefreshState();
        }
    }

    private void EndRefresh()
    {
        if (Interlocked.Decrement(ref _inFlight) == 0)
        {
            PublishRefreshState();
        }
    }

    /// <summary>把「有数据更新」投递到 UI 线程；重复投递由界面按最新快照重绘，不做增量。</summary>
    private void PublishUpdated()
    {
        if (_disposed || _dispatcher.HasShutdownStarted)
        {
            return;
        }

        _dispatcher.BeginInvoke(OnUpdated, DispatcherPriority.Background);
    }

    private void OnUpdated()
    {
        if (_disposed)
        {
            return;
        }

        // 缓存预填或手动全量刷新后，轮播可能还没有当前来源：这里做一次无推进的对齐。
        lock (_carouselGate)
        {
            _carousel.Tick(_quota.CurrentSnapshots, DateTimeOffset.Now);
        }

        Updated?.Invoke(this, EventArgs.Empty);
    }

    private void PublishRefreshState()
    {
        if (_disposed || _dispatcher.HasShutdownStarted)
        {
            return;
        }

        _dispatcher.BeginInvoke(OnRefreshStateChanged, DispatcherPriority.Background);
    }

    private void OnRefreshStateChanged()
    {
        if (!_disposed)
        {
            RefreshStateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>轮播间隔，非法值由配置层裁剪后这里再兜一次底。</summary>
    private TimeSpan CarouselInterval => TimeSpan.FromSeconds(Math.Clamp(
        _settings.Island.AiQuota.CarouselIntervalSeconds,
        AiQuotaSettings.MinCarouselIntervalSeconds,
        AiQuotaSettings.MaxCarouselIntervalSeconds));

    /// <summary>天气服务的重建判据：数据源与专属 Host 共同决定实现类。</summary>
    private string BuildWeatherSignature()
    {
        WeatherSettings weather = _settings.Island.Weather;
        return string.Concat(weather.Provider.ToString(), "|", weather.QWeatherHost);
    }
}
