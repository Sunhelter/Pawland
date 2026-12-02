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
using Pawland.Core.Settings;
using Pawland.Native.Windowing;
using Pawland.Pet;

namespace Pawland.App.Shell;

/// <summary>
/// 灵动岛与小猫咪主的协调器：把形态状态机、弹簧、显示器查询与两块原生窗口串成一个闭环
/// （ADR-0002、ADR-0006），并负责托盘「显示/隐藏小猫」的联动。
/// </summary>
/// <remarks>
/// <para>窗口只显示与上报指针，判定全在这里：拖拽用系统指针位置的物理像素自行跟手（不用 <c>HTCAPTION</c>），
/// 吸附交给 <see cref="SnapEvaluator"/>，位移过渡交给 <see cref="Spring2D"/>。</para>
/// <para>弹簧渲染循环挂在 <see cref="CompositionTarget.Rendering"/> 上，收敛当帧立刻退订，
/// 保证桌面空闲时没有帧回调（AGENTS.md「静止零功耗」）。</para>
/// <para>本类依赖 WPF 与窗口，因而不进 <c>Pawland.Core</c>；可测的几何与迟滞判定都放在 Core。</para>
/// </remarks>
internal sealed class AppShellController : IDisposable
{
    /// <summary>胶囊与卡片之间留白所用的逻辑像素，按 8px 网格取 8。</summary>
    private const double FlyoutGapDip = IslandPlacement.DefaultFlyoutGapDip;

    /// <summary>悬停收起检查的间隔，仅在有展开卡片时运行。</summary>
    private static readonly TimeSpan HoverCheckInterval = TimeSpan.FromMilliseconds(60);

    /// <summary>时间显示的刷新间隔，按分钟精度每秒对齐一次即可。</summary>
    private static readonly TimeSpan ClockInterval = TimeSpan.FromSeconds(1);

    /// <summary>隐藏消息窗的窗口样式：<c>WS_POPUP</c>，不显示、只接收消息。</summary>
    private const int PopupWindowStyle = unchecked((int)0x80000000);

    private readonly PawlandSettings _settings;
    private readonly ISettingsStore? _store;
    private readonly Dispatcher _dispatcher;
    private readonly CapsulePollingHost _capsules;

    private readonly PetFormMachine _machine = new(default);
    private readonly Spring2D _spring = new();
    private readonly HoverLatch _hover = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private readonly IslandCapsuleWindow _capsule;
    private readonly IslandFlyoutWindow _flyout;
    private readonly HwndSource _messageSource;
    private readonly DispatcherTimer _clockTimer;
    private readonly DispatcherTimer _hoverTimer;
    private readonly ForegroundWindowWatcher _foreground = new();

    private PetWindow? _pet;

    // 拖拽会话：按下时的指针与窗口原点，用于把窗口左上角维持在指针相对位置。
    private DragMode _dragMode;
    private PixelPoint _grabOffset;
    private PixelPoint _islandPosition;
    private PixelPoint _rememberedFreePosition;
    private bool _magnetPreview;
    private bool _islandPinned;
    private bool _suppressedByFullScreen;
    private bool _pointerOverCapsule;
    private bool _pointerOverFlyout;
    private bool _cancelKeyRegistered;
    private bool _settingsDirty;
    private long _lastFrameTimestamp;
    private bool _disposed;

    /// <param name="settings">已加载的配置，运行期修改后由 <see cref="Save"/> 落盘。</param>
    /// <param name="store">配置存储，为 <see langword="null"/> 表示本次会话不持久化。</param>
    /// <param name="capsules">天气与 AI 额度的后台轮询宿主，提供快照与手动刷新入口。</param>
    public AppShellController(PawlandSettings settings, ISettingsStore? store, CapsulePollingHost capsules)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(capsules);

        _settings = settings;
        _store = store;
        _capsules = capsules;
        _dispatcher = Dispatcher.CurrentDispatcher;

        _capsule = new IslandCapsuleWindow();
        _flyout = new IslandFlyoutWindow();

        _capsule.PointerPressed += OnCapsulePressed;
        _capsule.PointerMoved += OnCapsuleMoved;
        _capsule.PointerReleased += OnCapsuleReleased;
        _capsule.PointerEntered += OnCapsuleEntered;
        _capsule.PointerLeft += OnCapsuleLeft;

        _flyout.PointerEntered += OnFlyoutEntered;
        _flyout.PointerLeft += OnFlyoutLeft;
        _flyout.RefreshRequested += OnFlyoutRefreshRequested;

        _capsules.Updated += OnCapsulesUpdated;
        _capsules.RefreshStateChanged += OnRefreshStateChanged;

        // 承接取消拖拽热键与跨线程投递的隐藏消息窗，不参与显示。
        _messageSource = new HwndSource(new HwndSourceParameters("PawlandShellMessageWindow")
        {
            Width = 0,
            Height = 0,
            WindowStyle = PopupWindowStyle,
        });
        _messageSource.AddHook(WndProc);

        _clockTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = ClockInterval };
        _clockTimer.Tick += OnClockTick;

        _hoverTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = HoverCheckInterval };
        _hoverTimer.Tick += OnHoverTick;

        _foreground.ForegroundWindowChanged += OnForegroundWindowChanged;
    }

    /// <summary>小猫可见状态变化（含关闭小猫后的解耦），供托盘菜单文案同步。</summary>
    public event EventHandler? PetVisibilityChanged;

    /// <summary>小猫当前是否可见。</summary>
    public bool IsPetVisible => _settings.Pet.Visible && _pet is not null;

    /// <summary>
    /// 启动常驻态：恢复形态与位置、创建窗口、挂上前台监听，并启动胶囊轮询。
    /// </summary>
    public void Start()
    {
        // 两块固定尺寸窗口都要先建句柄：吸附落点与默认落点都依赖按 DPI 换算的真实尺寸。
        _flyout.EnsureHandleCreated();
        _capsule.EnsureHandleCreated();

        // 槽位要在算落点之前定下来：岛是按最终宽度居中的（ADR-0006）。
        ApplyCapsuleSlots();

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
        if (_islandPinned)
        {
            _islandPosition = ResolvePinnedIslandPosition();
        }

        ApplyFormToWindows();
        _clockTimer.Start();
        _foreground.Start();

        // 先展示磁盘缓存再按到期判定刷新；刷新结果通过 Updated 事件回到这里。
        _capsules.Start();
        RefreshCapsuleContent();
    }

    /// <summary>
    /// 设置页保存后重新应用：切换数据源、启停轮询、按新开关调整槽位与宽度，并按改动范围刷新一次。
    /// </summary>
    /// <param name="scope">本次改动影响的胶囊范围；为 <see cref="CapsuleRefreshScope.None"/> 时只应用不刷新。</param>
    public void ApplySettings(CapsuleRefreshScope scope)
    {
        _capsules.ApplySettings();
        SyncCapsuleSlots();
        RefreshCapsuleContent();
        RefreshAfterSettingsChanged(scope);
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
        _settings.Island.X = _islandPinned ? _islandPosition.X : null;
        _settings.Island.Y = _islandPinned ? _islandPosition.Y : null;

        try
        {
            _store.Save(_settings);
            _settingsDirty = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 保存失败只影响位置记忆，不能拖垮退出流程。
            Debug.WriteLine($"保存配置失败：{ex.Message}");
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
        _clockTimer.Stop();
        _hoverTimer.Stop();

        _capsules.Updated -= OnCapsulesUpdated;
        _capsules.RefreshStateChanged -= OnRefreshStateChanged;
        _flyout.RefreshRequested -= OnFlyoutRefreshRequested;

        _foreground.ForegroundWindowChanged -= OnForegroundWindowChanged;
        _foreground.Dispose();

        EndCancelHotkey();
        _messageSource.RemoveHook(WndProc);
        _messageSource.Dispose();

        _flyout.Close();
        _capsule.Close();
        ClosePetWindow();
    }

    // ---------- 信息胶囊 ----------

    /// <summary>按开关切换收起态槽位，只改一次窗口宽度档位，不参与内容刷新。</summary>
    /// <returns>宽度档位是否发生变化。</returns>
    private bool ApplyCapsuleSlots()
        => _capsule.ApplySlots(
            _settings.Island.WeatherCapsuleEnabled,
            _settings.Island.AiQuotaCapsuleEnabled);

    /// <summary>
    /// 开关变化后同步槽位，宽度档位变了就按当前显示器重新居中。
    /// </summary>
    private void SyncCapsuleSlots()
    {
        if (!ApplyCapsuleSlots())
        {
            return;
        }

        RecenterIsland();
    }

    /// <summary>宽度档位变化后把岛贴回当前显示器工作区顶边居中（不改尺寸以外的任何窗口状态）。</summary>
    private void RecenterIsland()
    {
        // 拖动或磁吸预览中不抢位置：松手后由吸附流程按新宽度落点。
        if (_dragMode != DragMode.None || _magnetPreview || !IsIslandVisibleByForm())
        {
            return;
        }

        MonitorInfo monitor = MonitorQuery.FromPoint(CenterOf(_islandPosition, _capsule.PhysicalSize));
        PixelRect workArea = monitor.WorkArea.IsEmpty ? MonitorQuery.PrimaryWorkArea : monitor.WorkArea;

        var size = new PixelSize(_capsule.Width * monitor.Scale, _capsule.Height * monitor.Scale);
        _islandPosition = IslandPlacement.CapsuleTopCenter(size, workArea);

        if (_capsule.IsVisible)
        {
            _capsule.ShowAt(_islandPosition);
        }

        MarkPositionDirty();
    }

    /// <summary>把最新快照写进收起态摘要与展开卡片。</summary>
    private void RefreshCapsuleContent()
    {
        WeatherSnapshot? weather = _capsules.Weather.Current;
        IReadOnlyList<AiQuotaSnapshot> snapshots = _capsules.Quota.CurrentSnapshots;

        _capsule.UpdateWeather(weather);
        _capsule.UpdateQuota(AiQuotaAggregate.Create(snapshots));

        AiQuotaSettings quota = _settings.Island.AiQuota;

        _flyout.Model.Update(
            weather,
            snapshots,
            _settings.Island.WeatherCapsuleEnabled,
            _settings.Island.AiQuotaCapsuleEnabled,
            quota.GeminiWebEnabled || quota.WorkBuddyEnabled || quota.OpenCodeGoEnabled || quota.AntigravityWebEnabled,
            DateTimeOffset.Now);

        _flyout.Model.SetRefreshing(_capsules.IsRefreshing);
    }

    private void OnCapsulesUpdated(object? sender, EventArgs e) => RefreshCapsuleContent();

    private void OnRefreshStateChanged(object? sender, EventArgs e)
    {
        if (!_disposed)
        {
            _flyout.Model.SetRefreshing(_capsules.IsRefreshing);
        }
    }

    /// <summary>卡片内的手动刷新：忽略刷新间隔，只刷已开启的胶囊。</summary>
    private async void OnFlyoutRefreshRequested(object? sender, EventArgs e)
    {
        try
        {
            await _capsules.RefreshEnabledAsync();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 手动刷新失败已经由服务层转成界面提示，这里只记录，不让事件回调把异常抛到消息循环。
            Debug.WriteLine($"手动刷新失败：{ex.Message}");
        }
    }

    /// <summary>设置保存后按改动范围立即刷新一次，让用户马上看到新数据源或新开关的结果。</summary>
    /// <param name="scope">需要刷新的胶囊范围。</param>
    private async void RefreshAfterSettingsChanged(CapsuleRefreshScope scope)
    {
        try
        {
            await _capsules.RefreshAsync(scope);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Debug.WriteLine($"设置保存后刷新失败：{ex.Message}");
        }
    }

    /// <summary>显示小猫：岛态遗留的常驻岛保留，小猫回到记忆位置（ADR-0002 的模块解耦）。</summary>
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

    /// <summary>关闭小猫：停止渲染、释放视图并关窗；已吸附的岛转为常驻岛不收起。</summary>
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

    /// <summary>刷新胶囊显隐：全屏避让与磁吸预览优先于形态。</summary>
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
        _capsule.Hide();
    }

    /// <summary>在指定位置显示胶囊并刷新时间。</summary>
    /// <param name="position">胶囊左上角（物理像素）。</param>
    private void ShowIsland(PixelPoint position)
    {
        _islandPosition = position;

        if (_suppressedByFullScreen)
        {
            _capsule.Hide();
            return;
        }

        _capsule.ShowAt(position);
        _capsule.UpdateClock(DateTime.Now);
    }

    /// <summary>隐藏胶囊与展开卡片，用于吸附过渡与全屏避让。</summary>
    private void HideIsland()
    {
        CloseFlyout();
        _capsule.Hide();
    }

    // ---------- 小猫窗口生命周期 ----------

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
        // 岛态向下拖离成猫需要小猫模块存在；模块关闭时岛保持常驻、不参与拖拽。
        if (_settings.Pet.Visible is false || _machine.Form != PetForm.Islanded)
        {
            _dragMode = DragMode.None;
            return;
        }

        if (!_machine.BeginDrag(e.Pointer))
        {
            _dragMode = DragMode.None;
            return;
        }

        _dragMode = DragMode.Island;
        _grabOffset = new PixelPoint(e.Pointer.X - _machine.Position.X, e.Pointer.Y - _machine.Position.Y);
        RefreshDetachThreshold(_capsule.Handle);
        CloseFlyout();
        BeginCancelHotkey();
    }

    private void OnCapsuleMoved(object? sender, ShellPointerEventArgs e)
    {
        if (_dragMode is not (DragMode.Island or DragMode.Pet))
        {
            return;
        }

        PixelPoint windowPosition = new(e.Pointer.X - _grabOffset.X, e.Pointer.Y - _grabOffset.Y);

        if (_dragMode == DragMode.Island)
        {
            if (!_machine.UpdateDrag(e.Pointer, windowPosition))
            {
                // 还没拖离阈值：岛待在原处，避免轻点就把岛弹走。
                return;
            }

            // 刚脱岛：先把小猫显示出来并接管指针捕获，最后才隐藏胶囊。
            // 顺序反了会因为胶囊隐藏而丢捕获，或因为窗口还隐藏着而捕获失败。
            EnsurePetWindow();
            _capsule.EndDragStateSilently();
            _pet?.ShowAt(windowPosition);

            if (_pet is null || !_pet.BeginPointerDrag())
            {
                // 捕获没交接成功：继续拖下去既收不到移动也收不到释放，
                // 会卡在 Dragging 与系统级 Esc 热键上，直接回退到拖拽起点。
                _dragMode = DragMode.Pet;
                CancelDrag();
                return;
            }

            _dragMode = DragMode.Pet;
            _islandPinned = false;
            HideIsland();
        }
        else
        {
            _machine.UpdateDrag(e.Pointer, windowPosition);
            _pet?.ShowAt(windowPosition);
        }

        UpdateMagnetPreview(e.Pointer, windowPosition);
    }

    private void OnCapsuleReleased(object? sender, ShellPointerEventArgs e)
    {
        if (_dragMode is not (DragMode.Island or DragMode.Pet))
        {
            return;
        }

        FinishDrag(e.Pointer);
    }

    /// <summary>拖拽收尾：按释放点判定吸附或归位，命中顶边则交给弹簧吸附成岛。</summary>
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

        if (!_machine.EndDrag(windowPosition, evaluation))
        {
            EndCancelHotkey();
            ApplyFormToWindows();
            return;
        }

        if (_machine.Form == PetForm.Snapping)
        {
            // 吸附过渡期间保留 Esc 热键：中途取消仍能回退（ADR-0002）。
            StartSpringAnimation();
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

        // 顶边命中后窗口换成胶囊：按指针所在显示器的缩放换算岛宽，混合 DPI 下也能居中（ADR-0006）。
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
        RefreshIslandVisibility();
    }

    // ---------- 弹簧吸附 ----------

    private void StartSpringAnimation()
    {
        if (_machine.SnapTarget is not PixelPoint target)
        {
            ApplyFormToWindows();
            return;
        }

        PixelPoint from = _machine.Position;
        _spring.SnapTo(from.X, from.Y);
        _spring.SetTarget(target.X, target.Y);

        if (_spring.IsSettled)
        {
            CompleteSnap();
            return;
        }

        _lastFrameTimestamp = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += OnSpringFrame;
    }

    private void StopSpringAnimation()
    {
        CompositionTarget.Rendering -= OnSpringFrame;
    }

    private void OnSpringFrame(object? sender, EventArgs e)
    {
        long now = Stopwatch.GetTimestamp();

        // 首帧或计时器回退时给出一个稳妥的间隔，避免把整段停顿当成一帧积分。
        double delta = Math.Min((now - _lastFrameTimestamp) / (double)Stopwatch.Frequency, Spring.MaxFrameSeconds);
        _lastFrameTimestamp = now;

        bool settled = _spring.Step(delta);
        (double x, double y) = _spring.Position;
        _pet?.MoveTo(new PixelPoint(x, y));

        if (!settled)
        {
            return;
        }

        // 收敛当帧立即退订，静止后不再有帧回调（AGENTS.md「静止零功耗」）。
        StopSpringAnimation();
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
        double gap = DpiConversion.ToPixels(FlyoutGapDip, MonitorQuery.DpiForWindow(_capsule.Handle));

        _flyout.ShowAt(IslandPlacement.FlyoutBelow(capsuleBounds, flyoutSize, workArea, gap));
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

    private void OnClockTick(object? sender, EventArgs e)
    {
        if (_capsule.IsVisible)
        {
            _capsule.UpdateClock(DateTime.Now);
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
            ApplyFormToWindows();
        }
    }

    // ---------- 位置与落点 ----------

    /// <summary>
    /// 按配置恢复位置：配置里的位置落在某块显示器工作区内才采用，否则回到主屏右下角（ADR-0002）。
    /// </summary>
    /// <param name="size">窗口物理尺寸，用于判断是否完整落在工作区内。</param>
    /// <param name="form">恢复的形态。</param>
    private PixelPoint ResolveRestoredPosition(PixelSize size, out PetForm form)
    {
        form = _settings.Pet.Form is PetForm.Islanded ? PetForm.Islanded : PetForm.Free;

        // 手改配置可能写出 null / NaN / Infinity，位置校验内部要求有限数，先在这里挡掉。
        if (_settings.Pet.X is double x && _settings.Pet.Y is double y
            && double.IsFinite(x) && double.IsFinite(y))
        {
            var remembered = new PixelPoint(x, y);
            PixelSize centerSize = form == PetForm.Islanded ? _capsule.PhysicalSize : size;
            MonitorInfo monitor = MonitorQuery.FromPoint(CenterOf(remembered, centerSize));

            if (form == PetForm.Islanded)
            {
                // 岛态一律贴回目标显示器工作区顶边居中（ADR-0006），不依赖上次的像素点。
                PixelRect workArea = monitor.WorkArea.IsEmpty ? MonitorQuery.PrimaryWorkArea : monitor.WorkArea;
                var capsuleSize = new PixelSize(_capsule.Width * monitor.Scale, _capsule.Height * monitor.Scale);

                return IslandPlacement.CapsuleTopCenter(capsuleSize, workArea);
            }

            if (WorkAreaGeometry.FitsWithin(remembered, size, monitor.WorkArea))
            {
                return remembered;
            }
        }

        form = PetForm.Free;
        return DefaultFreePosition(size);
    }

    /// <summary>
    /// 恢复常驻岛落点：配置里的位置仍在某块显示器工作区内时按该屏 DPI 校验并贴回顶边居中，否则贴回主屏顶边居中。
    /// </summary>
    private PixelPoint ResolvePinnedIslandPosition()
    {
        PixelSize primarySize = _capsule.PhysicalSize;

        if (_settings.Island.X is double x && _settings.Island.Y is double y
            && double.IsFinite(x) && double.IsFinite(y))
        {
            var remembered = new PixelPoint(x, y);
            MonitorInfo monitor = MonitorQuery.FromPoint(CenterOf(remembered, primarySize));
            var capsuleSize = new PixelSize(_capsule.Width * monitor.Scale, _capsule.Height * monitor.Scale);

            if (WorkAreaGeometry.FitsWithin(remembered, capsuleSize, monitor.WorkArea))
            {
                return IslandPlacement.CapsuleTopCenter(capsuleSize, monitor.WorkArea);
            }
        }

        PixelRect primaryWorkArea = MonitorQuery.PrimaryWorkArea;

        return IslandPlacement.CapsuleTopCenter(primarySize, primaryWorkArea);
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

    /// <summary>矩形中心点，用于按位置反查所在显示器。</summary>
    private static PixelPoint CenterOf(PixelPoint origin, PixelSize size)
        => new(origin.X + (size.Width / 2.0), origin.Y + (size.Height / 2.0));

    /// <summary>拖拽尚未结束时用于落盘的窗口位置。</summary>
    private PixelPoint CurrentWindowPosition()
        => _machine.Form == PetForm.Islanded ? _islandPosition : _rememberedFreePosition;

    private void MarkPositionDirty() => _settingsDirty = true;

    /// <summary>当前拖拽来源，决定指针事件该走哪条路径。</summary>
    private enum DragMode
    {
        /// <summary>没有进行中的拖拽。</summary>
        None,

        /// <summary>拖拽小猫本体。</summary>
        Pet,

        /// <summary>按住岛体、尚未脱岛。</summary>
        Island,
    }
}
