using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Pawland.App.Capsules;
using Pawland.App.Diagnostics;
using Pawland.App.SettingsUi;
using Pawland.Core.Capsules;
using Pawland.Core.Diagnostics;
using Pawland.Core.Forms;
using Pawland.Core.Physics;
using Pawland.Core.Settings;
using Pawland.Native.Windowing;

namespace Pawland.App.Shell;

/// <summary>
/// 灵动岛窗口与交互协调器
/// </summary>
internal sealed class AppShellController : IDisposable
{
    // 仅在有展开卡片时运行。
    private static readonly TimeSpan HoverCheckInterval = TimeSpan.FromMilliseconds(60);

    // 仅在穿透模式下指针停留在灵动岛上方时运行，离开或唤醒后立即停止。
    private static readonly TimeSpan PassThroughCheckInterval = TimeSpan.FromMilliseconds(60);

    // 置顶位丢失回调的冷却窗口，防止异常外部窗口持续剥离置顶时陷入循环。
    private static readonly TimeSpan TopMostLossCooldown = TimeSpan.FromMilliseconds(250);

    // WS_POPUP，只接收消息。
    private const int PopupWindowStyle = unchecked((int)0x80000000);

    private readonly PawlandSettings _settings;
    private readonly ISettingsStore? _store;
    private readonly Dispatcher _dispatcher;
    private readonly CapsuleCoordinator _capsules;

    private readonly Spring2D _spring = new();
    private readonly HoverLatch _hover = new();
    private readonly ClickThroughGate _clickThrough = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private readonly IslandCapsuleWindow _floatingCapsule;
    private readonly IslandNotchWindow _notchCapsule;
    private readonly IslandFlyoutWindow _flyout;
    private readonly IslandGhostWindow _ghost;
    private readonly HwndSource _messageSource;
    private readonly uint _taskbarCreatedMessage;
    private readonly DispatcherTimer _hoverTimer;
    private readonly DispatcherTimer _passThroughTimer;
    private readonly ForegroundWindowWatcher _foreground = new();

    private IIslandCapsuleHost _capsule;
    private IslandAppearance _appearance;
    private IslandDockEdge _dockEdge;
    private IslandPositionMode _positionMode;
    private CapsuleFlyoutModel? _flyoutModel;

    // 拖拽会话：按下时的归一化锚点、位置、起手形态与上次工作区快照。
    private bool _isDragging;
    private bool _dragMoved;
    private PixelPoint _dragStartPointer;
    private DragAnchor _dragAnchor = DragAnchor.Center;
    private PixelPoint _islandPosition;
    private PixelPoint _islandDragOrigin;
    private PixelRect _lastWorkArea;
    private PixelSize _lastCapsuleSize;
    private bool[] _lastSpreadBalanceItems = [];
    private IslandAppearance _dragOriginAppearance;
    private IslandPositionMode _dragOriginPositionMode;
    private IslandDockEdge _dragOriginDockEdge;

    private PixelPoint _springTarget;
    private bool _isSpringing;
    private long _lastFrameTimestamp;

    private bool _suppressedByFullScreen;
    private bool _pointerOverCapsule;
    private bool _pointerOverFlyout;
    private bool _flyoutClosing;
    private bool _cancelKeyRegistered;
    private bool _sessionRegistered;
    private bool _rawMouseRegistered;
    private bool _lastPassThrough;
    private bool _lastFadeVisual;
    private bool _cursorOverIslandInPassThrough;
    private bool _foregroundRefreshPending;
    private bool _fullScreenRefreshPending;
    private bool _topMostRestorePending;
    private bool _topologyReanchorPending;
    private bool _suppressDpiReanchor;
    private bool _suppressFlyoutDpiSync;
    private bool _settingsDirty;
    private bool _disposed;
    private TimeSpan _lastTopMostLossRestore = TimeSpan.MinValue;

    public AppShellController(PawlandSettings settings, ISettingsStore? store, CapsuleCoordinator capsules)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(capsules);

        _settings = settings;
        _store = store;
        _capsules = capsules;
        _dispatcher = Dispatcher.CurrentDispatcher;

        _positionMode = settings.Island.PositionMode;
        _dockEdge = settings.Island.DockEdge;
        _appearance = settings.Island.Appearance;

        _floatingCapsule = new IslandCapsuleWindow();
        _notchCapsule = new IslandNotchWindow();
        _capsule = ChooseHost(_appearance);

        AttachCapsule(_floatingCapsule);
        AttachCapsule(_notchCapsule);

        _flyout = new IslandFlyoutWindow();
        _flyout.ConfigureQuotaHost(new FlyoutProviderCardHost(
            _settings.Island.AiQuota,
            _capsules,
            ApplyFlyoutQuotaSettings,
            () => _disposed));
        _flyout.PointerEntered += OnFlyoutEntered;
        _flyout.PointerLeft += OnFlyoutLeft;
        _flyout.RefreshRequested += OnRefreshRequested;
        _flyout.PreferredSizeChanged += OnFlyoutPreferredSizeChanged;
        _flyout.DpiChanged += OnFlyoutDpiChanged;
        _flyout.PageInteraction += OnFlyoutPageInteraction;
        _flyout.OpenSettingsRequested += OnFlyoutOpenSettingsRequested;
        _flyout.Dismissed += OnFlyoutDismissed;

        _ghost = new IslandGhostWindow();

        // 承接热键与跨线程投递，不显示。
        _messageSource = new HwndSource(new HwndSourceParameters("PawlandShellMessageWindow")
        {
            Width = 0,
            Height = 0,
            WindowStyle = PopupWindowStyle,
        });
        _messageSource.AddHook(WndProc);
        _taskbarCreatedMessage = WindowMessage.RegisterTaskbarCreated();

        _hoverTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = HoverCheckInterval };
        _hoverTimer.Tick += OnHoverTick;

        _passThroughTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = PassThroughCheckInterval };
        _passThroughTimer.Tick += OnPassThroughTick;

        _foreground.ForegroundWindowChanged += OnForegroundWindowChanged;
        _foreground.ForegroundLocationChanged += OnForegroundLocationChanged;

        _capsules.Updated += OnCapsulesUpdated;
        _capsules.RefreshStateChanged += OnCapsuleRefreshStateChanged;
    }

    public event EventHandler? PlacementChanged;

    public event EventHandler<SettingsSection>? OpenSettingsRequested;

    /// <summary>
    /// 启动常驻灵动岛
    /// </summary>
    public void Start()
    {
        // 落点依赖按 DPI 换算的真实尺寸。
        _flyout.EnsureHandleCreated();
        _ghost.EnsureHandleCreated();
        _capsule.EnsureHandleCreated();
        ApplyCapsuleLayout();

        _suppressDpiReanchor = true;
        try
        {
            _islandPosition = ResolveRestoredIslandPosition();
            RefreshIslandVisibility();
        }
        finally
        {
            _suppressDpiReanchor = false;
        }

        _sessionRegistered = SessionNotification.TryRegister(_messageSource.Handle);
        SyncRawMouseInput();
        EvaluateClickThrough();
        _foreground.Start();
        _capsules.Start();
    }

    /// <summary>
    /// 应用配置变化
    /// </summary>
    public void ApplySettings()
    {
        if (_disposed)
        {
            return;
        }

        StopSpringAnimation();

        _positionMode = _settings.Island.PositionMode;
        _dockEdge = _settings.Island.DockEdge;

        _suppressDpiReanchor = true;
        try
        {
            if (_positionMode == IslandPositionMode.Docked)
            {
                CloseFlyout();
                SwitchHost(IslandAppearance.NotchAttached);
                ApplyCapsuleLayout();
                _islandPosition = ComputeDockedPosition(_dockEdge);
            }
            else
            {
                // 切到自由移动时保留当前形态与位置（例如顶边刘海不强行变成悬浮岛），仅解除居中约束；
                // 模块开关或展示模式改变宽度时按旧尺寸中心对齐，避免单侧偏移。
                PixelSize previousSize = _lastCapsuleSize.IsEmpty ? _capsule.PhysicalSize : _lastCapsuleSize;
                ApplyCapsuleLayout();
                (MonitorInfo monitor, PixelRect workArea) = MonitorAt(CenterOf(_islandPosition, previousSize));
                PixelSize targetSize = HostSizeOn(_capsule, monitor);

                _islandPosition = _appearance == IslandAppearance.NotchAttached
                    ? IslandPlacement.FlushAlongHorizontalEdge(_islandPosition, previousSize, targetSize, workArea, _dockEdge)
                    : IslandPlacement.SwitchSizeCentered(_islandPosition, previousSize, targetSize, workArea);
                _lastWorkArea = workArea;
                _lastCapsuleSize = targetSize;
            }

            RefreshIslandVisibility();
        }
        finally
        {
            _suppressDpiReanchor = false;
        }

        _capsules.ApplySettings();
        UpdateCapsuleContent();
        SyncFlyoutIfVisible(rebuildModel: true, syncDpiBounds: true);
        SyncRawMouseInput();
        EvaluateClickThrough();
        MarkPositionDirty();
        Save();
        PlacementChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 保存定位与位置
    /// </summary>
    public void Save()
    {
        if (_store is null || !_settingsDirty)
        {
            return;
        }

        PixelPoint savedPosition = _isSpringing ? _springTarget : _islandPosition;

        _settings.Island.Appearance = _appearance;
        _settings.Island.PositionMode = _positionMode;
        _settings.Island.DockEdge = _dockEdge;

        bool rememberFree = _positionMode == IslandPositionMode.Free;
        _settings.Island.X = rememberFree ? savedPosition.X : null;
        _settings.Island.Y = rememberFree ? savedPosition.Y : null;

        try
        {
            _store.Save(_settings);
            _settingsDirty = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 失败不阻塞退出。
            _capsules.Diagnostics.Write(DateTimeOffset.Now, LogLevel.Error, "settings/save", ex);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        StopSpringAnimation();
        _floatingCapsule.CancelPointerDrag();
        _notchCapsule.CancelPointerDrag();
        _hoverTimer.Stop();
        _passThroughTimer.Stop();

        _capsules.Updated -= OnCapsulesUpdated;
        _capsules.RefreshStateChanged -= OnCapsuleRefreshStateChanged;

        DetachCapsule(_floatingCapsule);
        DetachCapsule(_notchCapsule);

        _flyout.PointerEntered -= OnFlyoutEntered;
        _flyout.PointerLeft -= OnFlyoutLeft;
        _flyout.RefreshRequested -= OnRefreshRequested;
        _flyout.PreferredSizeChanged -= OnFlyoutPreferredSizeChanged;
        _flyout.DpiChanged -= OnFlyoutDpiChanged;
        _flyout.PageInteraction -= OnFlyoutPageInteraction;
        _flyout.OpenSettingsRequested -= OnFlyoutOpenSettingsRequested;
        _flyout.Dismissed -= OnFlyoutDismissed;

        _capsules.SetActive(false);

        _foreground.ForegroundWindowChanged -= OnForegroundWindowChanged;
        _foreground.ForegroundLocationChanged -= OnForegroundLocationChanged;
        _foreground.Dispose();

        EndCancelHotkey();
        if (_rawMouseRegistered)
        {
            RawMouseInput.TryUnregister();
            _rawMouseRegistered = false;
        }

        if (_sessionRegistered)
        {
            SessionNotification.TryUnregister(_messageSource.Handle);
            _sessionRegistered = false;
        }

        _messageSource.RemoveHook(WndProc);
        _messageSource.Dispose();

        _ghost.Close();
        _flyout.Close();
        _floatingCapsule.Close();
        _notchCapsule.Close();
    }

    // ---------- 宿主装配 ----------

    private void AttachCapsule(IIslandCapsuleHost capsule)
    {
        capsule.PointerPressed += OnCapsulePressed;
        capsule.PointerMoved += OnCapsuleMoved;
        capsule.PointerReleased += OnCapsuleReleased;
        capsule.PointerEntered += OnCapsuleEntered;
        capsule.PointerLeft += OnCapsuleLeft;
        capsule.DpiChanged += OnCapsuleDpiChanged;
        capsule.TopMostLost += OnCapsuleTopMostLost;
    }

    private void DetachCapsule(IIslandCapsuleHost capsule)
    {
        capsule.PointerPressed -= OnCapsulePressed;
        capsule.PointerMoved -= OnCapsuleMoved;
        capsule.PointerReleased -= OnCapsuleReleased;
        capsule.PointerEntered -= OnCapsuleEntered;
        capsule.PointerLeft -= OnCapsuleLeft;
        capsule.DpiChanged -= OnCapsuleDpiChanged;
        capsule.TopMostLost -= OnCapsuleTopMostLost;
    }

    private IIslandCapsuleHost ChooseHost(IslandAppearance appearance)
        => appearance == IslandAppearance.NotchAttached ? _notchCapsule : _floatingCapsule;

    // 只在开关、展示模式、启用条目数量或自定义顺序变化时调用。
    private void ApplyCapsuleLayout()
    {
        bool weather = _settings.Island.IsWeatherShownOnIsland;
        bool quota = _settings.Island.IsAiQuotaShownOnIsland;

        AiQuotaSettings aiQuota = _settings.Island.AiQuota;
        AiQuotaCapsuleDisplayMode displayMode = aiQuota.CapsuleDisplayMode;
        bool[] isBalanceItems = BuildSpreadBalanceFlags(aiQuota, quota);
        _lastSpreadBalanceItems = isBalanceItems;

        // 两块宿主都刷，自动切换形态时不会先闪一帧旧尺寸。
        IIslandCapsuleHost[] hosts = [_floatingCapsule, _notchCapsule];
        foreach (IIslandCapsuleHost host in hosts)
        {
            host.ApplyLayout(weather, quota, displayMode, isBalanceItems);
            host.ApplyDockEdge(_dockEdge);
        }
    }

    private bool[] BuildSpreadBalanceFlags(AiQuotaSettings aiQuota, bool quota)
    {
        IReadOnlyList<QuotaEntryKey> enabledEntries = quota
            ? aiQuota.ResolveIslandVisibleEntries()
            : [];

        var isBalanceItems = new bool[enabledEntries.Count];
        for (int index = 0; index < enabledEntries.Count; index++)
        {
            QuotaEntryKey key = enabledEntries[index];
            isBalanceItems[index] = !CapsuleSummary.UsesRingDisplay(key.Provider, _capsules.FindSnapshot(key));
        }

        return isBalanceItems;
    }

    private void SyncSpreadLayoutIfNeeded()
    {
        if (_disposed
            || _isDragging
            || _isSpringing
            || !_settings.Island.IsAiQuotaShownOnIsland
            || _settings.Island.AiQuota.CapsuleDisplayMode != AiQuotaCapsuleDisplayMode.AllSpread)
        {
            return;
        }

        bool[] current = BuildSpreadBalanceFlags(_settings.Island.AiQuota, quota: true);
        if (current.AsSpan().SequenceEqual(_lastSpreadBalanceItems))
        {
            return;
        }

        _suppressDpiReanchor = true;
        try
        {
            if (_positionMode == IslandPositionMode.Docked)
            {
                ApplyCapsuleLayout();
                _islandPosition = ComputeDockedPosition(_dockEdge);
                _capsule.MoveTo(_islandPosition);
                _lastCapsuleSize = _capsule.PhysicalSize;
            }
            else
            {
                PixelSize previousSize = _lastCapsuleSize.IsEmpty ? _capsule.PhysicalSize : _lastCapsuleSize;
                ApplyCapsuleLayout();
                (MonitorInfo monitor, PixelRect workArea) = MonitorAt(CenterOf(_islandPosition, previousSize));
                PixelSize targetSize = HostSizeOn(_capsule, monitor);

                _islandPosition = _appearance == IslandAppearance.NotchAttached
                    ? IslandPlacement.FlushAlongHorizontalEdge(_islandPosition, previousSize, targetSize, workArea, _dockEdge)
                    : IslandPlacement.SwitchSizeCentered(_islandPosition, previousSize, targetSize, workArea);
                _lastWorkArea = workArea;
                _lastCapsuleSize = targetSize;
                _capsule.MoveTo(_islandPosition);
            }
        }
        finally
        {
            _suppressDpiReanchor = false;
        }
    }

    // 隐藏的那块也刷，切换形态时无空档。
    private void UpdateCapsuleContent()
    {
        WeatherSnapshot? weather = _capsules.CurrentWeather;
        AiQuotaSnapshot? quota = _capsules.CurrentAiSnapshot;
        IReadOnlyList<QuotaSlotEntry> entries = BuildQuotaEntries();

        _floatingCapsule.UpdateContent(weather, quota, entries);
        _notchCapsule.UpdateContent(weather, quota, entries);
    }

    // 全部铺开按自定义展示顺序取已启用条目，仅在同平台多账号时附加微标。
    private List<QuotaSlotEntry> BuildQuotaEntries()
    {
        if (!_settings.Island.IsAiQuotaShownOnIsland)
        {
            return [];
        }

        AiQuotaSettings aiQuota = _settings.Island.AiQuota;
        IReadOnlyList<QuotaEntryKey> ordered = aiQuota.ResolveIslandVisibleEntries();
        if (ordered.Count == 0)
        {
            return [];
        }

        var providerCounts = new Dictionary<AiQuotaProviderKind, int>();
        foreach (QuotaEntryKey key in ordered)
        {
            providerCounts[key.Provider] = providerCounts.GetValueOrDefault(key.Provider) + 1;
        }

        var duplicateCursors = new Dictionary<AiQuotaProviderKind, int>();
        var entries = new List<QuotaSlotEntry>(ordered.Count);

        foreach (QuotaEntryKey key in ordered)
        {
            string badge = string.Empty;
            if (providerCounts[key.Provider] > 1)
            {
                int duplicateIndex = duplicateCursors.GetValueOrDefault(key.Provider) + 1;
                duplicateCursors[key.Provider] = duplicateIndex;
                badge = AiQuotaSettingsText.FormatCompactBadge(aiQuota.GetAccountLabel(key), duplicateIndex);
            }

            entries.Add(new QuotaSlotEntry(
                key,
                _capsules.FindSnapshot(key),
                badge,
                aiQuota.GetTooltipAccountLabel(key)));
        }

        return entries;
    }

    private void OnCapsulesUpdated(object? sender, EventArgs e)
    {
        SyncSpreadLayoutIfNeeded();
        UpdateCapsuleContent();
        SyncFlyoutIfVisible(rebuildModel: true, syncDpiBounds: false);
    }

    private void SyncFlyoutIfVisible(bool rebuildModel, bool syncDpiBounds)
    {
        if (!_flyout.IsVisible || _isDragging)
        {
            return;
        }

        (MonitorInfo monitor, PixelRect workArea, PixelRect capsuleBounds, double gap) = GetFlyoutContext();
        double maxHeightDip = ComputeMaxFlyoutHeightDip(capsuleBounds, workArea, gap, monitor);

        _suppressFlyoutDpiSync = true;
        try
        {
            _flyout.SetMaxHeightLimit(maxHeightDip);

            if (rebuildModel)
            {
                _flyoutModel = BuildFlyoutModel();
                _flyout.SetModel(_flyoutModel);
            }

            FlyoutPlacement placement = ResolveFlyoutPlacement(monitor, workArea, capsuleBounds, gap);
            if (syncDpiBounds)
            {
                _flyout.AlignToMonitor(placement.Position, monitor.Dpi);
            }
            else
            {
                _flyout.MoveTo(placement.Position);
            }
        }
        finally
        {
            _suppressFlyoutDpiSync = false;
        }
    }

    private void OnFlyoutPreferredSizeChanged(object? sender, EventArgs e)
    {
        if (!_flyout.IsVisible || _isDragging || _suppressFlyoutDpiSync)
        {
            return;
        }

        (MonitorInfo monitor, PixelRect workArea, PixelRect capsuleBounds, double gap) = GetFlyoutContext();
        _flyout.MoveTo(ResolveFlyoutPlacement(monitor, workArea, capsuleBounds, gap).Position);
    }

    private void OnFlyoutDpiChanged(object? sender, EventArgs e)
    {
        if (_disposed || !_flyout.IsVisible || _isDragging || _suppressFlyoutDpiSync)
        {
            return;
        }

        SyncFlyoutIfVisible(rebuildModel: false, syncDpiBounds: true);
    }

    private void OnFlyoutPageInteraction(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        _hover.NotifyInteraction(_clock.Elapsed);
    }

    private void OnFlyoutOpenSettingsRequested(object? sender, SettingsSection section)
    {
        if (_disposed)
        {
            return;
        }

        CloseFlyout(immediate: true);
        OpenSettingsRequested?.Invoke(this, section);
    }

    private void OnCapsuleRefreshStateChanged(object? sender, EventArgs e)
        => _flyoutModel?.SetRefreshing(_capsules.IsRefreshing);

    private void ApplyFlyoutQuotaSettings()
    {
        if (_disposed)
        {
            return;
        }

        _suppressDpiReanchor = true;
        try
        {
            if (_positionMode == IslandPositionMode.Docked)
            {
                ApplyCapsuleLayout();
                _islandPosition = ComputeDockedPosition(_dockEdge);
                _capsule.MoveTo(_islandPosition);
                _lastCapsuleSize = _capsule.PhysicalSize;
            }
            else
            {
                PixelSize previousSize = _lastCapsuleSize.IsEmpty ? _capsule.PhysicalSize : _lastCapsuleSize;
                ApplyCapsuleLayout();
                (MonitorInfo monitor, PixelRect workArea) = MonitorAt(CenterOf(_islandPosition, previousSize));
                PixelSize targetSize = HostSizeOn(_capsule, monitor);

                _islandPosition = _appearance == IslandAppearance.NotchAttached
                    ? IslandPlacement.FlushAlongHorizontalEdge(_islandPosition, previousSize, targetSize, workArea, _dockEdge)
                    : IslandPlacement.SwitchSizeCentered(_islandPosition, previousSize, targetSize, workArea);
                _lastWorkArea = workArea;
                _lastCapsuleSize = targetSize;
                _capsule.MoveTo(_islandPosition);
            }
        }
        finally
        {
            _suppressDpiReanchor = false;
        }

        _capsules.ApplySettings();
        UpdateCapsuleContent();
        SyncFlyoutIfVisible(rebuildModel: true, syncDpiBounds: false);
        MarkPositionDirty();
        Save();
    }

    private CapsuleFlyoutModel BuildFlyoutModel()
    {
        var model = new CapsuleFlyoutModel();
        AiQuotaSettings aiQuota = _settings.Island.AiQuota;
        bool aiConfigured = aiQuota.ResolveOrderedEntries(enabledOnly: false).Count > 0;

        model.Update(
            _capsules.CurrentWeather,
            _capsules.CurrentSnapshots,
            _settings.Island.IsWeatherShownOnIsland,
            _settings.Island.IsAiQuotaShownOnIsland,
            aiConfigured,
            DateTimeOffset.Now);
        model.SetRefreshing(_capsules.IsRefreshing);

        return model;
    }

    private async void OnRefreshRequested(object? sender, EventArgs e)
    {
        try
        {
            await _capsules.RefreshAllAsync().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 失败状态已由服务层记录。
            _capsules.Diagnostics.Write(DateTimeOffset.Now, LogLevel.Error, "capsule/manual-refresh", ex);
        }
    }

    // ---------- 显隐控制 ----------

    private void RefreshIslandVisibility()
    {
        if (_suppressedByFullScreen)
        {
            HideIsland();
            return;
        }

        ShowIsland(_islandPosition);
    }

    private void ShowIsland(PixelPoint position)
    {
        _islandPosition = position;

        if (_suppressedByFullScreen)
        {
            HideIsland();
            return;
        }

        _capsule.ShowAt(position);
        UpdateCapsuleContent();
        _capsules.SetActive(true);
        SyncRawMouseInput();
        EvaluateClickThrough();
    }

    private void HideIsland()
    {
        if (_isDragging)
        {
            _isDragging = false;
            EndCancelHotkey();
            _floatingCapsule.CancelPointerDrag();
            _notchCapsule.CancelPointerDrag();
        }

        _passThroughTimer.Stop();
        _clickThrough.Reset();
        _cursorOverIslandInPassThrough = false;
        SyncRawMouseInput();

        CloseFlyout();
        _ghost.HidePreview();
        _floatingCapsule.Hide();
        _notchCapsule.Hide();
        _capsules.SetActive(false);
    }

    // ---------- 拖拽与贴边吸附 ----------

    private void OnCapsulePressed(object? sender, ShellPointerEventArgs e)
    {
        if (_suppressedByFullScreen)
        {
            _isDragging = false;
            _capsule.CancelPointerDrag();
            return;
        }

        StopSpringAnimation();

        _isDragging = true;
        _dragMoved = false;
        _dragStartPointer = e.Pointer;
        _islandDragOrigin = _islandPosition;
        _dragOriginAppearance = _appearance;
        _dragOriginPositionMode = _positionMode;
        _dragOriginDockEdge = _dockEdge;

        UiInteractionLogger.LogClick("AppShellController", "capsule-press", $"appearance={_appearance} mode={_positionMode}");

        PixelSize currentSize = _capsule.PhysicalSize;
        (_, _lastWorkArea) = MonitorAt(CenterOf(_islandPosition, currentSize));
        _lastCapsuleSize = currentSize;
        _dragAnchor = IslandPlacement.CaptureGrabRatio(e.Pointer, _islandPosition, currentSize);

        CloseFlyout(immediate: true);
        BeginCancelHotkey();
    }

    private void OnCapsuleMoved(object? sender, ShellPointerEventArgs e)
    {
        if (!_isDragging)
        {
            return;
        }

        if (!_dragMoved
            && (Math.Abs(e.Pointer.X - _dragStartPointer.X) >= 4.0
                || Math.Abs(e.Pointer.Y - _dragStartPointer.Y) >= 4.0))
        {
            _dragMoved = true;
        }

        (MonitorInfo monitor, PixelRect workArea) = MonitorAt(e.Pointer);
        _lastWorkArea = workArea;
        PixelSize targetSize = HostSizeOn(_capsule, monitor);
        _lastCapsuleSize = targetSize;
        _islandPosition = IslandPlacement.PositionFromPointer(e.Pointer, _dragAnchor, targetSize, workArea);
        _capsule.MoveTo(_islandPosition);

        // 居中模式吸回正中，自由移动模式保留当前水平位置直接贴边。
        double threshold = DpiConversion.ToPixels(_settings.Island.SnapThresholdDip, monitor.Dpi);
        PixelSize notchSize = HostSizeOn(_notchCapsule, monitor);
        IslandDockPlacement preview = IslandDocking.Resolve(
            _islandPosition,
            targetSize,
            workArea,
            threshold,
            notchSize,
            centerAlongEdge: _positionMode == IslandPositionMode.Docked);

        if (preview.Mode == IslandPositionMode.Docked)
        {
            _ghost.ShowPreview(preview.Position, _notchCapsule.Width, _notchCapsule.Height, preview.Edge, monitor.Dpi);
        }
        else
        {
            _ghost.HidePreview();
        }
    }

    private void OnCapsuleReleased(object? sender, ShellPointerEventArgs e)
    {
        if (!_isDragging)
        {
            return;
        }

        FinishIslandDrag(e.Pointer);
    }

    private void FinishIslandDrag(PixelPoint pointer)
    {
        bool dragged = _dragMoved;
        _isDragging = false;
        _dragMoved = false;
        EndCancelHotkey();
        _capsule.CancelPointerDrag();
        _ghost.HidePreview();

        (MonitorInfo monitor, PixelRect workArea) = MonitorAt(pointer);
        _lastWorkArea = workArea;
        PixelSize currentSize = HostSizeOn(_capsule, monitor);
        _islandPosition = IslandPlacement.PositionFromPointer(pointer, _dragAnchor, currentSize, workArea);

        double threshold = DpiConversion.ToPixels(_settings.Island.SnapThresholdDip, monitor.Dpi);
        PixelSize notchSize = HostSizeOn(_notchCapsule, monitor);

        bool centerAlongEdge = _positionMode == IslandPositionMode.Docked;
        IslandDockPlacement placement = IslandDocking.Resolve(
            _islandPosition,
            currentSize,
            workArea,
            threshold,
            notchSize,
            centerAlongEdge: centerAlongEdge);

        _suppressDpiReanchor = true;
        try
        {
            if (placement.Mode == IslandPositionMode.Docked)
            {
                _positionMode = centerAlongEdge ? IslandPositionMode.Docked : IslandPositionMode.Free;
                _dockEdge = placement.Edge;
                PixelPoint from = _islandPosition;

                if (_appearance != IslandAppearance.NotchAttached)
                {
                    from = IslandPlacement.SwitchSizeCentered(_islandPosition, currentSize, notchSize, workArea);
                    SwitchHost(IslandAppearance.NotchAttached);
                }

                _lastCapsuleSize = notchSize;
                _capsule.ApplyDockEdge(_dockEdge);
                ShowIsland(from);
                StartSpringAnimation(placement.Position, from);
            }
            else
            {
                _positionMode = IslandPositionMode.Free;
                PixelPoint freePosition = placement.Position;
                PixelSize floatingSize = currentSize;

                if (_appearance != IslandAppearance.FloatingIsland)
                {
                    floatingSize = HostSizeOn(_floatingCapsule, monitor);
                    freePosition = IslandPlacement.SwitchSizeCentered(_islandPosition, currentSize, floatingSize, workArea);
                    SwitchHost(IslandAppearance.FloatingIsland);
                }

                _lastCapsuleSize = floatingSize;
                ShowIsland(freePosition);
                SyncSpreadLayoutIfNeeded();
            }
        }
        finally
        {
            _suppressDpiReanchor = false;
        }

        MarkPositionDirty();
        Save();
        EvaluateClickThrough();
        PlacementChanged?.Invoke(this, EventArgs.Empty);

        UiInteractionLogger.LogClick(
            "AppShellController",
            dragged ? "capsule-drag-end" : "capsule-click",
            $"appearance={_appearance} mode={_positionMode} edge={_dockEdge}");
    }

    private void SwitchHost(IslandAppearance target)
    {
        if (_appearance == target)
        {
            return;
        }

        _capsule.Hide();
        _appearance = target;
        _capsule = ChooseHost(target);
        _capsule.EnsureHandleCreated();
        _capsule.SetPassThroughVisual(_lastPassThrough, _lastFadeVisual);
    }

    // ---------- 弹簧吸附 ----------

    private void StartSpringAnimation(PixelPoint target, PixelPoint origin)
    {
        _springTarget = target;
        _spring.SnapTo(origin.X, origin.Y);
        _spring.SetTarget(target.X, target.Y);

        if (_spring.IsSettled)
        {
            _isSpringing = false;
            _islandPosition = target;
            _capsule.MoveTo(target);
            SyncSpreadLayoutIfNeeded();
            return;
        }

        _isSpringing = true;
        _lastFrameTimestamp = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += OnSpringFrame;
    }

    private void StopSpringAnimation()
    {
        if (_isSpringing)
        {
            _isSpringing = false;
            CompositionTarget.Rendering -= OnSpringFrame;
        }
    }

    private void OnSpringFrame(object? sender, EventArgs e)
    {
        long now = Stopwatch.GetTimestamp();
        double delta = Math.Min((now - _lastFrameTimestamp) / (double)Stopwatch.Frequency, Spring.MaxFrameSeconds);
        _lastFrameTimestamp = now;

        bool settled = _spring.Step(delta);
        (double x, double y) = _spring.Position;

        _islandPosition = settled ? _springTarget : new PixelPoint(x, y);
        _capsule.MoveTo(_islandPosition);

        if (settled)
        {
            // 收敛当帧退订，静止后无帧回调。
            StopSpringAnimation();
            SyncSpreadLayoutIfNeeded();
        }
    }

    // ---------- 悬停展开 ----------

    private void OnCapsuleEntered(object? sender, EventArgs e)
    {
        _pointerOverCapsule = true;
        _hover.NotifyPointerInside();
        if (!_flyout.IsVisible || _flyoutClosing)
        {
            OpenFlyout();
        }
    }

    private void OnCapsuleLeft(object? sender, EventArgs e)
    {
        _pointerOverCapsule = false;
        if (!_pointerOverFlyout)
        {
            _hover.NotifyPointerOutside(_clock.Elapsed);
        }

        EvaluateClickThrough();
    }

    private void OnFlyoutEntered(object? sender, EventArgs e)
    {
        _pointerOverFlyout = true;
        _hover.NotifyPointerInside();
    }

    private void OnFlyoutLeft(object? sender, EventArgs e)
    {
        _pointerOverFlyout = false;
        if (!_pointerOverCapsule)
        {
            _hover.NotifyPointerOutside(_clock.Elapsed);
        }

        EvaluateClickThrough();
    }

    private void OnFlyoutDismissed(object? sender, EventArgs e)
    {
        _flyoutClosing = false;
        EvaluateClickThrough();
    }

    private void OpenFlyout()
    {
        if (_isDragging || _suppressedByFullScreen)
        {
            return;
        }

        _flyoutClosing = false;

        (MonitorInfo monitor, PixelRect workArea, PixelRect capsuleBounds, double gap) = GetFlyoutContext();
        double maxHeightDip = ComputeMaxFlyoutHeightDip(capsuleBounds, workArea, gap, monitor);

        // 先按目标工作区限高与内容定高，落点再按新高度计算。
        FlyoutPage? hoveredPage = ResolveHoveredFlyoutPage();
        _suppressFlyoutDpiSync = true;
        try
        {
            _flyout.SetMaxHeightLimit(maxHeightDip);
            _flyoutModel = BuildFlyoutModel();
            _flyout.SetModel(_flyoutModel, hoveredPage);

            FlyoutPlacement placement = ResolveFlyoutPlacement(monitor, workArea, capsuleBounds, gap);
            _flyout.ShowAt(placement.Position, placement.Direction, monitor.Dpi);
        }
        finally
        {
            _suppressFlyoutDpiSync = false;
        }

        _hoverTimer.Start();
        UiInteractionLogger.LogClick(
            "AppShellController",
            "flyout-open",
            $"page={hoveredPage?.ToString() ?? "current"} appearance={_appearance}");
    }

    private (MonitorInfo Monitor, PixelRect WorkArea, PixelRect CapsuleBounds, double GapPixels) GetFlyoutContext()
    {
        PixelSize probeSize = _lastCapsuleSize.IsEmpty ? _capsule.PhysicalSize : _lastCapsuleSize;
        (MonitorInfo monitor, PixelRect workArea) = MonitorAt(CenterOf(_islandPosition, probeSize));
        PixelSize capsuleSize = HostSizeOn(_capsule, monitor);
        var capsuleBounds = new PixelRect(_islandPosition.X, _islandPosition.Y, capsuleSize.Width, capsuleSize.Height);
        double gap = DpiConversion.ToPixels(CapsuleLayout.FlyoutGapDipFor(_appearance), monitor.Dpi);
        return (monitor, workArea, capsuleBounds, gap);
    }

    private double ComputeMaxFlyoutHeightDip(
        PixelRect capsuleBounds,
        PixelRect workArea,
        double gapPixels,
        MonitorInfo monitor)
    {
        IslandDockEdge? dockEdge = _appearance == IslandAppearance.NotchAttached ? _dockEdge : null;
        return IslandPlacement.MaxFlyoutHeightDip(capsuleBounds, workArea, gapPixels, monitor.Scale, dockEdge);
    }

    // 落点按展开卡片当前高度计算。
    private FlyoutPlacement ResolveFlyoutPlacement(
        MonitorInfo monitor,
        PixelRect workArea,
        PixelRect capsuleBounds,
        double gapPixels)
    {
        var flyoutSize = new PixelSize(_flyout.Width * monitor.Scale, _flyout.Height * monitor.Scale);

        return IslandPlacement.ResolveFlyout(
            capsuleBounds,
            flyoutSize,
            workArea,
            gapPixels,
            _appearance == IslandAppearance.NotchAttached ? _dockEdge : null);
    }

    private void CloseFlyout(bool immediate = false)
    {
        if (immediate)
        {
            _flyoutClosing = false;
            _flyout.HideImmediate();
            _hoverTimer.Stop();
            _hover.Reset();
            _pointerOverFlyout = false;
            return;
        }

        if (!_flyout.IsVisible)
        {
            _flyoutClosing = false;
            _hoverTimer.Stop();
            return;
        }

        _flyoutClosing = true;
        _flyout.FadeOutAndHide();
        _hoverTimer.Stop();
        _hover.Reset();
        _pointerOverFlyout = false;
    }

    private void OnHoverTick(object? sender, EventArgs e)
    {
        if (_flyout.IsInteracting)
        {
            _hover.NotifyPointerInside();
            return;
        }

        if (_pointerOverCapsule && !_isDragging && _flyout.IsVisible && !_flyoutClosing)
        {
            if (ResolveHoveredFlyoutPage() is FlyoutPage hoveredPage)
            {
                _flyout.SwitchToPage(hoveredPage);
            }
        }

        if (_pointerOverCapsule || _pointerOverFlyout)
        {
            _hover.NotifyPointerInside();
            return;
        }

        _hover.NotifyPointerOutside(_clock.Elapsed);

        if (_hover.ShouldDismiss(_clock.Elapsed))
        {
            CloseFlyout();
        }
    }

    private FlyoutPage? ResolveHoveredFlyoutPage()
    {
        if (CursorQuery.TryGetPosition() is not PixelPoint pointer)
        {
            return null;
        }

        PixelSize size = _lastCapsuleSize.IsEmpty ? _capsule.PhysicalSize : _lastCapsuleSize;
        if (!ContainsPoint(_islandPosition, size, pointer))
        {
            return null;
        }

        double scale = _capsule.Scale > 0.0 ? _capsule.Scale : 1.0;
        double localXDip = (pointer.X - _islandPosition.X) / scale;
        CapsuleSlot slot = CapsuleLayout.SlotAt(
            localXDip,
            _appearance,
            _settings.Island.IsWeatherShownOnIsland,
            _settings.Island.IsAiQuotaShownOnIsland);

        return slot switch
        {
            CapsuleSlot.Weather => FlyoutPage.Weather,
            CapsuleSlot.AiQuota => FlyoutPage.Quota,
            _ => null,
        };
    }

    // ---------- 鼠标穿透与唤醒 ----------

    private void SyncRawMouseInput()
    {
        bool shouldRegister = !_disposed
            && !_suppressedByFullScreen
            && _settings.Island.InteractionMode == IslandInteractionMode.ClickThrough;

        if (shouldRegister == _rawMouseRegistered)
        {
            return;
        }

        if (shouldRegister)
        {
            _rawMouseRegistered = RawMouseInput.TryRegister(_messageSource.Handle);
        }
        else
        {
            RawMouseInput.TryUnregister();
            _rawMouseRegistered = false;
        }
    }

    private void OnRawMouseInput()
    {
        if (_disposed || _suppressedByFullScreen || _isDragging)
        {
            return;
        }

        bool overIsland = IsCursorOverIsland();
        if (!overIsland && !_cursorOverIslandInPassThrough && !_clickThrough.IsAwakened)
        {
            return;
        }

        // 穿透态唤醒后若指针直接划出窗口，同步修正悬停状态以确保卡片正常收起。
        if (_clickThrough.IsAwakened && !overIsland && _pointerOverCapsule)
        {
            _pointerOverCapsule = false;
            if (!_pointerOverFlyout)
            {
                _hover.NotifyPointerOutside(_clock.Elapsed);
            }
        }

        EvaluateClickThrough(overIslandOverride: overIsland);
    }

    private void OnPassThroughTick(object? sender, EventArgs e) => EvaluateClickThrough();

    private void EvaluateClickThrough(bool? overIslandOverride = null)
    {
        if (_disposed)
        {
            return;
        }

        IslandInteractionMode mode = _settings.Island.InteractionMode;
        bool overIsland = !_suppressedByFullScreen && (overIslandOverride ?? IsCursorOverIsland());
        bool overFlyout = _pointerOverFlyout || IsCursorOverFlyout();
        bool flyoutOpen = _flyout.IsVisible && !_flyoutClosing;
        bool altDown = mode == IslandInteractionMode.ClickThrough && overIsland && CursorQuery.IsAltDown();
        bool buttonDown = mode == IslandInteractionMode.ClickThrough && overIsland && CursorQuery.IsPrimaryButtonDown();
        TimeSpan dwell = TimeSpan.FromSeconds(_settings.Island.HoverWakeSeconds);

        ClickThroughDecision decision = _clickThrough.Evaluate(
            mode,
            overIsland,
            overFlyout,
            altDown,
            _isDragging,
            flyoutOpen,
            buttonDown,
            _clock.Elapsed,
            dwell);

        _cursorOverIslandInPassThrough = decision.PassThrough && overIsland;

        if (_lastPassThrough != decision.PassThrough || _lastFadeVisual != decision.FadeVisual)
        {
            _lastPassThrough = decision.PassThrough;
            _lastFadeVisual = decision.FadeVisual;
            _floatingCapsule.SetPassThroughVisual(decision.PassThrough, decision.FadeVisual);
            _notchCapsule.SetPassThroughVisual(decision.PassThrough, decision.FadeVisual);
        }

        if (decision.NeedsDwellTimer)
        {
            if (!_passThroughTimer.IsEnabled)
            {
                _passThroughTimer.Start();
            }
        }
        else if (_passThroughTimer.IsEnabled)
        {
            _passThroughTimer.Stop();
        }

        if (decision.ShouldOpenFlyout && !_isDragging && !_suppressedByFullScreen)
        {
            _pointerOverCapsule = true;
            _hover.NotifyPointerInside();
            OpenFlyout();
        }
    }

    private bool IsCursorOverIsland()
    {
        if (_suppressedByFullScreen || CursorQuery.TryGetPosition() is not PixelPoint pointer)
        {
            return false;
        }

        PixelSize size = _lastCapsuleSize.IsEmpty ? _capsule.PhysicalSize : _lastCapsuleSize;
        return ContainsPoint(_islandPosition, size, pointer);
    }

    private bool IsCursorOverFlyout()
    {
        if (!_flyout.IsVisible
            || _flyoutClosing
            || CursorQuery.TryGetPosition() is not PixelPoint pointer
            || !WindowHost.TryGetWindowRect(_flyout.Handle, out PixelRect rect))
        {
            return false;
        }

        return ContainsPoint(new PixelPoint(rect.Left, rect.Top), new PixelSize(rect.Width, rect.Height), pointer);
    }

    private static bool ContainsPoint(PixelPoint origin, PixelSize size, PixelPoint point)
        => !size.IsEmpty
            && point.X >= origin.X
            && point.X < origin.X + size.Width
            && point.Y >= origin.Y
            && point.Y < origin.Y + size.Height;

    // ---------- 前台切换与全屏避让 ----------

    private void OnForegroundWindowChanged(object? sender, ForegroundWindowEventArgs e)
        => ScheduleForegroundRefresh();

    private void OnForegroundLocationChanged(object? sender, ForegroundWindowEventArgs e)
        => ScheduleFullScreenRefresh();

    private void ScheduleForegroundRefresh()
    {
        if (_disposed || _foregroundRefreshPending)
        {
            return;
        }

        // 只投递并合并同轮事件，判定放到下一轮消息。
        _foregroundRefreshPending = true;
        _dispatcher.BeginInvoke(ExecutePendingForegroundRefresh, DispatcherPriority.Background);
    }

    private void ScheduleFullScreenRefresh()
    {
        if (_disposed || _fullScreenRefreshPending)
        {
            return;
        }

        _fullScreenRefreshPending = true;
        _dispatcher.BeginInvoke(ExecutePendingFullScreenRefresh, DispatcherPriority.Background);
    }

    private void ExecutePendingForegroundRefresh()
    {
        _foregroundRefreshPending = false;
        RefreshForegroundState();
    }

    private void ExecutePendingFullScreenRefresh()
    {
        _fullScreenRefreshPending = false;
        if (_disposed)
        {
            return;
        }

        bool coversIsland = IsForegroundFullScreenOnIslandMonitor();
        if (coversIsland == _suppressedByFullScreen)
        {
            return;
        }

        _suppressedByFullScreen = coversIsland;
        RefreshIslandVisibility();
    }

    private void RefreshForegroundState()
    {
        if (_disposed)
        {
            return;
        }

        CloseFlyout();

        bool coversIsland = IsForegroundFullScreenOnIslandMonitor();
        if (coversIsland == _suppressedByFullScreen)
        {
            if (!_suppressedByFullScreen)
            {
                EnsureIslandTopMost();
            }

            return;
        }

        _suppressedByFullScreen = coversIsland;
        RefreshIslandVisibility();
    }

    private bool IsForegroundFullScreenOnIslandMonitor()
    {
        uint processId = (uint)Environment.ProcessId;
        return FullScreenDetector.TryProbeForeground(processId, out FullScreenProbe probe)
            && CoversIslandMonitor(probe.Monitor);
    }

    private void OnCapsuleTopMostLost(object? sender, EventArgs e)
    {
        if (_disposed
            || !ReferenceEquals(sender, _capsule)
            || _suppressedByFullScreen
            || _topMostRestorePending)
        {
            return;
        }

        TimeSpan now = _clock.Elapsed;
        if (_lastTopMostLossRestore != TimeSpan.MinValue && now - _lastTopMostLossRestore < TopMostLossCooldown)
        {
            return;
        }

        _topMostRestorePending = true;
        _dispatcher.BeginInvoke(ExecutePendingTopMostRestore, DispatcherPriority.Background);
    }

    private void ExecutePendingTopMostRestore()
    {
        _topMostRestorePending = false;
        if (_disposed || _suppressedByFullScreen)
        {
            return;
        }

        // 先复检全屏状态：若系统因前景全屏降级置顶，应立即隐藏而非覆盖全屏画面。
        if (IsForegroundFullScreenOnIslandMonitor())
        {
            _suppressedByFullScreen = true;
            RefreshIslandVisibility();
            return;
        }

        _lastTopMostLossRestore = _clock.Elapsed;
        EnsureIslandTopMost();
    }

    private void EnsureIslandTopMost()
    {
        if (_disposed || _suppressedByFullScreen)
        {
            return;
        }

        _capsule.EnsureTopMost();
        if (_flyout.IsVisible)
        {
            _flyout.EnsureTopMost();
        }
    }

    private bool CoversIslandMonitor(PixelRect fullScreenMonitor)
    {
        PixelSize probeSize = _lastCapsuleSize.IsEmpty ? _capsule.PhysicalSize : _lastCapsuleSize;
        return MonitorQuery.FromPoint(CenterOf(_islandPosition, probeSize)).Monitor.IntersectsWith(fullScreenMonitor);
    }

    // ---------- 热键与取消 ----------

    private void BeginCancelHotkey()
    {
        if (!_cancelKeyRegistered)
        {
            _cancelKeyRegistered = WindowHotkey.TryRegisterCancelKey(_messageSource.Handle);
        }
    }

    private void EndCancelHotkey()
    {
        if (_cancelKeyRegistered)
        {
            WindowHotkey.TryUnregisterCancelKey(_messageSource.Handle);
            _cancelKeyRegistered = false;
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (WindowHotkey.IsCancelKeyMessage(msg, wParam))
        {
            CancelDrag();
            handled = true;
        }
        else if (RawMouseInput.IsInputMessage(msg))
        {
            OnRawMouseInput();
        }
        else if (_taskbarCreatedMessage != 0 && unchecked((uint)msg) == _taskbarCreatedMessage)
        {
            // 资源管理器重启后任务栏会重建，需重新校验并恢复灵动岛置顶。
            ScheduleForegroundRefresh();
            handled = true;
        }
        else if (SessionNotification.IsSessionResumeMessage(msg, wParam))
        {
            ScheduleForegroundRefresh();
        }
        else if (WindowMessage.IsDisplayTopologyChange(msg, wParam))
        {
            ScheduleTopologyReanchor();
        }

        return IntPtr.Zero;
    }

    private void ScheduleTopologyReanchor()
    {
        if (_disposed || _topologyReanchorPending)
        {
            return;
        }

        _topologyReanchorPending = true;
        _dispatcher.BeginInvoke(ExecutePendingTopologyReanchor, DispatcherPriority.Background);
    }

    private void ExecutePendingTopologyReanchor()
    {
        _topologyReanchorPending = false;
        if (_disposed)
        {
            return;
        }

        ReanchorIsland();
    }

    private void OnCapsuleDpiChanged(object? sender, EventArgs e)
    {
        if (_disposed || !ReferenceEquals(sender, _capsule))
        {
            return;
        }

        if (_isDragging || _suppressDpiReanchor)
        {
            if (!_suppressedByFullScreen)
            {
                _capsule.MoveTo(_islandPosition);
            }

            return;
        }

        if (_isSpringing)
        {
            return;
        }

        ReanchorIsland();
    }

    private void ReanchorIsland()
    {
        if (_disposed || _suppressDpiReanchor || _isDragging || _isSpringing)
        {
            return;
        }

        PixelSize previousSize = _lastCapsuleSize.IsEmpty ? _capsule.PhysicalSize : _lastCapsuleSize;
        PixelPoint center = CenterOf(_islandPosition, previousSize);
        MonitorInfo monitor = MonitorQuery.TryFromPoint(center, out MonitorInfo matched)
            ? matched
            : MonitorQuery.Primary;
        PixelRect targetWorkArea = monitor.WorkArea.IsEmpty ? MonitorQuery.PrimaryWorkArea : monitor.WorkArea;
        PixelSize targetSize = HostSizeOn(_capsule, monitor);

        PixelPoint previousPosition = _islandPosition;
        PixelPoint nextPosition = IslandPlacement.Reanchor(
            _positionMode,
            _appearance,
            _dockEdge,
            _islandPosition,
            previousSize,
            targetSize,
            targetWorkArea,
            _lastWorkArea);

        _islandPosition = nextPosition;
        _lastWorkArea = targetWorkArea;
        _lastCapsuleSize = targetSize;

        if (!_suppressedByFullScreen)
        {
            _suppressDpiReanchor = true;
            try
            {
                _capsule.MoveTo(_islandPosition);
                EnsureIslandTopMost();
            }
            finally
            {
                _suppressDpiReanchor = false;
            }
        }

        SyncFlyoutIfVisible(rebuildModel: false, syncDpiBounds: true);

        if (nextPosition != previousPosition)
        {
            MarkPositionDirty();
            PlacementChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void CancelDrag()
    {
        if (!_isDragging && !_isSpringing)
        {
            return;
        }

        StopSpringAnimation();
        _isDragging = false;
        _dragMoved = false;
        EndCancelHotkey();
        _ghost.HidePreview();
        _capsule.CancelPointerDrag();

        UiInteractionLogger.LogClick(
            "AppShellController",
            "capsule-drag-cancel",
            $"appearance={_dragOriginAppearance} mode={_dragOriginPositionMode} edge={_dragOriginDockEdge}");

        _suppressDpiReanchor = true;
        try
        {
            _positionMode = _dragOriginPositionMode;
            _dockEdge = _dragOriginDockEdge;
            SwitchHost(_dragOriginAppearance);
            _capsule.ApplyDockEdge(_dockEdge);

            PixelSize originProbe = _capsule.PhysicalSize;
            (MonitorInfo monitor, PixelRect workArea) = MonitorAt(CenterOf(_islandDragOrigin, originProbe));
            _lastWorkArea = workArea;
            _lastCapsuleSize = HostSizeOn(_capsule, monitor);

            ShowIsland(_islandDragOrigin);
        }
        finally
        {
            _suppressDpiReanchor = false;
        }
    }

    // ---------- 位置与落点 ----------

    private PixelPoint ResolveRestoredIslandPosition()
    {
        if (_positionMode == IslandPositionMode.Free
            && _settings.Island.X is double x
            && _settings.Island.Y is double y
            && double.IsFinite(x)
            && double.IsFinite(y))
        {
            var remembered = new PixelPoint(x, y);
            if (MonitorQuery.TryFromPoint(CenterOf(remembered, _capsule.PhysicalSize), out MonitorInfo monitor))
            {
                PixelSize sizeOnMonitor = HostSizeOn(_capsule, monitor);
                if (WorkAreaGeometry.FitsWithin(remembered, sizeOnMonitor, monitor.WorkArea))
                {
                    _lastWorkArea = monitor.WorkArea;
                    _lastCapsuleSize = sizeOnMonitor;
                    return remembered;
                }
            }
        }

        if (_positionMode == IslandPositionMode.Free)
        {
            SwitchHost(IslandAppearance.FloatingIsland);
            MonitorInfo primary = MonitorQuery.Primary;
            PixelRect workArea = MonitorQuery.PrimaryWorkArea;
            double offset = DpiConversion.ToPixels(IslandSettings.DefaultSnapThresholdDip, primary.Dpi);
            PixelSize primarySize = HostSizeOn(_capsule, primary);
            _lastWorkArea = workArea;
            _lastCapsuleSize = primarySize;
            return IslandPlacement.CapsuleFor(primarySize, workArea, IslandDockEdge.Top, IslandAppearance.FloatingIsland, offset);
        }

        return ComputeDockedPosition(_dockEdge, DefaultProbe());
    }

    private PixelPoint ComputeDockedPosition(IslandDockEdge edge, PixelPoint? probe = null)
    {
        (MonitorInfo monitor, PixelRect workArea) = MonitorAt(probe ?? _islandPosition);
        PixelSize size = HostSizeOn(_capsule, monitor);
        _lastWorkArea = workArea;
        _lastCapsuleSize = size;
        return IslandPlacement.CapsuleFor(size, workArea, edge, IslandAppearance.NotchAttached, 0.0);
    }

    private PixelPoint DefaultProbe()
    {
        if (_islandPosition.X != 0.0 || _islandPosition.Y != 0.0)
        {
            return _islandPosition;
        }

        PixelRect primaryWorkArea = MonitorQuery.PrimaryWorkArea;
        return new PixelPoint(primaryWorkArea.CenterX, primaryWorkArea.CenterY);
    }

    private static PixelPoint CenterOf(PixelPoint origin, PixelSize size)
        => new(origin.X + (size.Width / 2.0), origin.Y + (size.Height / 2.0));

    private static (MonitorInfo Monitor, PixelRect WorkArea) MonitorAt(PixelPoint point)
    {
        MonitorInfo monitor = MonitorQuery.FromPoint(point);
        return (monitor, monitor.WorkArea.IsEmpty ? MonitorQuery.PrimaryWorkArea : monitor.WorkArea);
    }

    private static PixelSize HostSizeOn(IIslandCapsuleHost host, MonitorInfo monitor)
        => new(host.Width * monitor.Scale, host.Height * monitor.Scale);

    private void MarkPositionDirty() => _settingsDirty = true;
}
