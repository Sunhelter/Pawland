using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Pawland.App.Capsules;
using Pawland.Core.Capsules;
using Pawland.Core.Forms;
using Pawland.Core.Physics;
using Pawland.Core.Diagnostics;
using Pawland.Core.Settings;
using Pawland.Native.Windowing;
using Pawland.Pet;

namespace Pawland.App.Shell;

/// <summary>
/// 灵动岛与小猫咪主的协调器：把形态状态机、弹簧、显示器查询、两块收起态窗口与展开卡片串成闭环
/// （ADR-0002、ADR-0006），并把信息胶囊的调度状态映射到窗口内容上（ADR-0007）。
/// </summary>
/// <remarks>
/// <para>窗口只显示与上报指针，判定全在这里：拖拽用系统指针位置的物理像素自行跟手（不用 <c>HTCAPTION</c>），
/// 停靠交给 <see cref="IslandDocking"/>，小猫吸附交给 <see cref="SnapEvaluator"/>，位移过渡交给 <see cref="Spring2D"/>。</para>
/// <para>收起态有两种互斥的窗口宿主：悬浮胶囊态用原生 Acrylic 非分层窗口，物理刘海附着态用分层透明窗口
/// 自绘反向圆角轮廓；运行期只切换显示哪一块，不改 <c>AllowsTransparency</c>。</para>
/// <para>窗口尺寸只在槽位开关变化或外观切换时按预设档位更新一次，动画只作用于内容淡入与位移。</para>
/// <para>弹簧渲染循环挂在 <see cref="CompositionTarget.Rendering"/> 上，收敛当帧立刻退订；
/// 岛体隐藏或全屏避让时同时停掉胶囊轮询，保证空闲零功耗（AGENTS.md）。</para>
/// </remarks>
internal sealed class AppShellController : IDisposable
{
    /// <summary>悬停收起检查的间隔，仅在有展开卡片时运行。</summary>
    private static readonly TimeSpan HoverCheckInterval = TimeSpan.FromMilliseconds(60);

    /// <summary>隐藏消息窗的窗口样式：<c>WS_POPUP</c>，不显示、只接收消息。</summary>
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

    // 拖拽会话：按下时的指针与窗口原点，用于把窗口左上角维持在指针相对位置。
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

    /// <param name="settings">已加载的配置，运行期修改后由 <see cref="Save"/> 落盘。</param>
    /// <param name="store">配置存储，为 <see langword="null"/> 表示本次会话不持久化。</param>
    /// <param name="capsules">信息胶囊调度器，提供天气与额度快照及手动刷新入口。</param>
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

        // 承接取消拖拽热键与跨线程投递的隐藏消息窗，不参与显示。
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

    /// <summary>小猫可见状态变化（含关闭小猫后的解耦），供托盘菜单文案同步。</summary>
    public event EventHandler? PetVisibilityChanged;

    /// <summary>小猫当前是否可见。</summary>
    public bool IsPetVisible => _settings.Pet.Visible && _pet is not null;

    /// <summary>
    /// 启动常驻态：恢复形态与位置、创建窗口、挂上前台监听，并让胶囊调度器预填缓存。
    /// </summary>
    public void Start()
    {
        // 先建句柄再按档位设尺寸：吸附落点与默认落点都依赖按 DPI 换算的真实尺寸。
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

        // 上次隐藏小猫时留在屏幕上的常驻岛要跟着恢复，否则重启后岛与小猫一起消失（ADR-0002）。
        _islandPinned = _settings.Island.Pinned && form == PetForm.Free;
        if (form == PetForm.Islanded || _islandPinned)
        {
            _islandPosition = ResolveRestoredIslandPosition();
        }

        ApplyFormToWindows();
        _foreground.Start();
        _capsules.Start();
    }

    /// <summary>托盘「显示/隐藏小猫」：关闭时停渲染并释放猫窗，已吸附的岛按 ADR-0002 留在屏幕上。</summary>
    /// <param name="visible">目标可见状态。</param>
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
    /// 配置变化后重新应用：外观、停靠边、边距与槽位开关即时生效，并通知胶囊调度器重建服务。
    /// 供 Phase 2C 设置窗口保存后调用。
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

        bool appearanceChanged = appearance != _appearance;
        if (appearanceChanged)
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
    /// 落盘当前形态与位置。只有应用内确实改动过才写，避免退出时用旧副本覆盖用户手改的配置。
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

        // 常驻岛与小猫解耦，位置单独记忆，重启后仍按原落点显示；非常驻时清空残留坐标。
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
            // 保存失败只影响位置记忆，不能拖垮退出流程。
            _capsules.Diagnostics.Write(DateTimeOffset.Now, LogLevel.Error, "settings/save", ex);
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

    /// <summary>把外观、槽位开关与预设宽度档位应用到当前宿主；只在开关或外观变化时调用。</summary>
    private void ApplyCapsuleLayout()
    {
        bool weather = _settings.Island.WeatherCapsuleEnabled;
        bool quota = _settings.Island.AiQuotaCapsuleEnabled;

        _capsule.ApplyLayout(_appearance, weather, quota);
        _capsule.ApplyDockEdge(_dockEdge);
    }

    /// <summary>把最新快照刷到两块收起态窗口上（隐藏的那块也刷，切换外观时无空档）。</summary>
    private void UpdateCapsuleContent()
    {
        WeatherSnapshot? weather = _capsules.CurrentWeather;
        AiQuotaSnapshot? quota = _capsules.CurrentAiSnapshot;

        _floatingCapsule.UpdateContent(weather, quota);
        _notchCapsule.UpdateContent(weather, quota);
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
            // 手动刷新的失败已经落在服务层的中文状态里，这里只记录。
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

        // 拖拽或吸附过渡中关闭小猫：先回退到起始形态，避免状态机停在中间态。
        if (_machine.ActiveDrag is not null)
        {
            CancelDrag();
        }

        if (_machine.Form == PetForm.Islanded)
        {
            // 岛恢复为普通灵动岛，小猫解耦：形态回到自由态，但岛继续显示。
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

    /// <summary>按当前形态同步两块窗口的显隐与位置。</summary>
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
                // 拖拽与吸附过渡由各自流程驱动窗口，这里不插手。
                break;
        }
    }

    /// <summary>岛是否因形态本身应当显示（不看全屏避让）。</summary>
    private bool IsIslandVisibleByForm() => _machine.Form == PetForm.Islanded || _islandPinned;

    /// <summary>刷新胶囊显隐：全屏避让与磁吸预览优先于形态，同时启停后台轮询。</summary>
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

        CloseFlyout();
        _floatingCapsule.Hide();
        _notchCapsule.Hide();
        _capsules.SetActive(false);
    }

    /// <summary>在指定位置显示胶囊并刷新内容。</summary>
    /// <param name="position">胶囊左上角（物理像素）。</param>
    private void ShowIsland(PixelPoint position)
    {
        _islandPosition = position;

        if (_suppressedByFullScreen)
        {
            _floatingCapsule.Hide();
            _notchCapsule.Hide();
            _capsules.SetActive(false);
            return;
        }

        _capsule.ShowAt(position);
        UpdateCapsuleContent();
        _capsules.SetActive(true);
    }

    /// <summary>隐藏胶囊与展开卡片，用于吸附过渡与全屏避让。</summary>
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
        // 岛是否可拖动只看自身是否显示：宠物模块关闭后遗留的常驻岛也允许自由移动。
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

    /// <summary>岛态按下后沿背离停靠边的方向拖出阈值才脱岛成猫；自由模式直接跟着走。</summary>
    /// <param name="pointer">当前指针（物理像素）。</param>
    private bool ShouldDetachToPet(PixelPoint pointer)
    {
        // 只有「岛就是小猫本身」时才允许拖出成猫；关闭宠物后遗留的常驻岛只做移动。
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

    /// <summary>从岛态脱出：显示小猫并交接指针捕获，最后才隐藏胶囊。</summary>
    /// <param name="windowPosition">小猫窗口左上角（物理像素）。</param>
    private void DetachToPet(PixelPoint windowPosition)
    {
        // 顺序不能反：先隐藏胶囊会丢捕获，小猫窗口还隐藏着则捕获失败。
        EnsurePetWindow();
        _capsule.EndDragStateSilently();
        _pet?.ShowAt(windowPosition);

        if (_pet is null || !_pet.BeginPointerDrag())
        {
            // 捕获没交接成功：继续拖下去既收不到移动也收不到释放，直接回退到按下时的落点。
            _dragMode = DragMode.None;
            EndCancelHotkey();
            _capsule.CancelPointerDrag();
            _islandPosition = _islandDragOrigin;
            _capsule.MoveTo(_islandPosition);
            return;
        }

        _dragMode = DragMode.Pet;
        _islandPinned = false;

        // 岛态直接切到自由态的拖拽会话：脱岛判定已经在这里做过，不再借状态机的向下阈值。
        _machine.Restore(PetForm.Free, windowPosition);
        _machine.BeginDrag(_dragOriginPointer);
        _machine.UpdateDrag(_dragOriginPointer, windowPosition);
        HideIsland();
    }

    /// <summary>拖动岛体：钳制在工作区内，不触发停靠判定（松手时才判定）。</summary>
    /// <param name="windowPosition">目标左上角（物理像素）。</param>
    private void MoveIslandFreely(PixelPoint windowPosition)
    {
        PixelSize size = _capsule.PhysicalSize;
        MonitorInfo monitor = MonitorQuery.FromPoint(CenterOf(windowPosition, size));
        PixelRect workArea = monitor.WorkArea.IsEmpty ? MonitorQuery.PrimaryWorkArea : monitor.WorkArea;

        _islandPosition = WorkAreaGeometry.ClampToWorkArea(windowPosition, size, workArea);
        _capsule.MoveTo(_islandPosition);
    }

    /// <summary>岛体拖拽收尾：按释放点决定贴哪条边，未命中阈值则留在自由位置。</summary>
    /// <param name="pointer">释放点（物理像素）。</param>
    private void FinishIslandDrag(PixelPoint pointer)
    {
        _dragMode = DragMode.None;
        EndCancelHotkey();
        _capsule.CancelPointerDrag();

        MonitorInfo monitor = MonitorQuery.FromPoint(pointer);
        PixelRect workArea = monitor.WorkArea.IsEmpty ? MonitorQuery.PrimaryWorkArea : monitor.WorkArea;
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

            // 从拖动中的实际位置弹到停靠点：先取起点再改写目标，否则弹簧会原地不动。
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

    /// <summary>小猫拖拽收尾：按释放点判定吸附或归位，命中边则交给弹簧吸附成岛。</summary>
    /// <param name="pointer">释放点（物理像素）。</param>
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
            // 命中后统一走停靠几何：四边都能成岛，左右边也按停靠规则居中。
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
            // 吸附过渡期间保留 Esc 热键：中途取消仍能回退（ADR-0002）。
            StartSpringAnimation(_machine.SnapTarget ?? evaluation.Position, onIsland: false);
            return;
        }

        EndCancelHotkey();
        ApplyFormToWindows();
        MarkPositionDirty();
        Save();
    }

    /// <summary>按当前指针所在显示器的工作区与 DPI 做一次吸附评估。</summary>
    /// <param name="pointer">指针位置（物理像素）。</param>
    /// <param name="windowBounds">被拖拽窗口的物理矩形。</param>
    private SnapEvaluation EvaluateSnap(PixelPoint pointer, PixelRect windowBounds)
    {
        MonitorInfo monitor = MonitorQuery.FromPoint(pointer);
        PixelRect workArea = monitor.WorkArea.IsEmpty ? MonitorQuery.PrimaryWorkArea : monitor.WorkArea;

        SnapOptions options = SnapOptions.FromDip(SnapEdges.All, monitor.Scale);

        // 命中后窗口换成胶囊：按指针所在显示器的缩放换算岛宽，混合 DPI 下也能居中（ADR-0006）。
        var settledSize = new PixelSize(_capsule.Width * monitor.Scale, _capsule.Height * monitor.Scale);

        return SnapEvaluator.Evaluate(pointer, windowBounds, workArea, options, settledSize);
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

        // 首帧或计时器回退时给出一个稳妥的间隔，避免把整段停顿当成一帧积分。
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

        // 收敛当帧立即退订，静止后不再有帧回调（AGENTS.md「静止零功耗」）。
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

        MonitorInfo monitor = MonitorQuery.FromPoint(CenterOf(_islandPosition, _capsule.PhysicalSize));
        PixelRect workArea = monitor.WorkArea.IsEmpty ? MonitorQuery.PrimaryWorkArea : monitor.WorkArea;

        var capsuleBounds = new PixelRect(
            _islandPosition.X,
            _islandPosition.Y,
            _capsule.PhysicalSize.Width,
            _capsule.PhysicalSize.Height);

        // 卡片的物理尺寸按岛所在显示器换算：隐藏态窗口的 Scale 还停留在上一次显示的屏幕上。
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
        // 钩子处在系统的事件路径上：这里只投递，判定与窗口操作都放到下一轮消息。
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

    /// <summary>全屏窗口是否盖住了灵动岛当前所在显示器。</summary>
    /// <param name="fullScreenMonitor">全屏窗口的显示器范围 <c>rcMonitor</c>。</param>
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

    /// <summary>拖拽或吸附过渡中按 <c>Esc</c>：回到拖拽前的形态与位置（ADR-0002）。</summary>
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

        // 岛体拖拽没有走状态机：回到按下时的落点。
        _islandPosition = _islandDragOrigin;
        _capsule.MoveTo(_islandPosition);
        RefreshIslandVisibility();
    }

    // ---------- 位置与落点 ----------

    /// <summary>
    /// 按配置恢复位置：岛态按停靠规则落位，小猫则要求配置坐标完整落在工作区内，否则回到主屏右下角。
    /// </summary>
    /// <param name="size">小猫窗口物理尺寸。</param>
    /// <param name="form">恢复的形态。</param>
    private PixelPoint ResolveRestoredPosition(PixelSize size, out PetForm form)
    {
        form = _settings.Pet.Form is PetForm.Islanded ? PetForm.Islanded : PetForm.Free;

        if (form == PetForm.Islanded)
        {
            return ResolveRestoredIslandPosition();
        }

        // 手改配置可能写出 null / NaN / Infinity，位置校验内部要求有限数，先在这里挡掉。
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

    /// <summary>恢复岛态落点：贴边模式按停靠规则，自由模式用记忆坐标，没有记忆时贴所选边。</summary>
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
            var size = new PixelSize(_capsule.Width * monitor.Scale, _capsule.Height * monitor.Scale);

            if (WorkAreaGeometry.FitsWithin(remembered, size, monitor.WorkArea))
            {
                return remembered;
            }
        }

        return ComputeDockedPosition(_dockEdge, probe);
    }

    /// <summary>按停靠规则计算落点：取探针点所在显示器的 <c>rcWork</c>、DPI 与配置留白。</summary>
    /// <param name="edge">停靠边。</param>
    /// <param name="probe">用于判定显示器的屏幕点，省略时用当前岛位置。</param>
    private PixelPoint ComputeDockedPosition(IslandDockEdge edge, PixelPoint? probe = null)
    {
        MonitorInfo monitor = MonitorQuery.FromPoint(probe ?? _islandPosition);
        PixelRect workArea = monitor.WorkArea.IsEmpty ? MonitorQuery.PrimaryWorkArea : monitor.WorkArea;
        var size = new PixelSize(_capsule.Width * monitor.Scale, _capsule.Height * monitor.Scale);
        double margin = DpiConversion.ToPixels(_settings.Island.EdgeMarginDip, monitor.Dpi);

        return IslandPlacement.CapsuleFor(size, workArea, edge, _appearance, margin);
    }

    /// <summary>显示器判定的默认探针：有位置用位置，没有则用主屏中心。</summary>
    private PixelPoint DefaultProbe()
    {
        if (_islandPosition.X != 0.0 || _islandPosition.Y != 0.0)
        {
            return _islandPosition;
        }

        PixelRect primaryWorkArea = MonitorQuery.PrimaryWorkArea;
        return new PixelPoint(primaryWorkArea.CenterX, primaryWorkArea.CenterY);
    }

    /// <summary>
    /// 按窗口所在显示器刷新脱岛阈值：24 逻辑像素要随 DPI 换算，跨屏后旧值会偏离手感。
    /// </summary>
    /// <param name="handle">用于查询 DPI 的窗口句柄，无效时按主屏 DPI 处理。</param>
    private void RefreshDetachThreshold(IntPtr handle)
    {
        _machine.DetachThresholdPixels = DpiConversion.ToPixels(
            PetFormMachine.DefaultDetachThresholdDip,
            MonitorQuery.DpiForWindow(handle));
    }

    /// <summary>主屏工作区右下角的默认落点，留一点边距避免贴死任务栏。</summary>
    /// <param name="size">窗口物理尺寸。</param>
    private static PixelPoint DefaultFreePosition(PixelSize size)
    {
        PixelRect workArea = MonitorQuery.PrimaryWorkArea;
        double margin = DpiConversion.ToPixels(16.0, MonitorQuery.Primary.Dpi);

        return WorkAreaGeometry.DefaultFreePosition(size, workArea, margin);
    }

    /// <summary>把吸附边映射成停靠边。</summary>
    /// <param name="edge">吸附评估命中的边。</param>
    private static IslandDockEdge MapEdge(SnapEdges edge) => edge switch
    {
        SnapEdges.Bottom => IslandDockEdge.Bottom,
        SnapEdges.Left => IslandDockEdge.Left,
        SnapEdges.Right => IslandDockEdge.Right,
        _ => IslandDockEdge.Top,
    };

    /// <summary>矩形中心点，用于按位置反查所在显示器。</summary>
    private static PixelPoint CenterOf(PixelPoint origin, PixelSize size)
        => new(origin.X + (size.Width / 2.0), origin.Y + (size.Height / 2.0));

    /// <summary>拖拽尚未结束时用于落盘的窗口位置。</summary>
    private PixelPoint CurrentWindowPosition()
        => IsIslandVisibleByForm() ? _islandPosition : _rememberedFreePosition;

    /// <summary>岛体移动后同步状态机位置，避免退出时用旧坐标覆盖记忆位置。</summary>
    private void SyncMachineIslandPosition()
    {
        if (_machine.Form == PetForm.Islanded)
        {
            _machine.Restore(PetForm.Islanded, _islandPosition);
        }
    }

    private void MarkPositionDirty() => _settingsDirty = true;

    /// <summary>当前拖拽来源，决定指针事件该走哪条路径。</summary>
    private enum DragMode
    {
        /// <summary>没有进行中的拖拽。</summary>
        None,

        /// <summary>拖拽小猫本体。</summary>
        Pet,

        /// <summary>拖拽岛体。</summary>
        Island,
    }
}
