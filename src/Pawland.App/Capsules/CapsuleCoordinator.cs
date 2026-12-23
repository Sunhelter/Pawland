using System.Globalization;
using System.Windows.Threading;
using Pawland.Core.AiQuota;
using Pawland.Core.AiQuota.Bridge;
using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;
using Pawland.Core.Diagnostics;
using Pawland.Core.Location;
using Pawland.Core.Settings;
using Pawland.Core.Weather;

namespace Pawland.App.Capsules;

/// <summary>
/// 胶囊调度器
/// </summary>
internal sealed class CapsuleCoordinator : IDisposable
{
    // 统一节拍只判到期，具体刷新节奏由各服务决定。
    private static readonly TimeSpan PollTickInterval = TimeSpan.FromSeconds(15);

    // 轮播状态由后台刷新与 UI 定时器共同修改。
    private readonly object _carouselGate = new();

    private readonly PawlandSettings _settings;
    private readonly CapsuleComposition _composition;
    private readonly Dispatcher _dispatcher;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly PeriodicPollScheduler _pollScheduler;
    private readonly PeriodicPollScheduler _quotaScheduler;

    private readonly AiQuotaCarouselState _carousel;
    private readonly DispatcherTimer _carouselTimer;

    private WeatherCapsuleService _weather;
    private AiQuotaCapsuleService _quota;
    private QuotaBridgeServer? _bridge;
    private string _weatherSignature;
    private int _bridgePort;

    private volatile bool _active;
    private int _inFlight;

    // 上一轮拉取所用的城市位置键。
    private volatile string _refreshingPlaceKey = string.Empty;

    private int _suppressNextAccountsSyncedPublish;
    private bool _disposed;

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

        _pollScheduler = new PeriodicPollScheduler(
            PollTickInterval,
            (name, ex) => Diagnostics.Write(DateTimeOffset.Now, LogLevel.Error, name, ex));
        _pollScheduler.Register(
            "weather/loop",
            () => _settings.Island.Weather.Enabled,
            () => _weather.IsRefreshDue(DateTimeOffset.Now),
            token => RefreshWeatherAsync(force: false, token));

        // 额度统一队列与桥接服务同生命周期，不随岛体显隐暂停；无直连来源或总开关关闭时自动停表。
        _quotaScheduler = new PeriodicPollScheduler(
            PollTickInterval,
            (name, ex) => Diagnostics.Write(DateTimeOffset.Now, LogLevel.Error, name, ex));
        _quotaScheduler.Register(
            "quota/loop",
            () => _settings.Island.AiQuota.Enabled && _quota.HasRefreshableEntries(),
            () => _quota.SyncQueue.HasPendingWork(
                AiQuotaProviderTransport.HttpPull,
                DateTimeOffset.Now,
                yieldToOtherTransport: IsBridgeClientOnline(DateTimeOffset.Now)),
            token => ProcessHttpPullQueueAsync(trackGlobalRefresh: false, token));

        // 城市变化统一转成一次天气刷新。
        _composition.CurrentPlace.Changed += OnCurrentPlaceChanged;

        // 桥接从启动起常驻监听，不随显隐与形态切换停止。
        _bridgePort = settings.Island.AiQuota.BridgePort;
        _bridge = composition.CreateBridgeServer(_quota, SyncBridgeAccountsOnUiThread, ShouldYieldBridgeToHttpPull);
        _bridge.SnapshotIngested += OnBridgeSnapshotIngested;
        _bridge.Paired += OnBridgeStateChanged;
        _bridge.PlanChecked += OnBridgeStateChanged;
        _bridge.AccountsSynced += OnBridgeAccountsSynced;
        _bridge.Start();

        _carouselTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = CarouselInterval,
        };
        _carouselTimer.Tick += OnCarouselTick;
    }

    public event EventHandler? Updated;

    public event EventHandler? RefreshStateChanged;

    public WeatherCapsuleService Weather => _weather;

    public AiQuotaCapsuleService Quota => _quota;

    // 两个 Changed 事件都在后台线程触发。
    public ICurrentPlaceService CurrentPlace => _composition.CurrentPlace;

    public IAutoLocationService AutoLocation => _composition.AutoLocation;

    public QuotaBridgeAuth BridgeAuth => _composition.BridgeAuth;

    public QuotaBridgeServer? BridgeServer => _bridge;

    public Uri? BridgeSettingsUri => _bridge?.BuildSettingsUri();

    public QuotaEntryKey? CurrentEntryKey
    {
        get
        {
            lock (_carouselGate)
            {
                return _carousel.CurrentEntry;
            }
        }
    }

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

    public AiQuotaSnapshot? CurrentAiSnapshot
        => CurrentEntryKey is QuotaEntryKey entry
            ? _quota.IslandVisibleSnapshots.FirstOrDefault(snapshot => snapshot.EntryKey == entry)
            : null;

    public WeatherSnapshot? CurrentWeather => _weather.Current;

    public AvatarCacheService Avatars => _composition.Avatars;

    public IReadOnlyList<AiQuotaSnapshot> CurrentSnapshots => _quota.CurrentSnapshots;

    public IReadOnlyList<AiQuotaSnapshot> IslandVisibleSnapshots => _quota.IslandVisibleSnapshots;

    public Log Diagnostics => _composition.Diagnostics;

    public bool IsRefreshing => Volatile.Read(ref _inFlight) > 0;

    public bool IsActive => _active;

    // 配置层已裁剪，这里再限制区间。
    private TimeSpan CarouselInterval => TimeSpan.FromSeconds(Math.Clamp(
        _settings.Island.AiQuota.CarouselIntervalSeconds,
        AiQuotaSettings.MinCarouselIntervalSeconds,
        AiQuotaSettings.MaxCarouselIntervalSeconds));

    /// <summary>
    /// 预填缓存并启动调度
    /// </summary>
    public void Start()
    {
        if (_disposed)
        {
            return;
        }

        _weather.RestoreFromCache();
        _quota.RestoreFromCache();
        _quotaScheduler.SyncState(true);
        PublishUpdated();
    }

    /// <summary>
    /// 按岛体可见性启停轮询
    /// </summary>
    public void SetActive(bool active)
    {
        if (_disposed || active == _active)
        {
            return;
        }

        _active = active;
        _pollScheduler.SyncState(active);

        if (Diagnostics.IsEnabled(LogLevel.Debug))
        {
            Diagnostics.Write(
                DateTimeOffset.Now,
                LogLevel.Debug,
                "capsule/sync",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"SetActive active={active} weatherEnabled={_settings.Island.Weather.Enabled} quotaEnabled={_settings.Island.AiQuota.Enabled} directHttpTargets={_quota.HasRefreshableEntries()} schedulerRunning={_pollScheduler.IsRunning}"));
        }

        if (active)
        {
            UpdateCarouselTimer();
            PublishUpdated();
            return;
        }

        _carouselTimer.Stop();
    }

    /// <summary>
    /// 配置变化后重新应用
    /// </summary>
    public void ApplySettings()
    {
        if (_disposed)
        {
            return;
        }

        bool weatherRebuilt = false;
        string signature = BuildWeatherSignature();
        if (!string.Equals(signature, _weatherSignature, StringComparison.Ordinal))
        {
            _weatherSignature = signature;
            _weather = _composition.CreateWeatherService();
            _weather.RestoreFromCache();
            weatherRebuilt = true;
        }

        // 端口变化先停旧监听，否则新服务绑定失败。
        bool bridgeRebuilt = false;
        if (_settings.Island.AiQuota.BridgePort != _bridgePort)
        {
            RebuildBridgeServer();
            bridgeRebuilt = true;
        }

        _carouselTimer.Interval = CarouselInterval;
        _pollScheduler.SyncState(_active);
        _quotaScheduler.SyncState(true);

        if (Diagnostics.IsEnabled(LogLevel.Debug))
        {
            Diagnostics.Write(
                DateTimeOffset.Now,
                LogLevel.Debug,
                "capsule/sync",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"ApplySettings active={_active} weatherRebuilt={weatherRebuilt} bridgeRebuilt={bridgeRebuilt} weatherEnabled={_settings.Island.Weather.Enabled} quotaEnabled={_settings.Island.AiQuota.Enabled} directHttpTargets={_quota.HasRefreshableEntries()} schedulerRunning={_pollScheduler.IsRunning} quotaSchedulerRunning={_quotaScheduler.IsRunning}"));
        }

        UpdateCarouselTimer();
        PublishUpdated();
    }

    /// <summary>
    /// 手动刷新全部已开启模块
    /// </summary>
    public Task RefreshAllAsync()
    {
        if (_disposed)
        {
            return Task.CompletedTask;
        }

        bool hasDirectHttpTargets = _quota.HasRefreshableEntries();

        if (Diagnostics.IsEnabled(LogLevel.Debug))
        {
            Diagnostics.Write(
                DateTimeOffset.Now,
                LogLevel.Debug,
                "capsule/sync",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"RefreshAllAsync weather={_settings.Island.Weather.Enabled} quota={_settings.Island.AiQuota.Enabled} directHttpTargets={hasDirectHttpTargets} schedulerRunning={_pollScheduler.IsRunning} bridgeRunning={_bridge is { IsRunning: true }}"));
        }

        CancellationToken token = _lifetime.Token;
        var tasks = new List<Task>(2);

        if (_settings.Island.Weather.Enabled)
        {
            tasks.Add(RefreshWeatherAsync(force: true, token));
        }

        if (_settings.Island.AiQuota.Enabled)
        {
            _quota.SyncQueue.EnqueueManualAll();

            if (hasDirectHttpTargets)
            {
                tasks.Add(ProcessHttpPullQueueAsync(trackGlobalRefresh: true, token));
            }
        }

        return tasks.Count == 0 ? Task.CompletedTask : Task.WhenAll(tasks);
    }

    public async Task RefreshWeatherNowAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed || cancellationToken.IsCancellationRequested)
        {
            return;
        }

        // 同时链接生命周期令牌，退出与关窗都能取消。
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
        await RefreshWeatherAsync(force: true, linked.Token).ConfigureAwait(false);
    }

    /// <summary>
    /// 重新定位并刷新天气
    /// </summary>
    public Task ForceRelocateAndRefreshWeatherAsync(CancellationToken cancellationToken = default)
        => ResetWeatherAndRefreshAsync(clearAutoLocation: true, cancellationToken);

    /// <summary>
    /// 凭据变化后刷新天气
    /// </summary>
    public Task RefreshWeatherAfterCredentialChangeAsync(CancellationToken cancellationToken = default)
        => ResetWeatherAndRefreshAsync(clearAutoLocation: false, cancellationToken);

    /// <summary>
    /// 手动刷新单个条目
    /// </summary>
    public async Task RefreshEntryAsync(QuotaEntryKey key, CancellationToken cancellationToken = default)
    {
        if (_disposed || cancellationToken.IsCancellationRequested || !Enum.IsDefined(key.Provider))
        {
            return;
        }

        QuotaEntryKey normalized = QuotaEntryKey.Create(key.AccountId, key.Provider);
        bool usesHttpPull = _quota.UsesHttpPull(normalized.Provider);

        if (Diagnostics.IsEnabled(LogLevel.Debug))
        {
            Diagnostics.Write(
                DateTimeOffset.Now,
                LogLevel.Debug,
                "quota/sync",
                usesHttpPull
                    ? string.Create(
                        CultureInfo.InvariantCulture,
                        $"RefreshEntryAsync provider={normalized.Provider} account={normalized.AccountId} mode=http")
                    : string.Create(
                        CultureInfo.InvariantCulture,
                        $"RefreshEntryAsync provider={normalized.Provider} account={normalized.AccountId} mode=bridge bridgeRunning={_bridge is { IsRunning: true }}"));
        }

        // 所有来源统一先入桌面端手动队列，再按执行方式分派。
        _quota.SyncQueue.EnqueueManual(normalized);

        if (!usesHttpPull)
        {
            PublishUpdated();
            return;
        }

        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
        await ProcessHttpPullQueueAsync(trackGlobalRefresh: true, linked.Token).ConfigureAwait(false);
    }

    /// <summary>
    /// 手动刷新单个来源
    /// </summary>
    public Task RefreshProviderAsync(AiQuotaProviderKind kind, CancellationToken cancellationToken = default)
        => RefreshEntryAsync(QuotaEntryKey.Create(QuotaEntryKey.DefaultAccountId, kind), cancellationToken);

    public void Dispose() => DisposeCore(waitForBridge: false);

    /// <summary>
    /// 同步释放协调器并等待桥接监听完全关闭
    /// </summary>
    public void DisposeSynchronously() => DisposeCore(waitForBridge: true);

    private void DisposeCore(bool waitForBridge)
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        // 先退订，避免释放后仍有回调。
        _composition.CurrentPlace.Changed -= OnCurrentPlaceChanged;

        // 先解绑事件，再停止桥接监听。
        QuotaBridgeServer? bridge = _bridge;
        _bridge = null;
        if (bridge is not null)
        {
            bridge.SnapshotIngested -= OnBridgeSnapshotIngested;
            bridge.Paired -= OnBridgeStateChanged;
            bridge.PlanChecked -= OnBridgeStateChanged;
            bridge.AccountsSynced -= OnBridgeAccountsSynced;

            if (waitForBridge)
            {
                DisposeBridgeServer(bridge);
            }
            else
            {
                _ = Task.Run(() => DisposeBridgeServer(bridge));
            }
        }

        // 先取消，在途等待与请求立即返回。
        _active = false;
        _pollScheduler.Dispose();
        _quotaScheduler.Dispose();
        _lifetime.Cancel();
        _carouselTimer.Stop();
        _carouselTimer.Tick -= OnCarouselTick;
        _lifetime.Dispose();
    }

    /// <summary>
    /// 生成配对页地址
    /// </summary>
    public Uri? IssueBridgePairingUri()
    {
        if (_bridge is not QuotaBridgeServer bridge || !bridge.IsRunning)
        {
            return null;
        }

        // 配对码单次使用即作废。
        string code = BridgeAuth.IssuePairingCode(QuotaBridgeAuth.DefaultPairingCodeLifetime);

        return new Uri(string.Concat(
            "http://127.0.0.1:",
            bridge.BoundPort.ToString(CultureInfo.InvariantCulture),
            QuotaBridgeServer.PairPagePath,
            "?code=",
            code));
    }

    /// <summary>
    /// 取条目快照，不论开关
    /// </summary>
    public AiQuotaSnapshot? FindSnapshot(QuotaEntryKey key) => _quota.FindSnapshot(key);

    /// <summary>
    /// 取来源快照，不论开关
    /// </summary>
    public AiQuotaSnapshot? FindSnapshot(AiQuotaProviderKind kind) => _quota.FindSnapshot(kind);

    public void ForgetEntry(QuotaEntryKey key)
    {
        if (_disposed)
        {
            return;
        }

        _quota.Forget(key);
        PublishUpdated();
    }

    public void ForgetAccount(string accountId)
    {
        if (_disposed)
        {
            return;
        }

        _quota.ForgetAccount(accountId);
        PublishUpdated();
    }

    public void ForgetAccount(QuotaAccountFamily family, string accountId)
    {
        if (_disposed)
        {
            return;
        }

        _quota.ForgetAccount(family, accountId);
        PublishUpdated();
    }

    public void ForgetProvider(AiQuotaProviderKind kind)
        => ForgetEntry(QuotaEntryKey.Create(QuotaEntryKey.DefaultAccountId, kind));

    public void RequestBridgeRefresh(QuotaEntryKey key) => _bridge?.RequestRefresh(key);

    public void RequestBridgeRefreshAccount(string accountId) => _bridge?.RequestRefreshAccount(accountId);

    public void RequestBridgeRefresh(AiQuotaProviderKind kind) => _bridge?.RequestRefresh(kind);

    public bool IsBridgeRefreshQueued(QuotaEntryKey key) => _bridge?.IsRefreshQueued(key) ?? false;

    public bool IsBridgeRefreshQueued(AiQuotaProviderKind kind) => _bridge?.IsRefreshQueued(kind) ?? false;

    public bool IsBridgeRefreshAwaitingPlan(QuotaEntryKey key) => _bridge?.IsRefreshAwaitingPlan(key) ?? false;

    public bool IsBridgeRefreshAwaitingPlan(AiQuotaProviderKind kind) => _bridge?.IsRefreshAwaitingPlan(kind) ?? false;

    public void ClearBridgeRefreshQueue() => _bridge?.ClearRefreshQueue();

    public long GetSyncRevision(QuotaEntryKey key) => _quota.GetSyncRevision(key);

    public long GetSyncRevision(AiQuotaProviderKind kind) => _quota.GetSyncRevision(kind);

    // 只有自定义间隔模式下的单源轮播需要外部时钟。
    private void UpdateCarouselTimer()
    {
        if (_disposed || !IsActive)
        {
            _carouselTimer.Stop();
            return;
        }

        // 全部铺开或未在岛上展示时不轮播，停表保持静止零功耗。
        bool needsTimer = _settings.Island.IsAiQuotaShownOnIsland
            && _settings.Island.AiQuota.CapsuleDisplayMode == AiQuotaCapsuleDisplayMode.SingleCarousel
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

    // 异常收敛在这里，不影响循环与界面。
    private async Task RefreshWeatherAsync(bool force, CancellationToken token)
    {
        WeatherCapsuleService service = _weather;
        BeginRefresh();

        try
        {
            await EnsureAutoLocationAsync(token).ConfigureAwait(false);

            // 记录本轮城市，供变化回调判重。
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

    // 天气关闭时不发起任何请求。
    private async Task ResetWeatherAndRefreshAsync(bool clearAutoLocation, CancellationToken cancellationToken)
    {
        if (_disposed || cancellationToken.IsCancellationRequested || !_settings.Island.Weather.Enabled)
        {
            return;
        }

        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);

        if (clearAutoLocation)
        {
            _composition.AutoLocation.Reset();
        }

        // 先作废节拍，再刷新。
        _weather.ResetSchedule();
        await RefreshWeatherAsync(force: true, linked.Token).ConfigureAwait(false);
    }

    // 切回界面线程再刷新。
    private void OnCurrentPlaceChanged(object? sender, EventArgs e)
    {
        if (_disposed || _dispatcher.HasShutdownStarted)
        {
            return;
        }

        _dispatcher.BeginInvoke(
            new Action(() =>
            {
                if (_disposed || !_settings.Island.Weather.Enabled)
                {
                    return;
                }

                // 未激活也作废节拍，避免按旧城市展示。
                _weather.ResetSchedule();

                if (!IsActive)
                {
                    return;
                }

                // 本轮已用该城市，不重复拉取。
                string placeKey = _composition.CurrentPlace.Current?.LocationKey ?? string.Empty;
                if (_inFlight > 0 && string.Equals(_refreshingPlaceKey, placeKey, StringComparison.Ordinal))
                {
                    return;
                }

                _ = RefreshWeatherAsync(force: true, _lifetime.Token);
            }),
            DispatcherPriority.Background);
    }

    // 仅自动模式需要，其余直接返回。
    private async Task EnsureAutoLocationAsync(CancellationToken token)
    {
        if (!_settings.Island.Weather.Enabled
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
            Diagnostics.Write(DateTimeOffset.Now, LogLevel.Warning, scope, ex);
        }
    }

    private bool ShouldYieldBridgeToHttpPull()
        => !_disposed && _settings.Island.AiQuota.Enabled && _quota.HasRefreshableEntries();

    private bool IsBridgeClientOnline(DateTimeOffset now)
    {
        QuotaBridgeServer? bridge = _bridge;
        return bridge is not null
            && AiQuotaSettingsText.ResolveBridgeScriptActivity(
                paired: BridgeAuth.IsPaired,
                port: bridge.BoundPort,
                failureReason: bridge.FailureReason,
                lastPlanCheckAt: bridge.LastPlanCheckAt,
                scriptPollIntervalSeconds: bridge.ScriptPollIntervalSeconds,
                now: now) == BridgeScriptActivity.Online;
    }

    // 所有直连来源均经统一队列出队执行，与网页源共用冷却与轮转。
    private async Task ProcessHttpPullQueueAsync(bool trackGlobalRefresh, CancellationToken token)
    {
        if (trackGlobalRefresh)
        {
            BeginRefresh();
        }

        try
        {
            IReadOnlyList<AiQuotaSnapshot> snapshots = await _quota
                .ProcessHttpPullQueueAsync(yieldToBridge: IsBridgeClientOnline(DateTimeOffset.Now), token)
                .ConfigureAwait(false);

            LogFailedSnapshots(snapshots, trackGlobalRefresh ? "quota/manual" : "quota/staggered");

            if (snapshots.Count > 0)
            {
                if (Diagnostics.IsEnabled(LogLevel.Debug))
                {
                    AiQuotaSnapshot first = snapshots[0];
                    Diagnostics.Write(
                        DateTimeOffset.Now,
                        LogLevel.Debug,
                        "quota/sync",
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"ProcessHttpPullQueueAsync completed count={snapshots.Count} first={first.Provider}:{first.AccountId} ok={first.Succeeded}"));
                }

                foreach (AiQuotaSnapshot snapshot in snapshots)
                {
                    NoteEntryRefreshed(snapshot.EntryKey);
                }

                PublishUpdated();
            }
        }
        catch (OperationCanceledException) when (!trackGlobalRefresh)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            // 取消由调用方决定，不当作失败。
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Diagnostics.Write(
                DateTimeOffset.Now,
                LogLevel.Warning,
                trackGlobalRefresh ? "quota/manual" : "quota/staggered",
                ex);
        }
        finally
        {
            if (trackGlobalRefresh)
            {
                EndRefresh();
                PublishUpdated();
            }
        }
    }

    // 作用域带来源名便于筛选。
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

    // 运行在桥接连接线程，只更新轮播状态。
    private void OnBridgeSnapshotIngested(object? sender, QuotaBridgeSnapshotEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        NoteEntryRefreshed(e.Snapshot.EntryKey);
        PublishUpdated();
    }

    // 配对与计划检查更新后刷新界面。
    private void OnBridgeStateChanged(object? sender, EventArgs e)
    {
        if (!_disposed)
        {
            PublishUpdated();
        }
    }

    // 浏览器同步账号清单时切回界面线程原子更新、写盘并通知刷新。
    private QuotaBridgeAccountsSyncSummary SyncBridgeAccountsOnUiThread(IReadOnlyList<QuotaAccountConfig> accounts)
    {
        ArgumentNullException.ThrowIfNull(accounts);

        if (_disposed || _dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished)
        {
            return new QuotaBridgeAccountsSyncSummary(0, 0, []);
        }

        QuotaBridgeAccountsSyncSummary Execute()
        {
            if (_disposed || _dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished)
            {
                return new QuotaBridgeAccountsSyncSummary(0, 0, []);
            }

            QuotaBridgeAccountsSyncSummary summary = _quota.SyncBridgeAccounts(accounts);

            lock (_carouselGate)
            {
                _carousel.TickEntry(_quota.IslandVisibleSnapshots, DateTimeOffset.Now);
            }

            _composition.PersistSettings?.Invoke();
            _pollScheduler.SyncState(_active);
            Interlocked.Exchange(ref _suppressNextAccountsSyncedPublish, 1);
            PublishUpdated();
            return summary;
        }

        if (_dispatcher.CheckAccess())
        {
            return Execute();
        }

        try
        {
            return _dispatcher.Invoke(Execute);
        }
        catch (OperationCanceledException)
        {
            return new QuotaBridgeAccountsSyncSummary(0, 0, []);
        }
    }

    private void OnBridgeAccountsSynced(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        if (Interlocked.Exchange(ref _suppressNextAccountsSyncedPublish, 0) == 1)
        {
            return;
        }

        PublishUpdated();
    }

    // 先停旧监听再绑新端口。
    private void RebuildBridgeServer()
    {
        int port = _settings.Island.AiQuota.BridgePort;
        QuotaBridgeServer? previous = _bridge;

        _bridge = null;
        if (previous is not null)
        {
            previous.SnapshotIngested -= OnBridgeSnapshotIngested;
            previous.Paired -= OnBridgeStateChanged;
            previous.PlanChecked -= OnBridgeStateChanged;
            previous.AccountsSynced -= OnBridgeAccountsSynced;

            // 同步释放旧实例，否则端口未释放。
            DisposeBridgeServer(previous);
        }

        _bridgePort = port;

        if (_disposed)
        {
            return;
        }

        QuotaBridgeServer replacement = _composition.CreateBridgeServer(_quota, SyncBridgeAccountsOnUiThread, ShouldYieldBridgeToHttpPull);
        replacement.SnapshotIngested += OnBridgeSnapshotIngested;
        replacement.Paired += OnBridgeStateChanged;
        replacement.PlanChecked += OnBridgeStateChanged;
        replacement.AccountsSynced += OnBridgeAccountsSynced;

        // 绑定失败由服务自身记日志。
        replacement.Start();
        _bridge = replacement;
    }

    // 失败只记日志。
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

        QuotaEntryKey? before;
        QuotaEntryKey? after;

        lock (_carouselGate)
        {
            before = _carousel.CurrentEntry;
            _carousel.TickEntry(_quota.IslandVisibleSnapshots, DateTimeOffset.Now);
            after = _carousel.CurrentEntry;
        }

        if (after != before)
        {
            PublishUpdated();
        }
    }

    // 两个线程都会推进轮播。
    private void NoteEntryRefreshed(QuotaEntryKey entry)
    {
        lock (_carouselGate)
        {
            _carousel.OnEntryRefreshed(_quota.IslandVisibleSnapshots, entry, DateTimeOffset.Now);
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

    private void PublishUpdated() => Publish(OnUpdated);

    private void PublishRefreshState() => Publish(OnRefreshStateChanged);

    // 投递到 UI 线程，界面整体重绘。
    private void Publish(Action callback)
    {
        if (!_disposed && !_dispatcher.HasShutdownStarted)
        {
            _dispatcher.BeginInvoke(callback, DispatcherPriority.Background);
        }
    }

    private void OnUpdated()
    {
        if (_disposed)
        {
            return;
        }

        // 轮播尚未定源时做一次无推进对齐。
        lock (_carouselGate)
        {
            _carousel.TickEntry(_quota.IslandVisibleSnapshots, DateTimeOffset.Now);
        }

        Updated?.Invoke(this, EventArgs.Empty);
    }

    private void OnRefreshStateChanged()
    {
        if (!_disposed)
        {
            RefreshStateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    // 数据源与专属 Host 决定实现类。
    private string BuildWeatherSignature()
    {
        WeatherSettings weather = _settings.Island.Weather;
        return string.Concat(weather.Provider.ToString(), "|", weather.QWeatherHost);
    }

    private static string DescribeOrigin(PlaceOrigin origin) => origin switch
    {
        PlaceOrigin.Auto => "自动定位",
        PlaceOrigin.Manual => "手动选择",
        _ => "未确定",
    };
}
