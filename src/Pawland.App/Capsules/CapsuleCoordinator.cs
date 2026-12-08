using System.Diagnostics;
using System.Windows.Threading;
using Pawland.Core.AiQuota;
using Pawland.Core.AiQuota.Bridge;
using Pawland.Core.Capsules;
using Pawland.Core.Diagnostics;
using Pawland.Core.Location;
using Pawland.Core.Settings;
using Pawland.Core.Weather;

namespace Pawland.App.Capsules;

/// <summary>
/// 信息胶囊的后台调度器（ADR-0007）：天气定时刷新、模型用量错峰轮询与收起态单源轮播。
/// </summary>
/// <remarks>
/// <para>天气与额度各跑一条 <see cref="PeriodicTimer"/> 循环，真正的刷新节奏由服务自身的
/// <c>IsRefreshDue</c> / <c>IsStaggeredDue</c>（含失败退避）决定，改间隔不需要重建定时器。</para>
/// <para>岛体隐藏、全屏避让或应用退出时通过 <see cref="SetActive"/> 取消本轮会话的
/// <see cref="CancellationToken"/> 并停止轮播定时器，重新可见时再恢复，保证空闲零功耗（AGENTS.md）。</para>
/// <para>所有界面通知均调度回 UI 线程；界面按最新快照整体重绘，不做增量更新。</para>
/// </remarks>
internal sealed class CapsuleCoordinator : IDisposable
{
    /// <summary>判定天气「是否到期」的轮询间隔。</summary>
    private static readonly TimeSpan WeatherPollInterval = TimeSpan.FromSeconds(20);

    /// <summary>判定错峰轮询「是否到期」的轮询间隔。</summary>
    private static readonly TimeSpan AiPollInterval = TimeSpan.FromSeconds(15);

    private readonly object _gate = new();

    /// <summary>轮播状态的互斥锁：后台错峰刷新与 UI 定时器都会修改它，必须串行访问。</summary>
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

    /// <summary>最近一次实际拉取天气所用的城市位置键，用于避免城市变化与自身刷新重复出站。</summary>
    private volatile string _refreshingPlaceKey = string.Empty;

    private bool _disposed;

    /// <summary>初始化信息胶囊调度器并启动本地回环桥接监听。</summary>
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

        // 城市变化（自动探测或手动选择）都从这里统一转成一次天气刷新。
        _composition.CurrentPlace.Changed += OnCurrentPlaceChanged;

        // 桥接服务从启动起即保持监听，不随小猫显隐、形态切换或设置窗口开闭而停止，
        // 确保配对与脚本同步在任何形态下均可正常响应（ADR-0008）。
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

    /// <summary>当前天气胶囊服务实例。</summary>
    public WeatherCapsuleService Weather => _weather;

    /// <summary>当前模型用量胶囊服务实例。</summary>
    public AiQuotaCapsuleService Quota => _quota;

    /// <summary>当前城市的唯一真源（ADR-0007）：设置页展示与手动选择都经它读写。</summary>
    /// <remarks><see cref="ICurrentPlaceService.Changed"/> 在后台线程触发，订阅方需自行切回 UI 线程。</remarks>
    public ICurrentPlaceService CurrentPlace => _composition.CurrentPlace;

    /// <summary>
    /// 共享的自动定位服务（ADR-0007）：设置页读取探测状态并触发重新定位。
    /// </summary>
    /// <remarks><see cref="IAutoLocationService.StateChanged"/> 在后台线程触发，订阅方需自行切回 UI 线程。</remarks>
    public IAutoLocationService AutoLocation => _composition.AutoLocation;

    /// <summary>桥接配对认证管理器，供设置页展示配对状态与吊销令牌（ADR-0008）。</summary>
    public QuotaBridgeAuth BridgeAuth => _composition.BridgeAuth;

    /// <summary>当前的本地回环桥接服务；释放后为 <see langword="null"/>。</summary>
    public QuotaBridgeServer? BridgeServer => _bridge;

    /// <summary>本地脚本设置壳页地址，供设置页「脚本设置」入口用默认浏览器打开（ADR-0008）。</summary>
    /// <value>桥接未运行时为 <see langword="null"/>，调用方据此禁用入口。</value>
    public Uri? BridgeSettingsUri => _bridge?.BuildSettingsUri();

    /// <summary>
    /// 生成一枚一次性配对码并返回配对页地址，供设置页「一键配对」用默认浏览器打开。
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
    /// <param name="kind">模型用量来源。</param>
    /// <returns>该来源的快照；从未同步过时为 <see langword="null"/>。</returns>
    public AiQuotaSnapshot? FindSnapshot(AiQuotaProviderKind kind) => _quota.FindSnapshot(kind);

    /// <summary>清除某个来源的本地额度数据，用于设置页「移除账号」后清理缓存。</summary>
    /// <param name="kind">模型用量来源。</param>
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
    /// <remarks>只影响脚本下一次计划下发，不发起任何网络请求；桥接未运行时不执行操作。</remarks>
    public void RequestBridgeRefresh(AiQuotaProviderKind kind) => _bridge?.RequestRefresh(kind);

    /// <summary>
    /// 某个网页源是否仍在等待结果：排在手动队列里，或已派发且尚未回传结果（桥接侧持有租约）。
    /// </summary>
    /// <param name="kind">要查询的来源。</param>
    /// <returns>仍在等待时为 <see langword="true"/>；桥接未运行时为 <see langword="false"/>。</returns>
    public bool IsBridgeRefreshQueued(AiQuotaProviderKind kind) => _bridge?.IsRefreshQueued(kind) ?? false;

    /// <summary>某个网页源是否仍在手动队列中等待脚本下次计划请求取走。</summary>
    /// <param name="kind">要查询的来源。</param>
    /// <returns>仍在待取队列时为 <see langword="true"/>；已派发等待回传结果或桥接未运行时为 <see langword="false"/>。</returns>
    public bool IsBridgeRefreshAwaitingPlan(AiQuotaProviderKind kind) => _bridge?.IsRefreshAwaitingPlan(kind) ?? false;

    /// <summary>清空手动更新队列，供「取消配对」使用：脚本需要重新配对，排队中的任务不再执行。</summary>
    public void ClearBridgeRefreshQueue() => _bridge?.ClearRefreshQueue();

    /// <summary>
    /// 某个来源「已应用结果」的版本号：设置页在点击「立即刷新」时记下它，数字变化即代表数据已更新。
    /// </summary>
    /// <param name="kind">要查询的来源。</param>
    /// <returns>从未应用过结果时为 0。</returns>
    public long GetSyncRevision(AiQuotaProviderKind kind) => _quota.GetSyncRevision(kind);

    /// <summary>收起态模型用量槽位当前展示的快照；没有可用来源时为 <see langword="null"/>。</summary>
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

    /// <summary>是否有正在进行中的主动刷新任务。</summary>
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

        // 这里不中断并重启会话：两条循环每轮都会重读开关与间隔，天气服务也是每次刷新时按需获取，
        // 中断会话只会无谓引发 PeriodicTimer 取消异常，并使已发出的请求作废。
        // 只需要补充启动新开启的模块循环，并按新配置重设轮播计时间隔。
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
    /// 手动刷新全部已开启的模块，忽略刷新间隔。供展开卡片上的刷新按钮使用。
    /// </summary>
    /// <remarks>
    /// 刷新路径仅对主动 HTTP 拉取源（OpenCode Go）发起请求；网页源由篡改猴脚本经桥接推送，
    /// 此处只将其加入桥接手动刷新队列，供已配对脚本在下一轮计划检查时处理。
    /// </remarks>
    /// <returns>刷新任务；两个模块均关闭时立即完成。</returns>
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
            // 网页源仅通过篡改猴脚本同步：将所有已启用的网页源加入手动刷新队列，
            // 供脚本在下一轮计划轮询中按序同步；仅在模型用量模块开启时触发。
            _bridge?.RequestRefresh();
            tasks.Add(RefreshAiQuotaAsync(force: true, token));
        }

        return tasks.Count == 0 ? Task.CompletedTask : Task.WhenAll(tasks);
    }

    /// <summary>
    /// 手动刷新天气，忽略刷新间隔。供设置页天气服务分组的「立即刷新」入口使用。
    /// </summary>
    /// <param name="cancellationToken">调用方取消令牌；窗口关闭时据此放弃在途请求。</param>
    public async Task RefreshWeatherNowAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed || cancellationToken.IsCancellationRequested)
        {
            return;
        }

        // 链接到生命周期令牌：应用退出与窗口关闭两条路径都能取消在途请求。
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
        await RefreshWeatherAsync(force: true, linked.Token).ConfigureAwait(false);
    }

    /// <summary>
    /// 丢弃现有自动定位结果并重新探测，随后立即刷新一次天气。供设置页「重新定位」入口使用。
    /// </summary>
    /// <param name="cancellationToken">调用方取消令牌；窗口关闭时据此放弃在途请求。</param>
    /// <remarks>天气胶囊关闭时直接返回，保持网络静默（ADR-0007）。</remarks>
    public Task ForceRelocateAndRefreshWeatherAsync(CancellationToken cancellationToken = default)
        => ResetWeatherAndRefreshAsync(clearAutoLocation: true, cancellationToken);

    /// <summary>
    /// 凭据变化后作废刷新节拍并立即刷新一次天气，让新保存或已清除的 API Key 立刻生效。
    /// </summary>
    /// <param name="cancellationToken">调用方取消令牌；窗口关闭时据此放弃在途请求。</param>
    /// <remarks>不重新定位：凭据变更不影响当前城市。天气胶囊关闭时直接返回。</remarks>
    public Task RefreshWeatherAfterCredentialChangeAsync(CancellationToken cancellationToken = default)
        => ResetWeatherAndRefreshAsync(clearAutoLocation: false, cancellationToken);

    /// <summary>
    /// 手动刷新单个模型用量来源，供设置页卡片上的「立即刷新」使用。
    /// </summary>
    /// <param name="kind">要刷新的来源。</param>
    /// <param name="cancellationToken">调用方取消令牌；窗口关闭时据此放弃在途请求。</param>
    /// <remarks>
    /// 网页源不发 HTTP 请求：只把该来源加入桥接服务的手动更新队列，等篡改猴脚本下一次计划请求来取。
    /// 主动拉取源（OpenCode Go）正常执行一次强制刷新。
    /// </remarks>
    public async Task RefreshProviderAsync(AiQuotaProviderKind kind, CancellationToken cancellationToken = default)
    {
        if (_disposed || cancellationToken.IsCancellationRequested)
        {
            return;
        }

        // 网页源仅通过篡改猴脚本同步：加入手动更新队列后直接返回，不发起无效的 HTTP 请求，
        // 避免空采集结果覆盖脚本刚推送的快照。
        if (!_quota.UsesHttpPull(kind))
        {
            _bridge?.RequestRefresh(kind);
            PublishUpdated();
            return;
        }

        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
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

        // 城市可能由后台探测写入：先退订，避免释放后仍有回调触发刷新。
        _composition.CurrentPlace.Changed -= OnCurrentPlaceChanged;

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

    /// <summary>把城市来源转成日志用的短标签。</summary>
    /// <param name="origin">城市来源。</param>
    /// <returns>中文短标签。</returns>
    private static string DescribeOrigin(PlaceOrigin origin) => origin switch
    {
        PlaceOrigin.Auto => "自动定位",
        PlaceOrigin.Manual => "手动选择",
        _ => "未确定",
    };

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
    /// <remarks>自动定位方式下先确保城市可用，天气服务只负责按当前城市拉取数据。</remarks>
    private async Task RefreshWeatherAsync(bool force, CancellationToken token)
    {
        WeatherCapsuleService service = _weather;
        BeginRefresh();

        try
        {
            await EnsureAutoLocationAsync(token).ConfigureAwait(false);

            // 记录本轮按哪座城市拉取，供城市变化回调判断是否需要再来一轮。
            _refreshingPlaceKey = _composition.CurrentPlace.Current?.LocationKey ?? string.Empty;
            WeatherSnapshot snapshot = await service.RefreshAsync(force, token).ConfigureAwait(false);

            Diagnostics.Write(
                DateTimeOffset.Now,
                snapshot.IsStale || snapshot.ErrorMessage is not null ? LogLevel.Warning : LogLevel.Information,
                "weather/refresh",
                string.Concat(
                    "城市 ",
                    string.IsNullOrWhiteSpace(snapshot.CityName) ? "未确定" : snapshot.CityName,
                    "，",
                    snapshot.IsStale ? "采用缓存" : "已更新",
                    snapshot.ErrorMessage is null ? string.Empty : string.Concat("，原因：", snapshot.ErrorMessage)));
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

    /// <summary>作废刷新节拍后立即刷新一次天气，供重新定位与凭据变化共用。</summary>
    /// <param name="clearAutoLocation">是否同时让自动定位结果失效并触发重新探测。</param>
    /// <param name="cancellationToken">调用方取消令牌。</param>
    /// <remarks>天气胶囊关闭时直接返回，不发起任何定位或天气请求（ADR-0007）。</remarks>
    private async Task ResetWeatherAndRefreshAsync(bool clearAutoLocation, CancellationToken cancellationToken)
    {
        if (_disposed || cancellationToken.IsCancellationRequested || !_settings.Island.WeatherCapsuleEnabled)
        {
            return;
        }

        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);

        if (clearAutoLocation)
        {
            _composition.AutoLocation.Reset();
        }

        // 先作废节拍再刷新，使「当前数据」立即反映新城市。
        _weather.ResetSchedule();
        await RefreshWeatherAsync(force: true, linked.Token).ConfigureAwait(false);
    }

    /// <summary>城市变化后刷新天气：天气关闭或调度器已释放时不发起任何请求。</summary>
    /// <remarks>城市可能由后台探测写入，这里切回界面线程再刷新。</remarks>
    private void OnCurrentPlaceChanged(object? sender, EventArgs e)
    {
        if (_disposed || _dispatcher.HasShutdownStarted)
        {
            return;
        }

        _dispatcher.BeginInvoke(
            new Action(() =>
            {
                if (_disposed || !_settings.Island.WeatherCapsuleEnabled)
                {
                    return;
                }

                CancellationToken token;
                lock (_gate)
                {
                    token = _session is { } session ? session.Token : _lifetime.Token;
                }

                // 未激活时同样作废节拍，避免重新激活后仍按旧城市展示。
                _weather.ResetSchedule();

                if (!IsActive)
                {
                    return;
                }

                // 本轮刷新已经用上了这座城市（例如刚由自动探测写回）时不重复拉取。
                string placeKey = _composition.CurrentPlace.Current?.LocationKey ?? string.Empty;
                if (_inFlight > 0 && string.Equals(_refreshingPlaceKey, placeKey, StringComparison.Ordinal))
                {
                    return;
                }

                _ = RefreshWeatherAsync(force: true, token);
            }),
            DispatcherPriority.Background);
    }

    /// <summary>自动定位方式下确保当前城市可用；其余方式与关闭状态直接返回。</summary>
    /// <param name="token">本会话取消令牌。</param>
    private async Task EnsureAutoLocationAsync(CancellationToken token)
    {
        if (!_settings.Island.WeatherCapsuleEnabled
            || _settings.Island.Weather.LocationMode != WeatherLocationMode.Auto)
        {
            return;
        }

        ICurrentPlaceService places = _composition.CurrentPlace;
        string scope = "location/probe";
        Diagnostics.Write(
            DateTimeOffset.Now,
            LogLevel.Information,
            scope,
            string.Concat(
                "开始探测：当前城市 ",
                places.Current?.FullName ?? "无",
                "（",
                DescribeOrigin(places.Origin),
                places.IsStale ? "，已过期" : string.Empty,
                "）"));

        try
        {
            LocationPlace? place = await _composition.AutoLocation
                .EnsureLocatedAsync(force: false, token)
                .ConfigureAwait(false);

            Diagnostics.Write(
                DateTimeOffset.Now,
                place is null ? LogLevel.Warning : LogLevel.Information,
                scope,
                place is null
                    ? "探测失败，保留当前城市"
                    : string.Concat("探测完成：", place.FullName, "（", place.LocationKey, "）"));
        }
        catch (OperationCanceledException)
        {
            // 隐藏或退出时的正常取消。
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Diagnostics.Write(DateTimeOffset.Now, LogLevel.Warning, "location/probe", ex);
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

                PublishUpdated();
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

    /// <summary>全量刷新模型用量里可主动拉取的来源（手动刷新入口），单源故障已由服务层隔离。</summary>
    /// <param name="force">是否忽略刷新间隔。</param>
    /// <param name="token">取消令牌。</param>
    private async Task RefreshAiQuotaAsync(bool force, CancellationToken token)
    {
        BeginRefresh();

        try
        {
            // 只对主动 HTTP 拉取源发请求；网页源由篡改猴脚本推送，此处不触发同步。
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
                ? "未知同步失败"
                : snapshot.ErrorMessage;

            Diagnostics.Write(now, LogLevel.Warning, string.Concat(scope, "/", snapshot.Provider), message);
        }
    }

    /// <summary>
    /// 脚本推来一份新快照后立即对齐轮播并在 UI 线程重绘灵动岛与设置页。
    /// </summary>
    /// <param name="sender">桥接服务。</param>
    /// <param name="e">本次生效的快照与运行态。</param>
    /// <remarks>处理器运行在桥接服务的连接线程上，因此仅更新轮播状态，界面通知统一调用 <see cref="PublishUpdated"/>。</remarks>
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
    /// 按新端口重建桥接服务：先停止旧监听再绑定新端口，避免两个实例争用同一个端口。
    /// </summary>
    /// <remarks>
    /// 只有设置页改端口这一条路径会走到这里，为一次明确的用户操作；旧实例必须同步释放，
    /// 否则端口可能尚未释放就尝试绑定新监听。这里的等待上限是单连接 5 秒超时，不会无限等待。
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

        QuotaBridgeServer replacement = _composition.CreateBridgeServer(_quota);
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

        // 缓存预填或手动全量刷新后，轮播可能尚未确定当前来源：这里做一次无推进的对齐。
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
