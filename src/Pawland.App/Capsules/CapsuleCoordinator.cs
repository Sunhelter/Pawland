using System.Diagnostics;
using System.Windows.Threading;
using Pawland.Core.AiQuota;
using Pawland.Core.AiQuota.Bridge;
using Pawland.Core.Capsules;
using Pawland.Core.Diagnostics;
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
    private QuotaBridgeServer? _bridge;
    private string _weatherSignature;
    private int _bridgePort;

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

        // 桥接服务从启动起就监听，不随小猫隐藏、吸附成岛或设置窗口开关而停：
        // 配对与脚本同步在任何形态下都要能用（ADR-0008）。
        _bridgePort = settings.Island.AiQuota.BridgePort;
        _bridge = composition.CreateBridgeServer(_quota);
        _bridge.SnapshotIngested += OnBridgeSnapshotIngested;
        _bridge.Paired += OnBridgePaired;
        _bridge.PlanChecked += OnBridgePlanChecked;
        _bridge.Start();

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

    public WeatherCapsuleService Weather => _weather;

    public AiQuotaCapsuleService Quota => _quota;

    /// <summary>桥接配对状态机，供设置页展示配对与吊销令牌（ADR-0008）。</summary>
    public QuotaBridgeAuth BridgeAuth => _composition.BridgeAuth;

    /// <summary>当前的本地回环桥接服务；释放后为 <see langword="null"/>。</summary>
    public QuotaBridgeServer? BridgeServer => _bridge;

    /// <summary>本地脚本设置壳页地址，供设置页「脚本设置」入口用默认浏览器打开（ADR-0008 演进）。</summary>
    /// <returns>桥接未运行时为 <see langword="null"/>，调用方据此禁用入口。</returns>
    public Uri? BridgeSettingsUri => _bridge?.BuildSettingsUri();

    /// <summary>
    /// 生成一枚一次性配对码并返回配对页地址，供设置页「一键配对脚本」直接用默认浏览器打开。
    /// </summary>
    /// <returns>配对页地址；桥接服务未运行（例如端口被占用）时为 <see langword="null"/>。</returns>
    /// <remarks>配对码 120 秒有效、单次使用即作废；重复调用会覆盖尚未使用的旧码。</remarks>
    public Uri? IssueBridgePairingUri()
    {
        if (_bridge is not QuotaBridgeServer bridge || !bridge.IsRunning)
        {
            return null;
        }

        string code = BridgeAuth.IssuePairingCode(QuotaBridgeAuth.DefaultPairingCodeLifetime);

        return new Uri(string.Concat(
            "http://127.0.0.1:",
            bridge.BoundPort.ToString(System.Globalization.CultureInfo.InvariantCulture),
            QuotaBridgeServer.PairPagePath,
            "?code=",
            code));
    }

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

    /// <summary>
    /// 取某个来源的当前快照，不论开关状态。设置页在开关关闭后仍按过期样式展示上次数据。
    /// </summary>
    /// <param name="kind">AI 额度来源。</param>
    /// <returns>该来源的快照；从未采集过时为 <see langword="null"/>。</returns>
    public AiQuotaSnapshot? FindSnapshot(AiQuotaProviderKind kind) => _quota.FindSnapshot(kind);

    /// <summary>丢弃某个来源的本地额度数据，用于设置页「移除账号」后清除该账号。</summary>
    /// <param name="kind">AI 额度来源。</param>
    public void ForgetProvider(AiQuotaProviderKind kind)
    {
        if (_disposed)
        {
            return;
        }

        _quota.Forget(kind);
        PublishUpdated();
    }

    /// <summary>
    /// 把某个网页源加入手动更新队列，让已配对的篡改猴脚本在下一次计划请求里带上它。
    /// </summary>
    /// <param name="kind">要同步的来源。</param>
    /// <remarks>只影响脚本下一次计划下发，不发起任何网络请求；桥接未运行时什么也不做。</remarks>
    public void RequestBridgeRefresh(AiQuotaProviderKind kind) => _bridge?.RequestRefresh(kind);

    /// <summary>
    /// 某个网页源是否还在等结果：排在手动队列里，或刚派发出去还没回包（桥接侧有租约）。
    /// </summary>
    /// <param name="kind">要查询的来源。</param>
    /// <returns>仍在等待时为 <see langword="true"/>；桥接未运行时为 <see langword="false"/>。</returns>
    public bool IsBridgeRefreshQueued(AiQuotaProviderKind kind) => _bridge?.IsRefreshQueued(kind) ?? false;

    /// <summary>某个网页源是否仍在手动队列中等待脚本下次计划请求取走。</summary>
    /// <param name="kind">要查询的来源。</param>
    /// <returns>仍在待取队列时为 <see langword="true"/>；已派发等待回包或桥接未运行时为 <see langword="false"/>。</returns>
    public bool IsBridgeRefreshAwaitingPlan(AiQuotaProviderKind kind) => _bridge?.IsRefreshAwaitingPlan(kind) ?? false;

    /// <summary>清空手动更新队列，供「重置配对」使用：脚本需要重新配对，排队中的任务不会再被执行。</summary>
    public void ClearBridgeRefreshQueue() => _bridge?.ClearRefreshQueue();

    /// <summary>
    /// 某个来源「已应用结果」的版本号：设置页在点击「立即刷新」时记下它，数字变化即代表数据已更新。
    /// </summary>
    /// <param name="kind">要查询的来源。</param>
    /// <returns>从未应用过结果时为 0。</returns>
    public long GetSyncRevision(AiQuotaProviderKind kind) => _quota.GetSyncRevision(kind);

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

    /// <summary>应用级日志：被捕获后不再上抛的异常在这里留痕，外壳与调度器共用同一份。</summary>
    public Log Diagnostics => _composition.Diagnostics;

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

        // 桥接端口变化要重建监听：旧端口的监听必须先停，否则新服务会因独占绑定失败。
        if (_settings.Island.AiQuota.BridgePort != _bridgePort)
        {
            RebuildBridgeServer();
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
    /// 刷新路径只对主动 HTTP 拉取源（OpenCode Go）发请求；网页源由篡改猴脚本经桥接推送，
    /// 这里只给桥接下发「立即到期」，让已配对的脚本在下一轮计划里补刷。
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
            // 网页源唯一的刷新通道是篡改猴脚本：这里把所有已启用的网页源都标记为立即到期，
            // 脚本在下一轮计划轮询里按队首顺序补刷。只随 AI 胶囊开关走：只开天气时不该标记额度来源。
            _bridge?.RequestRefresh();
            tasks.Add(RefreshAiQuotaAsync(force: true, token));
        }

        return tasks.Count == 0 ? Task.CompletedTask : Task.WhenAll(tasks);
    }

    /// <summary>
    /// 手动刷新天气，忽略刷新间隔。供设置页天气分组的「立即刷新」入口使用。
    /// </summary>
    /// <param name="cancellationToken">调用方取消令牌；窗口关闭时据此放弃在途请求。</param>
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
    /// 手动刷新单个 AI 来源，供设置页卡片上的「立即刷新」使用。
    /// </summary>
    /// <param name="kind">要刷新的来源。</param>
    /// <param name="cancellationToken">调用方取消令牌；窗口关闭时据此放弃在途请求。</param>
    /// <remarks>
    /// 网页源不发 HTTP：只把该来源排进桥接服务的手动更新队列，等篡改猴脚本下一次计划请求来取。
    /// 主动拉取源（OpenCode Go）照常走一次强制刷新。
    /// </remarks>
    public async Task RefreshProviderAsync(AiQuotaProviderKind kind, CancellationToken cancellationToken = default)
    {
        if (_disposed || cancellationToken.IsCancellationRequested)
        {
            return;
        }

        // 网页源只有篡改猴脚本这一条通道：排进手动更新队列后直接返回，不发无效的 HTTP 请求，
        // 也就不会用一次空采集覆盖脚本刚推来的快照。
        if (!_quota.UsesHttpPull(kind))
        {
            _bridge?.RequestRefresh(kind);
            PublishUpdated();
            return;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
        BeginRefresh();

        try
        {
            IReadOnlyList<AiQuotaSnapshot> snapshots = await _quota
                .RefreshProviderAsync(kind, force: true, linked.Token)
                .ConfigureAwait(false);

            LogFailedSnapshots(snapshots, "quota/manual-single");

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
            Diagnostics.Write(DateTimeOffset.Now, LogLevel.Warning, $"quota/manual-single/{kind}", ex);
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

        // 桥接服务与脚本的请求线程独立于 UI：先解绑事件再把释放交给后台线程，
        // 避免 StopAsync 在 UI 线程上等待在途连接时把窗口关闭卡住。
        QuotaBridgeServer? bridge = _bridge;
        _bridge = null;
        if (bridge is not null)
        {
            bridge.SnapshotIngested -= OnBridgeSnapshotIngested;
            bridge.Paired -= OnBridgePaired;
            bridge.PlanChecked -= OnBridgePlanChecked;
            _ = Task.Run(() => DisposeBridgeServer(bridge));
        }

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

            if (token.IsCancellationRequested)
            {
                return;
            }

            using var timer = new PeriodicTimer(WeatherPollInterval);
            using CancellationTokenRegistration _ = token.Register(
                static state => ((PeriodicTimer)state!).Dispose(),
                timer);

            while (await timer.WaitForNextTickAsync(CancellationToken.None).ConfigureAwait(false))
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
            // 后台线程上的未捕获异常会结束进程，因此统一在这里收敛。
            Diagnostics.Write(DateTimeOffset.Now, LogLevel.Error, "weather/loop", ex);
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

            if (token.IsCancellationRequested)
            {
                return;
            }

            using var timer = new PeriodicTimer(AiPollInterval);
            using CancellationTokenRegistration _ = token.Register(
                static state => ((PeriodicTimer)state!).Dispose(),
                timer);

            while (await timer.WaitForNextTickAsync(CancellationToken.None).ConfigureAwait(false))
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
            Diagnostics.Write(DateTimeOffset.Now, LogLevel.Error, "quota/loop", ex);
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
            Diagnostics.Write(DateTimeOffset.Now, LogLevel.Error, "weather/refresh", ex);
        }
        finally
        {
            EndRefresh();
            PublishUpdated();
        }
    }

    /// <summary>错峰刷新队列中的下一个来源，并让轮播切到刚完成刷新的来源。</summary>
    /// <remarks>队列只排主动拉取源，网页源的数据由篡改猴脚本的推送计划驱动。</remarks>
    private async Task RefreshStaggeredAsync(CancellationToken token)
    {
        try
        {
            IReadOnlyList<AiQuotaSnapshot> refreshed = await _quota
                .RefreshNextAsync(token)
                .ConfigureAwait(false);

            LogFailedSnapshots(refreshed, "quota/staggered");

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
            Diagnostics.Write(DateTimeOffset.Now, LogLevel.Warning, "quota/staggered", ex);
        }
    }

    /// <summary>全量刷新 AI 额度里可主动拉取的来源（手动刷新入口），单源故障已由服务层隔离。</summary>
    /// <param name="force">是否忽略刷新间隔。</param>
    /// <param name="token">取消令牌。</param>
    private async Task RefreshAiQuotaAsync(bool force, CancellationToken token)
    {
        BeginRefresh();

        try
        {
            // 只对主动 HTTP 拉取源发请求；网页源由篡改猴脚本推送，不在这里刷。
            IReadOnlyList<AiQuotaSnapshot> snapshots = await _quota
                .RefreshAsync(force, token)
                .ConfigureAwait(false);

            LogFailedSnapshots(snapshots, "quota/manual-all");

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
            Diagnostics.Write(DateTimeOffset.Now, LogLevel.Warning, "quota/manual-all", ex);
        }
        finally
        {
            EndRefresh();
            PublishUpdated();
        }
    }

    /// <summary>单源采集失败按 Warning 记录，作用域带来源名便于筛选。</summary>
    private void LogFailedSnapshots(IReadOnlyList<AiQuotaSnapshot> snapshots, string scope)
    {
        DateTimeOffset now = DateTimeOffset.Now;

        foreach (AiQuotaSnapshot snapshot in snapshots)
        {
            if (snapshot.Succeeded && string.IsNullOrWhiteSpace(snapshot.ErrorMessage))
            {
                continue;
            }

            string message = string.IsNullOrWhiteSpace(snapshot.ErrorMessage)
                ? "未知采集失败"
                : snapshot.ErrorMessage;

            Diagnostics.Write(now, LogLevel.Warning, string.Concat(scope, "/", snapshot.Provider), message);
        }
    }

    /// <summary>
    /// 脚本推来一份新快照后立即对齐轮播并在 UI 线程重绘灵动岛与设置页。
    /// </summary>
    /// <param name="sender">桥接服务。</param>
    /// <param name="e">本次生效的快照与运行态。</param>
    /// <remarks>处理器跑在桥接服务的连接线程上，因此只碰轮播状态机，界面通知统一走 <see cref="PublishUpdated"/>。</remarks>
    private void OnBridgeSnapshotIngested(object? sender, QuotaBridgeSnapshotEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        lock (_carouselGate)
        {
            _carousel.OnProviderRefreshed(_quota.CurrentSnapshots, e.Snapshot.Provider, DateTimeOffset.Now);
        }

        PublishUpdated();
    }

    /// <summary>脚本完成配对后把界面刷新一次，让设置页的「未配对」立刻变成「已配对」。</summary>
    /// <param name="sender">桥接服务。</param>
    /// <param name="e">事件参数。</param>
    private void OnBridgePaired(object? sender, EventArgs e)
    {
        if (!_disposed)
        {
            PublishUpdated();
        }
    }

    /// <summary>脚本完成计划检查后通知界面刷新状态行与排队倒计时。</summary>
    private void OnBridgePlanChecked(object? sender, EventArgs e)
    {
        if (!_disposed)
        {
            PublishUpdated();
        }
    }

    /// <summary>
    /// 按新端口重建桥接服务：先彻底停掉旧监听再绑定新端口，避免两个实例抢同一个端口。
    /// </summary>
    /// <remarks>
    /// 只有设置页改端口这一条路径会走到这里，为一次明确的用户操作；旧实例必须同步释放，
    /// 否则端口可能还没放开就尝试绑定新监听。这里的等待上限是单连接 5 秒超时，不会无限卡住。
    /// </remarks>
    private void RebuildBridgeServer()
    {
        int port = _settings.Island.AiQuota.BridgePort;
        QuotaBridgeServer? previous = _bridge;

        _bridge = null;
        if (previous is not null)
        {
            previous.SnapshotIngested -= OnBridgeSnapshotIngested;
            previous.Paired -= OnBridgePaired;
            previous.PlanChecked -= OnBridgePlanChecked;
            DisposeBridgeServer(previous);
        }

        _bridgePort = port;

        if (_disposed)
        {
            return;
        }

        var replacement = _composition.CreateBridgeServer(_quota);
        replacement.SnapshotIngested += OnBridgeSnapshotIngested;
        replacement.Paired += OnBridgePaired;
        replacement.PlanChecked += OnBridgePlanChecked;

        // 绑定失败由服务自身记 Warning 并暴露 FailureReason，这里不重复记日志，也不阻断设置流程。
        replacement.Start();
        _bridge = replacement;
    }

    /// <summary>释放一个桥接服务；失败只记日志，不影响宿主退出或重建。</summary>
    /// <param name="bridge">要释放的服务。</param>
    private void DisposeBridgeServer(QuotaBridgeServer bridge)
    {
        try
        {
            bridge.Dispose();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Diagnostics.Write(DateTimeOffset.Now, LogLevel.Warning, "quota/bridge/dispose", ex);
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

    /// <summary>轮播间隔，非法值由配置层裁剪，这里再做一次区间限制。</summary>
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
