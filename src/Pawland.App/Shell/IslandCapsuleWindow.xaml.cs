using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Pawland.Core.Capsules;
using Pawland.Core.Forms;
using Pawland.Native.Windowing;

namespace Pawland.App.Shell;

/// <summary>
/// 灵动岛收起态胶囊窗口：固定尺寸、原生 Acrylic、非激活置顶（ADR-0006）。
/// </summary>
/// <remarks>
/// 只负责显示与把指针事件转成屏幕坐标上报，拖拽与吸附的判定都在
/// <see cref="AppShellController"/> 里，避免窗口互相引用。
/// 指针坐标取自系统而不是 WPF 事件参数：窗口不激活、且拖拽要跨屏，
/// 系统指针位置是唯一的物理像素基准（ADR-0002）。
/// </remarks>
internal sealed partial class IslandCapsuleWindow : Window
{
    private bool _isDragging;

    /// <summary>创建胶囊窗口。</summary>
    public IslandCapsuleWindow()
    {
        InitializeComponent();

        SourceInitialized += OnSourceInitialized;
        MouseLeftButtonDown += OnMouseLeftButtonDown;
        MouseMove += OnMouseMove;
        MouseLeftButtonUp += OnMouseLeftButtonUp;
        LostMouseCapture += OnLostMouseCapture;
        MouseEnter += OnMouseEnter;
        MouseLeave += OnMouseLeave;
    }

    /// <summary>指针在胶囊上按下。</summary>
    public event EventHandler<ShellPointerEventArgs>? PointerPressed;

    /// <summary>拖拽中指针移动。</summary>
    public event EventHandler<ShellPointerEventArgs>? PointerMoved;

    /// <summary>指针释放（含捕获意外丢失）。</summary>
    public event EventHandler<ShellPointerEventArgs>? PointerReleased;

    /// <summary>指针移入胶囊，用于展开卡片。</summary>
    public event EventHandler? PointerEntered;

    /// <summary>指针移出胶囊，用于延时收起卡片。</summary>
    public event EventHandler? PointerLeft;

    /// <summary>窗口原生句柄，未初始化时为 <see cref="IntPtr.Zero"/>。</summary>
    public IntPtr Handle => new WindowInteropHelper(this).Handle;

    /// <summary>当前显示器 DPI 缩放，1.0 表示 100%。</summary>
    public double Scale { get; private set; } = 1.0;

    /// <summary>胶囊的物理像素尺寸，供吸附落点按岛宽居中（ADR-0002）。</summary>
    public PixelSize PhysicalSize => new(Width * Scale, Height * Scale);

    /// <summary>
    /// 提前建好原生句柄：吸附落点要用到按 DPI 换算的真实尺寸，句柄没建好时拿不到显示器缩放。
    /// </summary>
    public void EnsureHandleCreated()
    {
        if (Handle != IntPtr.Zero)
        {
            return;
        }

        // 只建句柄、不显示：SourceInitialized 会把材质、圆角与非激活样式装好，
        // 同时拿到真实 DPI；离屏 Show 会让副屏 DPI 参与初始化，算出错的尺寸。
        _ = new WindowInteropHelper(this).EnsureHandle();
    }

    /// <summary>刷新显示的时间文本。</summary>
    /// <param name="now">当前时间，等宽数字显示到分钟。</param>
    public void UpdateClock(DateTime now)
        => ClockText.Text = now.ToString("HH:mm", CultureInfo.CurrentCulture);

    /// <summary>
    /// 按胶囊开关切换槽位显隐与固定宽度档位。
    /// </summary>
    /// <param name="weatherEnabled">是否显示天气摘要。</param>
    /// <param name="quotaEnabled">是否显示 AI 额度摘要。</param>
    /// <returns>宽度档位发生变化时为 <see langword="true"/>，调用方需按新宽度重新居中（ADR-0006）。</returns>
    public bool ApplySlots(bool weatherEnabled, bool quotaEnabled)
    {
        WeatherSlot.Visibility = CapsuleLayout.HasSlot(weatherEnabled, quotaEnabled, CapsuleSlot.Weather)
            ? Visibility.Visible
            : Visibility.Collapsed;

        QuotaSlot.Visibility = CapsuleLayout.HasSlot(weatherEnabled, quotaEnabled, CapsuleSlot.AiQuota)
            ? Visibility.Visible
            : Visibility.Collapsed;

        double width = CapsuleLayout.WidthFor(weatherEnabled, quotaEnabled);
        if (Math.Abs(Width - width) < 0.5)
        {
            return false;
        }

        // 只在槽位增减时切一次档位；刷新数据不碰窗口尺寸（AGENTS.md 红线）。
        Width = width;
        return true;
    }

    /// <summary>刷新天气摘要。</summary>
    /// <param name="snapshot">天气快照，为 <see langword="null"/> 时展示占位符。</param>
    public void UpdateWeather(WeatherSnapshot? snapshot)
    {
        WeatherGlyphText.Text = CapsuleSummary.WeatherGlyph(snapshot?.Condition ?? WeatherCondition.Unknown);
        WeatherTemperatureText.Text = CapsuleSummary.FormatWeatherTemperature(snapshot);
    }

    /// <summary>刷新额度摘要。</summary>
    /// <param name="aggregate">额度聚合结果，没有百分比窗口时展示占位符。</param>
    public void UpdateQuota(AiQuotaAggregate aggregate)
        => QuotaPercentText.Text = CapsuleSummary.FormatQuotaPercent(aggregate);

    /// <summary>把胶囊移到屏幕物理像素位置并显示；已在显示时只移动。</summary>
    /// <param name="position">窗口左上角（物理像素）。</param>
    public void ShowAt(PixelPoint position)
    {
        MoveTo(position);

        if (!IsVisible)
        {
            Show();
        }

        // 首次 Show 才真正映射窗口，建好后再定位一次避免在旧位置闪一帧。
        MoveTo(position);
    }

    /// <summary>按物理像素移动窗口，不改尺寸（AGENTS.md 红线）。</summary>
    /// <param name="position">窗口左上角（物理像素）。</param>
    public void MoveTo(PixelPoint position)
    {
        if (Handle != IntPtr.Zero)
        {
            WindowHost.TryMoveTo(Handle, position);
        }
    }

    /// <summary>
    /// 切换磁吸预览外观：拖拽到顶边附近时把胶囊显示为预期落点的半透明预览。
    /// </summary>
    /// <remarks>
    /// 这里改的是内容层与预览描边，不动 <see cref="UIElement.Opacity"/>：
    /// 胶囊是非分层窗口，窗口级透明度只会淡化文字与指示点，原生亚克力背景依然实心，
    /// 看起来反而像「实心胶囊 + 灰字」。预览期间同时关掉命中测试，避免和拖拽中的捕获抢指针。
    /// </remarks>
    /// <param name="isGhost">为 <see langword="true"/> 时进入预览态。</param>
    public void SetGhost(bool isGhost)
    {
        GhostFrame.Visibility = isGhost ? Visibility.Visible : Visibility.Collapsed;
        ContentPanel.Opacity = isGhost ? 0.72 : 1.0;
        IsHitTestVisible = !isGhost;
    }

    /// <inheritdoc />
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);

        // 跨屏后物理尺寸变了，协调器据此重新计算居中落点。
        UpdateScale();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        WindowMaterial.MakeNonActivatingToolWindow(this);
        WindowMaterial.ApplyBackdrop(this, SystemBackdropType.TransientWindow);
        UpdateScale();
    }

    private void UpdateScale()
    {
        if (Handle != IntPtr.Zero)
        {
            Scale = DpiConversion.Scale(MonitorQuery.DpiForWindow(Handle));
        }
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (CursorQuery.TryGetPosition() is not PixelPoint pointer)
        {
            return;
        }

        // 自绘拖拽：交给系统 HTCAPTION 会触发 Aero Snap，拖到顶边直接最大化（ADR-0002）。
        _isDragging = CaptureMouse();
        PointerPressed?.Invoke(this, new ShellPointerEventArgs(pointer));
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDragging || CursorQuery.TryGetPosition() is not PixelPoint pointer)
        {
            return;
        }

        PointerMoved?.Invoke(this, new ShellPointerEventArgs(pointer));
    }

    private void OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDragging)
        {
            return;
        }

        _isDragging = false;
        ReleaseMouseCapture();

        if (CursorQuery.TryGetPosition() is PixelPoint pointer)
        {
            PointerReleased?.Invoke(this, new ShellPointerEventArgs(pointer));
        }
    }

    private void OnLostMouseCapture(object sender, MouseEventArgs e)
    {
        // 捕获被抢走（例如热键弹窗）时按释放处理，避免拖拽状态卡住。
        if (!_isDragging)
        {
            return;
        }

        _isDragging = false;
        if (CursorQuery.TryGetPosition() is PixelPoint pointer)
        {
            PointerReleased?.Invoke(this, new ShellPointerEventArgs(pointer));
        }
    }

    /// <summary>
    /// 静默结束拖拽状态：脱岛时把捕获交给小猫窗口，胶囊自己不再上报释放事件，
    /// 否则隐藏胶囊引起的捕获丢失会被当成一次真实释放。
    /// </summary>
    public void EndDragStateSilently() => _isDragging = false;

    /// <summary>取消拖拽并释放捕获，用于 <c>Esc</c> 回退。</summary>
    public void CancelPointerDrag()
    {
        _isDragging = false;

        if (IsMouseCaptured)
        {
            ReleaseMouseCapture();
        }
    }

    private void OnMouseEnter(object sender, MouseEventArgs e) => PointerEntered?.Invoke(this, EventArgs.Empty);

    private void OnMouseLeave(object sender, MouseEventArgs e) => PointerLeft?.Invoke(this, EventArgs.Empty);
}
