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
using Pawland.Pet;

namespace Pawland.App.Shell;

/// <summary>
/// 灵动岛与小猫协调器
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

    private readonly PetFormMachine _machine = new(default);
    private readonly Spring2D _spring = new();
    private readonly HoverLatch _hover = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private readonly IslandCapsuleWindow _floatingCapsule;
    private readonly IslandNotchWindow _notchCapsule;
    private readonly IslandFlyoutWindow _flyout;
    private readonly HwndSource _messageSource;
    private readonly DispatcherTimer _hoverTimer;
    private readonly ForegroundWindowWatcher _foreground = new();

    private IIslandCapsuleHost _capsule;
    private IslandAppearance _appearance;
    private IslandDockEdge _dockEdge;
    private IslandPositionMode _positionMode;
    private CapsuleFlyoutModel? _flyoutModel;

    private PetWindow? _pet;

    // 拖拽会话：按下时的指针与窗口原点。
    private DragMode _dragMode;
    private PixelPoint _grabOffset;
    private PixelPoint _dragOriginPointer;
    private PixelPoint _islandPosition;
    private PixelPoint _islandDragOrigin;
    private PixelPoint _rememberedFreePosition;
    private bool _magnetPreview;
    private bool _islandPinned;
    private bool _suppressedByFullScreen;
    private bool _pointerOverCapsule;
    private bool _pointerOverFlyout;
    private bool _cancelKeyRegistered;
    private bool _settingsDirty;
    private bool _springOnIsland;
    private long _lastFrameTimestamp;
    private bool _disposed;

    public AppShellController(PawlandSettings settings, ISettingsStore? store, CapsuleCoordinator capsules)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(capsules);

        _settings = settings;
        _store = store;
        _capsules = capsules;
        _dispatcher = Dispatcher.CurrentDispatcher;

        _appearance = settings.Island.Appearance;
        _dockEdge = settings.Island.DockEdge;
        _positionMode = settings.Island.PositionMode;

        _floatingCapsule = new IslandCapsuleWindow();
        _notchCapsule = new IslandNotchWindow();
        _capsule = ChooseHost(_appearance);

        AttachCapsule(_floatingCapsule);
        AttachCapsule(_notchCapsule);

        _flyout = new IslandFlyoutWindow();
        _flyout.PointerEntered += OnFlyoutEntered;
        _flyout.PointerLeft += OnFlyoutLeft;
        _flyout.RefreshRequested += OnRefreshRequested;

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

    public event EventHandler? PetVisibilityChanged;

    public bool IsPetVisible => _settings.Pet.Visible && _pet is not null;

    /// <summary>
    /// 启动常驻态
    /// </summary>
    public void Start()
    {
        // 落点依赖按 DPI 换算的真实尺寸。
        _flyout.EnsureHandleCreated();
        _capsule.EnsureHandleCreated();
        ApplyCapsuleLayout();

        if (_settings.Pet.Visible)
        {
            EnsurePetWindow();
        }

        PixelSize referenceSize = _pet?.PhysicalSize ?? _capsule.PhysicalSize;
        PixelPoint position = ResolveRestoredPosition(referenceSize, out PetForm form);

        RefreshDetachThreshold(_capsule.Handle);

        _machine.Restore(form, position);
        _rememberedFreePosition = form == PetForm.Free ? position : DefaultFreePosition(referenceSize);
        _islandPosition = position;

        // 常驻岛随小猫一起恢复。
        _islandPinned = _settings.Island.Pinned && form == PetForm.Free;
        if (form == PetForm.Islanded || _islandPinned)
        {
            _islandPosition = ResolveRestoredIslandPosition();
        }

        ApplyFormToWindows();
        _foreground.Start();
        _capsules.Start();
    }

    /// <summary>
    /// 切换小猫显隐
    /// </summary>
    public void SetPetVisible(bool visible)
    {
        if (_settings.Pet.Visible == visible)
        {
            return;
        }

        if (visible)
        {
            ShowPet();
        }
        else
        {
            ClosePet();
        }

        _settings.Pet.Visible = visible;
        _settingsDirty = true;
        Save();
        PetVisibilityChanged?.Invoke(this, EventArgs.Empty);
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

        IslandAppearance appearance = _settings.Island.Appearance;
        _positionMode = _settings.Island.PositionMode;
        _dockEdge = _settings.Island.DockEdge;

        if (appearance != _appearance)
        {
            CloseFlyout();
            _capsule.Hide();
            _appearance = appearance;
            _capsule = ChooseHost(appearance);
            _capsule.EnsureHandleCreated();
        }

        ApplyCapsuleLayout();

        if (IsIslandVisibleByForm() || _magnetPreview)
        {
            if (_positionMode == IslandPositionMode.Docked)
            {
                _islandPosition = ComputeDockedPosition(_dockEdge);
            }

            ShowIsland(_islandPosition);
        }

        SyncMachineIslandPosition();
        _capsules.ApplySettings();
        UpdateCapsuleContent();
        MarkPositionDirty();
        Save();
    }

    /// <summary>
    /// 保存形态与位置
    /// </summary>
    public void Save()
    {
        if (_store is null || !_settingsDirty)
        {
            return;
        }

        PixelPoint position = _machine.Form is PetForm.Islanded or PetForm.Free
            ? _machine.Position
            : CurrentWindowPosition();

        _settings.Pet.Form = _machine.Form is PetForm.Islanded ? PetForm.Islanded : PetForm.Free;
        _settings.Pet.X = position.X;
        _settings.Pet.Y = position.Y;

        // 常驻岛位置单独记忆，非常驻时清空。
        _settings.Island.Pinned = _islandPinned;
        _settings.Island.PositionMode = _positionMode;
        _settings.Island.DockEdge = _dockEdge;

        bool rememberIsland = _islandPinned || _positionMode == IslandPositionMode.Free;
        _settings.Island.X = rememberIsland ? _islandPosition.X : null;
        _settings.Island.Y = rememberIsland ? _islandPosition.Y : null;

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
        _hoverTimer.Stop();

        _capsules.Updated -= OnCapsulesUpdated;
        _capsules.RefreshStateChanged -= OnCapsuleRefreshStateChanged;
        _capsules.SetActive(false);

        _foreground.ForegroundWindowChanged -= OnForegroundWindowChanged;
        _foreground.Dispose();

        EndCancelHotkey();
        _messageSource.RemoveHook(WndProc);
        _messageSource.Dispose();

        _flyout.Close();
        _floatingCapsule.Close();
        _notchCapsule.Close();
        ClosePetWindow();
    }

    // ---------- 胶囊宿主 ----------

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
        bool weather = _settings.Island.WeatherCapsuleEnabled;
        bool quota = _settings.Island.AiQuotaCapsuleEnabled;

        AiQuotaSettings aiQuota = _settings.Island.AiQuota;
        AiQuotaCapsuleDisplayMode displayMode = aiQuota.CapsuleDisplayMode;

        int rings = quota ? aiQuota.CountEnabledProviders(balanceProviders: false) : 0;
        int balances = quota ? aiQuota.CountEnabledProviders(balanceProviders: true) : 0;

        // 两块宿主都刷，切换外观时不会先闪一帧旧尺寸。
        IIslandCapsuleHost[] hosts = [_floatingCapsule, _notchCapsule];
        foreach (IIslandCapsuleHost host in hosts)
        {
            host.ApplyLayout(_appearance, weather, quota, displayMode, rings, balances);
            host.ApplyDockEdge(_dockEdge);
        }
    }

    // 隐藏的那块也刷，切换外观时无空档。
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
        if (!_settings.Island.AiQuotaCapsuleEnabled)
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

        if (_flyout.IsVisible)
        {
            _flyoutModel = BuildFlyoutModel();
            _flyout.SetModel(_flyoutModel);
        }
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
            _settings.Island.WeatherCapsuleEnabled,
            _settings.Island.AiQuotaCapsuleEnabled,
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

    // ---------- 小猫窗口生命周期 ----------

    private void ShowPet()
    {
        if (_machine.Form == PetForm.Islanded || _islandPinned)
        {
            // 岛继续留在屏幕上，小猫按记忆位置回到桌面。
            _islandPinned = IsIslandVisibleByForm();
            _machine.Restore(PetForm.Free, _rememberedFreePosition);
        }

        EnsurePetWindow();
        ApplyFormToWindows();
        _settingsDirty = true;
    }

    private void ClosePet()
    {
        StopSpringAnimation();

        // 先回退到起始形态，避免停在中间态。
        if (_machine.ActiveDrag is not null)
        {
            CancelDrag();
        }

        if (_machine.Form == PetForm.Islanded)
        {
            // 小猫解耦，岛继续显示。
            _islandPinned = true;
            _machine.Restore(PetForm.Free, _rememberedFreePosition);
        }

        _dragMode = DragMode.None;
        EndCancelHotkey();
        ClosePetWindow();
        RefreshIslandVisibility();
    }

    private void EnsurePetWindow()
    {
        if (_pet is not null)
        {
            return;
        }

        _pet = new PetWindow(PetViewFactory.CreatePlaceholder());
        _pet.EnsureHandleCreated();

        _pet.PointerPressed += OnPetPressed;
        _pet.PointerMoved += OnPetMoved;
        _pet.PointerReleased += OnPetReleased;
    }

    private void ClosePetWindow()
    {
        if (_pet is null)
        {
            return;
        }

        _pet.PointerPressed -= OnPetPressed;
        _pet.PointerMoved -= OnPetMoved;
        _pet.PointerReleased -= OnPetReleased;

        _pet.ReleaseView();
        _pet.Close();
        _pet = null;
    }

    private void HidePetWindow() => _pet?.Hide();

    // ---------- 形态与显隐 ----------

    private void ApplyFormToWindows()
    {
        switch (_machine.Form)
        {
            case PetForm.Islanded:
                _islandPinned = false;
                HidePetWindow();
                ShowIsland(_machine.Position);
                break;

            case PetForm.Free:
                _pet?.ShowAt(_machine.Position);
                _rememberedFreePosition = _machine.Position;
                RefreshIslandVisibility();
                break;

            default:
                // 过渡由各自流程驱动。
                break;
        }
    }

    // 不看全屏避让。
    private bool IsIslandVisibleByForm() => _machine.Form == PetForm.Islanded || _islandPinned;

    // 全屏避让与预览优先于形态。
    private void RefreshIslandVisibility()
    {
        if (_magnetPreview)
        {
            return;
        }

        if (!_suppressedByFullScreen && IsIslandVisibleByForm())
        {
            ShowIsland(_islandPosition);
            return;
        }

        HideIsland();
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

    // 用于吸附过渡与全屏避让。
    private void HideIsland()
    {
        CloseFlyout();
        _floatingCapsule.Hide();
        _notchCapsule.Hide();
        _capsules.SetActive(false);
    }

    // ---------- 指针与拖拽 ----------

    private void OnPetPressed(object? sender, ShellPointerEventArgs e)
    {
        if (_settings.Pet.Visible is false || _machine.Form != PetForm.Free)
        {
            _dragMode = DragMode.None;
            return;
        }

        if (!_machine.BeginDrag(e.Pointer))
        {
            _dragMode = DragMode.None;
            return;
        }

        _dragMode = DragMode.Pet;
        _dragOriginPointer = e.Pointer;
        _grabOffset = new PixelPoint(e.Pointer.X - _machine.Position.X, e.Pointer.Y - _machine.Position.Y);
        RefreshDetachThreshold(_pet?.Handle ?? IntPtr.Zero);
        CloseFlyout();
        BeginCancelHotkey();
    }

    private void OnPetMoved(object? sender, ShellPointerEventArgs e)
    {
        if (_dragMode != DragMode.Pet)
        {
            return;
        }

        PixelPoint windowPosition = new(e.Pointer.X - _grabOffset.X, e.Pointer.Y - _grabOffset.Y);

        _machine.UpdateDrag(e.Pointer, windowPosition);
        _pet?.MoveTo(windowPosition);
        UpdateMagnetPreview(e.Pointer, windowPosition);
    }

    private void OnPetReleased(object? sender, ShellPointerEventArgs e)
    {
        if (_dragMode != DragMode.Pet)
        {
            return;
        }

        FinishDrag(e.Pointer);
    }

    private void OnCapsulePressed(object? sender, ShellPointerEventArgs e)
    {
        // 常驻岛也允许自由移动。
        if (!IsIslandVisibleByForm() || _suppressedByFullScreen)
        {
            _dragMode = DragMode.None;
            return;
        }

        _dragMode = DragMode.Island;
        _dragOriginPointer = e.Pointer;
        _islandDragOrigin = _islandPosition;
        _grabOffset = new PixelPoint(e.Pointer.X - _islandPosition.X, e.Pointer.Y - _islandPosition.Y);
        RefreshDetachThreshold(_capsule.Handle);
        CloseFlyout();
        BeginCancelHotkey();
    }

    private void OnCapsuleMoved(object? sender, ShellPointerEventArgs e)
    {
        if (_dragMode != DragMode.Island)
        {
            return;
        }

        PixelPoint windowPosition = new(e.Pointer.X - _grabOffset.X, e.Pointer.Y - _grabOffset.Y);

        if (ShouldDetachToPet(e.Pointer))
        {
            DetachToPet(windowPosition);
            return;
        }

        MoveIslandFreely(windowPosition);
    }

    private void OnCapsuleReleased(object? sender, ShellPointerEventArgs e)
    {
        if (_dragMode != DragMode.Island)
        {
            return;
        }

        FinishIslandDrag(e.Pointer);
    }

    // 沿背离停靠边方向拖出阈值才脱岛。
    private bool ShouldDetachToPet(PixelPoint pointer)
    {
        // 常驻岛只做移动，不脱岛。
        if (!_settings.Pet.Visible
            || _machine.Form != PetForm.Islanded
            || _positionMode != IslandPositionMode.Docked)
        {
            return false;
        }

        double threshold = _machine.DetachThresholdPixels;
        double deltaX = pointer.X - _dragOriginPointer.X;
        double deltaY = pointer.Y - _dragOriginPointer.Y;

        return _dockEdge switch
        {
            IslandDockEdge.Top => deltaY > threshold,
            IslandDockEdge.Bottom => -deltaY > threshold,
            IslandDockEdge.Left => deltaX > threshold,
            _ => -deltaX > threshold,
        };
    }

    private void DetachToPet(PixelPoint windowPosition)
    {
        // 先显示小猫再隐藏胶囊，否则丢捕获。
        EnsurePetWindow();
        _capsule.EndDragStateSilently();
        _pet?.ShowAt(windowPosition);

        if (_pet is null || !_pet.BeginPointerDrag())
        {
            // 捕获未交接成功，回退到按下落点。
            _dragMode = DragMode.None;
            EndCancelHotkey();
            _capsule.CancelPointerDrag();
            _islandPosition = _islandDragOrigin;
            _capsule.MoveTo(_islandPosition);
            return;
        }

        _dragMode = DragMode.Pet;
        _islandPinned = false;

        // 直接切到自由态拖拽会话。
        _machine.Restore(PetForm.Free, windowPosition);
        _machine.BeginDrag(_dragOriginPointer);
        _machine.UpdateDrag(_dragOriginPointer, windowPosition);
        HideIsland();
    }

    // 钳制在工作区内，松手才判停靠。
    private void MoveIslandFreely(PixelPoint windowPosition)
    {
        PixelSize size = _capsule.PhysicalSize;
        (_, PixelRect workArea) = MonitorAt(CenterOf(windowPosition, size));

        _islandPosition = WorkAreaGeometry.ClampToWorkArea(windowPosition, size, workArea);
        _capsule.MoveTo(_islandPosition);
    }

    // 未命中阈值则留在自由位置。
    private void FinishIslandDrag(PixelPoint pointer)
    {
        _dragMode = DragMode.None;
        EndCancelHotkey();
        _capsule.CancelPointerDrag();

        (MonitorInfo monitor, PixelRect workArea) = MonitorAt(pointer);
        double margin = DpiConversion.ToPixels(_settings.Island.EdgeMarginDip, monitor.Dpi);
        double threshold = DpiConversion.ToPixels(IslandDocking.DefaultSnapThresholdDip, monitor.Dpi);

        IslandDockPlacement placement = IslandDocking.Resolve(
            _islandPosition,
            _capsule.PhysicalSize,
            workArea,
            _appearance,
            margin,
            threshold);

        _positionMode = placement.Mode;

        if (placement.Mode == IslandPositionMode.Docked)
        {
            _dockEdge = placement.Edge;
            _capsule.ApplyDockEdge(_dockEdge);

            // 先取起点再改写目标，否则弹簧不动。
            PixelPoint from = _islandPosition;
            StartSpringAnimation(placement.Position, onIsland: true, from);
            _islandPosition = placement.Position;
        }
        else
        {
            _islandPosition = placement.Position;
            _capsule.MoveTo(_islandPosition);
        }

        SyncMachineIslandPosition();
        MarkPositionDirty();
        Save();
    }

    // 命中边交给弹簧吸附成岛。
    private void FinishDrag(PixelPoint pointer)
    {
        _dragMode = DragMode.None;
        _pet?.CancelPointerDrag();
        _capsule.CancelPointerDrag();
        HideMagnetPreview();

        PixelSize size = _pet?.PhysicalSize ?? _capsule.PhysicalSize;
        PixelPoint windowPosition = new(pointer.X - _grabOffset.X, pointer.Y - _grabOffset.Y);
        PixelRect bounds = new(windowPosition.X, windowPosition.Y, size.Width, size.Height);

        SnapEvaluation evaluation = EvaluateSnap(pointer, bounds);

        if (evaluation.FormsIsland)
        {
            // 四边都能成岛，左右边同样居中。
            _dockEdge = MapEdge(evaluation.Edge);
            _positionMode = IslandPositionMode.Docked;
            _islandPosition = ComputeDockedPosition(_dockEdge, evaluation.Position);
            evaluation = new SnapEvaluation(evaluation.Edge, _islandPosition);
        }

        if (!_machine.EndDrag(windowPosition, evaluation))
        {
            EndCancelHotkey();
            ApplyFormToWindows();
            return;
        }

        if (_machine.Form == PetForm.Snapping)
        {
            // 过渡期间保留 Esc 热键。
            StartSpringAnimation(_machine.SnapTarget ?? evaluation.Position, onIsland: false);
            return;
        }

        EndCancelHotkey();
        ApplyFormToWindows();
        MarkPositionDirty();
        Save();
    }

    // 按指针所在显示器做吸附评估。
    private SnapEvaluation EvaluateSnap(PixelPoint pointer, PixelRect windowBounds)
    {
        (MonitorInfo monitor, PixelRect workArea) = MonitorAt(pointer);

        SnapOptions options = SnapOptions.FromDip(SnapEdges.All, monitor.Scale);

        // 按该显示器缩放换算岛宽。
        return SnapEvaluator.Evaluate(pointer, windowBounds, workArea, options, CapsuleSizeOn(monitor));
    }

    // ---------- 磁吸预览 ----------

    private void UpdateMagnetPreview(PixelPoint pointer, PixelPoint windowPosition)
    {
        PixelSize size = _pet?.PhysicalSize ?? _capsule.PhysicalSize;
        PixelRect bounds = new(windowPosition.X, windowPosition.Y, size.Width, size.Height);

        SnapEvaluation evaluation = EvaluateSnap(pointer, bounds);
        if (!evaluation.FormsIsland)
        {
            HideMagnetPreview();
            return;
        }

        CloseFlyout();

        if (!_magnetPreview)
        {
            _magnetPreview = true;
            _capsule.SetGhost(true);
            _capsule.ApplyDockEdge(MapEdge(evaluation.Edge));
        }

        _capsule.ShowAt(evaluation.Position);
    }

    private void HideMagnetPreview()
    {
        if (!_magnetPreview)
        {
            return;
        }

        _magnetPreview = false;
        _capsule.SetGhost(false);
        _capsule.ApplyDockEdge(_dockEdge);
        RefreshIslandVisibility();
    }

    // ---------- 弹簧吸附 ----------

    private void StartSpringAnimation(PixelPoint target, bool onIsland, PixelPoint? origin = null)
    {
        PixelPoint from = onIsland ? origin ?? _islandPosition : origin ?? _machine.Position;
        _springOnIsland = onIsland;
        _spring.SnapTo(from.X, from.Y);
        _spring.SetTarget(target.X, target.Y);

        if (_spring.IsSettled)
        {
            if (onIsland)
            {
                _islandPosition = target;
                _capsule.MoveTo(target);
            }
            else
            {
                CompleteSnap();
            }

            return;
        }

        _lastFrameTimestamp = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += OnSpringFrame;
    }

    private void StopSpringAnimation() => CompositionTarget.Rendering -= OnSpringFrame;

    private void OnSpringFrame(object? sender, EventArgs e)
    {
        long now = Stopwatch.GetTimestamp();

        // 首帧给稳妥间隔，避免把停顿当一帧。
        double delta = Math.Min((now - _lastFrameTimestamp) / (double)Stopwatch.Frequency, Spring.MaxFrameSeconds);
        _lastFrameTimestamp = now;

        bool settled = _spring.Step(delta);
        (double x, double y) = _spring.Position;

        if (_springOnIsland)
        {
            _islandPosition = new PixelPoint(x, y);
            _capsule.MoveTo(_islandPosition);
        }
        else
        {
            _pet?.MoveTo(new PixelPoint(x, y));
        }

        if (!settled)
        {
            return;
        }

        // 收敛当帧退订，静止后无帧回调。
        StopSpringAnimation();

        if (_springOnIsland)
        {
            return;
        }

        CompleteSnap();
    }

    private void CompleteSnap()
    {
        EndCancelHotkey();

        if (!_machine.CompleteSnap())
        {
            ApplyFormToWindows();
            return;
        }

        ApplyFormToWindows();
        MarkPositionDirty();
        Save();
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
        if (_magnetPreview || _suppressedByFullScreen || !IsIslandVisibleByForm() || _dragMode != DragMode.None)
        {
            return;
        }

        (MonitorInfo monitor, PixelRect workArea) = MonitorAt(CenterOf(_islandPosition, _capsule.PhysicalSize));

        var capsuleBounds = new PixelRect(
            _islandPosition.X,
            _islandPosition.Y,
            _capsule.PhysicalSize.Width,
            _capsule.PhysicalSize.Height);

        // 隐藏态窗口的 Scale 还停在上一块屏幕。
        var flyoutSize = new PixelSize(_flyout.Width * monitor.Scale, _flyout.Height * monitor.Scale);
        double gap = DpiConversion.ToPixels(CapsuleLayout.FlyoutGapDipFor(_appearance), monitor.Dpi);

        FlyoutPlacement placement = IslandPlacement.ResolveFlyout(
            capsuleBounds,
            flyoutSize,
            workArea,
            gap,
            _positionMode == IslandPositionMode.Docked ? _dockEdge : null);

        _flyoutModel = BuildFlyoutModel();
        _flyout.SetModel(_flyoutModel);
        _flyout.ShowAt(placement.Position, placement.Direction);
        _hoverTimer.Start();
    }

    private void CloseFlyout()
    {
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

    // 是否盖住岛所在显示器。
    private bool CoversIslandMonitor(PixelRect fullScreenMonitor)
    {
        PixelPoint probePoint = IsIslandVisibleByForm()
            ? CenterOf(_islandPosition, _capsule.PhysicalSize)
            : CenterOf(_machine.Position, _pet?.PhysicalSize ?? _capsule.PhysicalSize);

        return MonitorQuery.FromPoint(probePoint).Monitor.IntersectsWith(fullScreenMonitor);
    }

    // ---------- 热键与消息 ----------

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

    // 回到拖拽前的形态与位置。
    private void CancelDrag()
    {
        if (_dragMode == DragMode.None && _machine.ActiveDrag is null)
        {
            return;
        }

        StopSpringAnimation();
        _dragMode = DragMode.None;
        EndCancelHotkey();
        HideMagnetPreview();
        _pet?.CancelPointerDrag();
        _capsule.CancelPointerDrag();

        if (_machine.CancelDrag())
        {
            _islandPosition = _machine.Position;
            ApplyFormToWindows();
            return;
        }

        // 岛体拖拽不经状态机，回到按下落点。
        _islandPosition = _islandDragOrigin;
        _capsule.MoveTo(_islandPosition);
        RefreshIslandVisibility();
    }

    // ---------- 位置与落点 ----------

    // 坐标不完整落在工作区内则回主屏右下角。
    private PixelPoint ResolveRestoredPosition(PixelSize size, out PetForm form)
    {
        form = _settings.Pet.Form is PetForm.Islanded ? PetForm.Islanded : PetForm.Free;

        if (form == PetForm.Islanded)
        {
            return ResolveRestoredIslandPosition();
        }

        // 配置可能写入 NaN / Infinity，先拦截。
        if (_settings.Pet.X is double x && _settings.Pet.Y is double y
            && double.IsFinite(x) && double.IsFinite(y))
        {
            var remembered = new PixelPoint(x, y);
            MonitorInfo monitor = MonitorQuery.FromPoint(CenterOf(remembered, size));

            if (WorkAreaGeometry.FitsWithin(remembered, size, monitor.WorkArea))
            {
                return remembered;
            }
        }

        form = PetForm.Free;
        return DefaultFreePosition(size);
    }

    // 自由模式用记忆坐标。
    private PixelPoint ResolveRestoredIslandPosition()
    {
        PixelPoint probe = DefaultProbe();

        if (_positionMode == IslandPositionMode.Free
            && _settings.Island.X is double x
            && _settings.Island.Y is double y
            && double.IsFinite(x)
            && double.IsFinite(y))
        {
            var remembered = new PixelPoint(x, y);
            MonitorInfo monitor = MonitorQuery.FromPoint(CenterOf(remembered, _capsule.PhysicalSize));

            if (WorkAreaGeometry.FitsWithin(remembered, CapsuleSizeOn(monitor), monitor.WorkArea))
            {
                return remembered;
            }
        }

        return ComputeDockedPosition(_dockEdge, probe);
    }

    private PixelPoint ComputeDockedPosition(IslandDockEdge edge, PixelPoint? probe = null)
    {
        (MonitorInfo monitor, PixelRect workArea) = MonitorAt(probe ?? _islandPosition);
        double margin = DpiConversion.ToPixels(_settings.Island.EdgeMarginDip, monitor.Dpi);

        return IslandPlacement.CapsuleFor(CapsuleSizeOn(monitor), workArea, edge, _appearance, margin);
    }

    // 无位置时用主屏中心。
    private PixelPoint DefaultProbe()
    {
        if (_islandPosition.X != 0.0 || _islandPosition.Y != 0.0)
        {
            return _islandPosition;
        }

        PixelRect primaryWorkArea = MonitorQuery.PrimaryWorkArea;
        return new PixelPoint(primaryWorkArea.CenterX, primaryWorkArea.CenterY);
    }

    // 阈值随 DPI 换算。
    private void RefreshDetachThreshold(IntPtr handle)
    {
        _machine.DetachThresholdPixels = DpiConversion.ToPixels(
            PetFormMachine.DefaultDetachThresholdDip,
            MonitorQuery.DpiForWindow(handle));
    }

    // 留边距避免贴死任务栏。
    private static PixelPoint DefaultFreePosition(PixelSize size)
    {
        PixelRect workArea = MonitorQuery.PrimaryWorkArea;
        double margin = DpiConversion.ToPixels(16.0, MonitorQuery.Primary.Dpi);

        return WorkAreaGeometry.DefaultFreePosition(size, workArea, margin);
    }

    private static IslandDockEdge MapEdge(SnapEdges edge) => edge switch
    {
        SnapEdges.Bottom => IslandDockEdge.Bottom,
        SnapEdges.Left => IslandDockEdge.Left,
        SnapEdges.Right => IslandDockEdge.Right,
        _ => IslandDockEdge.Top,
    };

    // 用于按位置反查显示器。
    private static PixelPoint CenterOf(PixelPoint origin, PixelSize size)
        => new(origin.X + (size.Width / 2.0), origin.Y + (size.Height / 2.0));

    // 工作区为空时回退主屏。
    private static (MonitorInfo Monitor, PixelRect WorkArea) MonitorAt(PixelPoint point)
    {
        MonitorInfo monitor = MonitorQuery.FromPoint(point);

        return (monitor, monitor.WorkArea.IsEmpty ? MonitorQuery.PrimaryWorkArea : monitor.WorkArea);
    }

    // Width / Height 是 DIP，按缩放换算成像素。
    private PixelSize CapsuleSizeOn(MonitorInfo monitor)
        => new(_capsule.Width * monitor.Scale, _capsule.Height * monitor.Scale);

    // 拖拽未结束时用于保存的当前位置。
    private PixelPoint CurrentWindowPosition()
        => IsIslandVisibleByForm() ? _islandPosition : _rememberedFreePosition;

    // 同步状态机位置，避免退出时写旧坐标。
    private void SyncMachineIslandPosition()
    {
        if (_machine.Form == PetForm.Islanded)
        {
            _machine.Restore(PetForm.Islanded, _islandPosition);
        }
    }

    private void MarkPositionDirty() => _settingsDirty = true;

    // 指针事件交给哪条路径。
    private enum DragMode
    {
        None,

        Pet,

        Island,
    }
}
