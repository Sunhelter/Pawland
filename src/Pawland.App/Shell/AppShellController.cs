using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Pawland.App.Capsules;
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

    // WS_POPUP，只接收消息。
    private const int PopupWindowStyle = unchecked((int)0x80000000);

    private readonly PawlandSettings _settings;
    private readonly ISettingsStore? _store;
    private readonly Dispatcher _dispatcher;
    private readonly CapsuleCoordinator _capsules;

    private readonly Spring2D _spring = new();
    private readonly HoverLatch _hover = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private readonly IslandCapsuleWindow _floatingCapsule;
    private readonly IslandNotchWindow _notchCapsule;
    private readonly IslandFlyoutWindow _flyout;
    private readonly IslandGhostWindow _ghost;
    private readonly HwndSource _messageSource;
    private readonly DispatcherTimer _hoverTimer;
    private readonly ForegroundWindowWatcher _foreground = new();

    private IIslandCapsuleHost _capsule;
    private IslandAppearance _appearance;
    private IslandDockEdge _dockEdge;
    private IslandPositionMode _positionMode;
    private CapsuleFlyoutModel? _flyoutModel;

    // 拖拽会话：按下时的偏移、位置与起手形态。
    private bool _isDragging;
    private PixelPoint _grabOffset;
    private PixelPoint _islandPosition;
    private PixelPoint _islandDragOrigin;
    private IslandAppearance _dragOriginAppearance;
    private IslandPositionMode _dragOriginPositionMode;
    private IslandDockEdge _dragOriginDockEdge;

    private PixelPoint _springTarget;
    private bool _isSpringing;
    private long _lastFrameTimestamp;

    private bool _suppressedByFullScreen;
    private bool _pointerOverCapsule;
    private bool _pointerOverFlyout;
    private bool _cancelKeyRegistered;
    private bool _settingsDirty;
    private bool _disposed;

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
        _flyout.PointerEntered += OnFlyoutEntered;
        _flyout.PointerLeft += OnFlyoutLeft;
        _flyout.RefreshRequested += OnRefreshRequested;
        _flyout.PreferredSizeChanged += OnFlyoutPreferredSizeChanged;

        _ghost = new IslandGhostWindow();

        // 承接热键与跨线程投递，不显示。
        _messageSource = new HwndSource(new HwndSourceParameters("PawlandShellMessageWindow")
        {
            Width = 0,
            Height = 0,
            WindowStyle = PopupWindowStyle,
        });
        _messageSource.AddHook(WndProc);

        _hoverTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = HoverCheckInterval };
        _hoverTimer.Tick += OnHoverTick;

        _foreground.ForegroundWindowChanged += OnForegroundWindowChanged;

        _capsules.Updated += OnCapsulesUpdated;
        _capsules.RefreshStateChanged += OnCapsuleRefreshStateChanged;
    }

    public event EventHandler? PlacementChanged;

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

        _islandPosition = ResolveRestoredIslandPosition();

        RefreshIslandVisibility();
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
            PixelSize previousSize = _capsule.PhysicalSize;
            ApplyCapsuleLayout();
            (MonitorInfo monitor, PixelRect workArea) = MonitorAt(CenterOf(_islandPosition, previousSize));
            PixelSize targetSize = HostSizeOn(_capsule, monitor);

            _islandPosition = _appearance == IslandAppearance.NotchAttached
                ? IslandPlacement.FlushAlongHorizontalEdge(_islandPosition, previousSize, targetSize, workArea, _dockEdge)
                : IslandPlacement.SwitchSizeCentered(_islandPosition, previousSize, targetSize, workArea);
        }

        RefreshIslandVisibility();
        _capsules.ApplySettings();
        UpdateCapsuleContent();
        RefreshFlyoutIfVisible();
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

        _capsules.Updated -= OnCapsulesUpdated;
        _capsules.RefreshStateChanged -= OnCapsuleRefreshStateChanged;
        _flyout.PreferredSizeChanged -= OnFlyoutPreferredSizeChanged;
        _capsules.SetActive(false);

        _foreground.ForegroundWindowChanged -= OnForegroundWindowChanged;
        _foreground.Dispose();

        EndCancelHotkey();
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
    }

    private IIslandCapsuleHost ChooseHost(IslandAppearance appearance)
        => appearance == IslandAppearance.NotchAttached ? _notchCapsule : _floatingCapsule;

    // 只在开关、展示模式或启用来源数量变化时调用。
    private void ApplyCapsuleLayout()
    {
        bool weather = _settings.Island.IsWeatherShownOnIsland;
        bool quota = _settings.Island.IsAiQuotaShownOnIsland;

        AiQuotaSettings aiQuota = _settings.Island.AiQuota;
        AiQuotaCapsuleDisplayMode displayMode = aiQuota.DisplayStyle == AiQuotaDisplayStyle.Numeric
            ? AiQuotaCapsuleDisplayMode.SingleCarousel
            : aiQuota.CapsuleDisplayMode;

        int rings = quota ? aiQuota.CountEnabledProviders(balanceProviders: false) : 0;
        int balances = quota ? aiQuota.CountEnabledProviders(balanceProviders: true) : 0;

        // 两块宿主都刷，自动切换形态时不会先闪一帧旧尺寸。
        IIslandCapsuleHost[] hosts = [_floatingCapsule, _notchCapsule];
        foreach (IIslandCapsuleHost host in hosts)
        {
            host.ApplyLayout(weather, quota, displayMode, aiQuota.DisplayStyle, rings, balances);
            host.ApplyDockEdge(_dockEdge);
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

    // 全部铺开按展示顺序取已启用来源，与宽度统计同源。
    private List<QuotaSlotEntry> BuildQuotaEntries()
    {
        if (!_settings.Island.IsAiQuotaShownOnIsland)
        {
            return [];
        }

        AiQuotaSettings aiQuota = _settings.Island.AiQuota;
        var entries = new List<QuotaSlotEntry>(AiQuotaSettingsText.ProviderDisplayOrder.Count);

        foreach (AiQuotaProviderKind kind in AiQuotaSettingsText.ProviderDisplayOrder)
        {
            if (aiQuota.IsProviderEnabled(kind))
            {
                entries.Add(new QuotaSlotEntry(kind, _capsules.FindSnapshot(kind)));
            }
        }

        return entries;
    }

    private void OnCapsulesUpdated(object? sender, EventArgs e)
    {
        UpdateCapsuleContent();
        RefreshFlyoutIfVisible();
    }

    // 模块开关或展示模式变化后，展开卡片按最新可见页重建，避免停留在已关闭的页。
    private void RefreshFlyoutIfVisible()
    {
        if (!_flyout.IsVisible)
        {
            return;
        }

        _flyoutModel = BuildFlyoutModel();
        _flyout.SetModel(_flyoutModel);
        _flyout.MoveTo(ResolveFlyoutPlacement().Position);
    }

    private void OnFlyoutPreferredSizeChanged(object? sender, EventArgs e)
    {
        if (!_flyout.IsVisible || _isDragging)
        {
            return;
        }

        _flyout.MoveTo(ResolveFlyoutPlacement().Position);
    }

    private void OnCapsuleRefreshStateChanged(object? sender, EventArgs e)
        => _flyoutModel?.SetRefreshing(_capsules.IsRefreshing);

    private CapsuleFlyoutModel BuildFlyoutModel()
    {
        var model = new CapsuleFlyoutModel();
        bool aiConfigured = Enum.GetValues<AiQuotaProviderKind>()
            .Any(kind => _settings.Island.AiQuota.IsProviderEnabled(kind));

        model.Update(
            _capsules.CurrentWeather,
            _capsules.CurrentSnapshots,
            _settings.Island.IsWeatherShownOnIsland,
            _settings.Island.IsAiQuotaShownOnIsland,
            aiConfigured,
            DateTimeOffset.Now,
            _settings.Island.AiQuota.DisplayStyle);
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
    }

    private void HideIsland()
    {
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
            return;
        }

        StopSpringAnimation();

        _isDragging = true;
        _islandDragOrigin = _islandPosition;
        _dragOriginAppearance = _appearance;
        _dragOriginPositionMode = _positionMode;
        _dragOriginDockEdge = _dockEdge;
        _grabOffset = new PixelPoint(e.Pointer.X - _islandPosition.X, e.Pointer.Y - _islandPosition.Y);

        CloseFlyout(immediate: true);
        BeginCancelHotkey();
    }

    private void OnCapsuleMoved(object? sender, ShellPointerEventArgs e)
    {
        if (!_isDragging)
        {
            return;
        }

        PixelPoint windowPosition = new(e.Pointer.X - _grabOffset.X, e.Pointer.Y - _grabOffset.Y);
        PixelSize currentSize = _capsule.PhysicalSize;
        (MonitorInfo monitor, PixelRect workArea) = MonitorAt(CenterOf(windowPosition, currentSize));

        _islandPosition = WorkAreaGeometry.ClampToWorkArea(windowPosition, currentSize, workArea);
        _capsule.MoveTo(_islandPosition);

        // 居中模式吸回正中，自由移动模式保留当前水平位置直接贴边。
        double threshold = DpiConversion.ToPixels(_settings.Island.SnapThresholdDip, monitor.Dpi);
        PixelSize notchSize = HostSizeOn(_notchCapsule, monitor);
        IslandDockPlacement preview = IslandDocking.Resolve(
            _islandPosition,
            currentSize,
            workArea,
            threshold,
            notchSize,
            centerAlongEdge: _positionMode == IslandPositionMode.Docked);

        if (preview.Mode == IslandPositionMode.Docked)
        {
            _ghost.ShowPreview(preview.Position, _notchCapsule.Width, _notchCapsule.Height, preview.Edge);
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

        FinishIslandDrag();
    }

    private void FinishIslandDrag()
    {
        _isDragging = false;
        EndCancelHotkey();
        _capsule.CancelPointerDrag();
        _ghost.HidePreview();

        PixelSize currentSize = _capsule.PhysicalSize;
        (MonitorInfo monitor, PixelRect workArea) = MonitorAt(CenterOf(_islandPosition, currentSize));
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

            _capsule.ApplyDockEdge(_dockEdge);
            ShowIsland(from);
            StartSpringAnimation(placement.Position, from);
        }
        else
        {
            _positionMode = IslandPositionMode.Free;
            PixelPoint freePosition = placement.Position;

            if (_appearance != IslandAppearance.FloatingIsland)
            {
                PixelSize floatingSize = HostSizeOn(_floatingCapsule, monitor);
                freePosition = IslandPlacement.SwitchSizeCentered(_islandPosition, currentSize, floatingSize, workArea);
                SwitchHost(IslandAppearance.FloatingIsland);
            }

            ShowIsland(freePosition);
        }

        MarkPositionDirty();
        Save();
        PlacementChanged?.Invoke(this, EventArgs.Empty);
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
        }
    }

    // ---------- 悬停展开 ----------

    private void OnCapsuleEntered(object? sender, EventArgs e)
    {
        _pointerOverCapsule = true;
        _hover.NotifyPointerInside();
        OpenFlyout();
    }

    private void OnCapsuleLeft(object? sender, EventArgs e)
    {
        _pointerOverCapsule = false;
        if (!_pointerOverFlyout)
        {
            _hover.NotifyPointerOutside(_clock.Elapsed);
        }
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
    }

    private void OpenFlyout()
    {
        if (_isDragging || _suppressedByFullScreen)
        {
            return;
        }

        // 先按内容定高，落点再按新高度计算。
        _flyoutModel = BuildFlyoutModel();
        _flyout.SetModel(_flyoutModel);

        FlyoutPlacement placement = ResolveFlyoutPlacement();
        _flyout.ShowAt(placement.Position, placement.Direction);
        _hoverTimer.Start();
    }

    // 卡片高度随页面内容变化，落点必须按当前高度重算。
    private FlyoutPlacement ResolveFlyoutPlacement()
    {
        (MonitorInfo monitor, PixelRect workArea) = MonitorAt(CenterOf(_islandPosition, _capsule.PhysicalSize));

        var capsuleBounds = new PixelRect(
            _islandPosition.X,
            _islandPosition.Y,
            _capsule.PhysicalSize.Width,
            _capsule.PhysicalSize.Height);

        // 隐藏态窗口的 Scale 还停在上一块屏幕。
        var flyoutSize = new PixelSize(_flyout.Width * monitor.Scale, _flyout.Height * monitor.Scale);
        double gap = DpiConversion.ToPixels(CapsuleLayout.FlyoutGapDipFor(_appearance), monitor.Dpi);

        return IslandPlacement.ResolveFlyout(
            capsuleBounds,
            flyoutSize,
            workArea,
            gap,
            _appearance == IslandAppearance.NotchAttached ? _dockEdge : null);
    }

    private void CloseFlyout(bool immediate = false)
    {
        if (immediate)
        {
            _flyout.HideImmediate();
            _hoverTimer.Stop();
            _hover.Reset();
            _pointerOverFlyout = false;
            return;
        }

        if (!_flyout.IsVisible)
        {
            _hoverTimer.Stop();
            return;
        }

        _flyout.FadeOutAndHide();
        _hoverTimer.Stop();
        _hover.Reset();
        _pointerOverFlyout = false;
    }

    private void OnHoverTick(object? sender, EventArgs e)
    {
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

    // ---------- 前台切换与全屏避让 ----------

    private void OnForegroundWindowChanged(object? sender, ForegroundWindowEventArgs e)
    {
        // 只投递，判定放到下一轮消息。
        _dispatcher.BeginInvoke(RefreshForegroundState, DispatcherPriority.Background);
    }

    private void RefreshForegroundState()
    {
        if (_disposed)
        {
            return;
        }

        CloseFlyout();

        uint processId = (uint)Environment.ProcessId;
        bool coversIsland = FullScreenDetector.TryProbeForeground(processId, out FullScreenProbe probe)
            && CoversIslandMonitor(probe.Monitor);

        if (coversIsland == _suppressedByFullScreen)
        {
            return;
        }

        _suppressedByFullScreen = coversIsland;
        RefreshIslandVisibility();
    }

    private bool CoversIslandMonitor(PixelRect fullScreenMonitor)
        => MonitorQuery.FromPoint(CenterOf(_islandPosition, _capsule.PhysicalSize)).Monitor.IntersectsWith(fullScreenMonitor);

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

        return IntPtr.Zero;
    }

    private void CancelDrag()
    {
        if (!_isDragging && !_isSpringing)
        {
            return;
        }

        StopSpringAnimation();
        _isDragging = false;
        EndCancelHotkey();
        _ghost.HidePreview();
        _capsule.CancelPointerDrag();

        _positionMode = _dragOriginPositionMode;
        _dockEdge = _dragOriginDockEdge;
        SwitchHost(_dragOriginAppearance);
        _capsule.ApplyDockEdge(_dockEdge);
        ShowIsland(_islandDragOrigin);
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
            MonitorInfo monitor = MonitorQuery.FromPoint(CenterOf(remembered, _capsule.PhysicalSize));

            if (WorkAreaGeometry.FitsWithin(remembered, HostSizeOn(_capsule, monitor), monitor.WorkArea))
            {
                return remembered;
            }
        }

        if (_positionMode == IslandPositionMode.Free)
        {
            SwitchHost(IslandAppearance.FloatingIsland);
            MonitorInfo primary = MonitorQuery.Primary;
            PixelRect workArea = MonitorQuery.PrimaryWorkArea;
            double offset = DpiConversion.ToPixels(IslandSettings.DefaultSnapThresholdDip, primary.Dpi);
            return IslandPlacement.CapsuleFor(HostSizeOn(_capsule, primary), workArea, IslandDockEdge.Top, IslandAppearance.FloatingIsland, offset);
        }

        return ComputeDockedPosition(_dockEdge, DefaultProbe());
    }

    private PixelPoint ComputeDockedPosition(IslandDockEdge edge, PixelPoint? probe = null)
    {
        (MonitorInfo monitor, PixelRect workArea) = MonitorAt(probe ?? _islandPosition);
        return IslandPlacement.CapsuleFor(HostSizeOn(_capsule, monitor), workArea, edge, IslandAppearance.NotchAttached, 0.0);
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
