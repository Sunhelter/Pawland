using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Pawland.App.SettingsUi;
using Pawland.App.Shell;
using Pawland.Native.Windowing;

namespace Pawland.App;

/// <summary>
/// 设置窗口：Windows 11 原生 Mica 材质 + Fluent 2 左侧导航与右侧卡片（ADR-0006）。
/// </summary>
/// <remarks>
/// <para>五个分组各自是一个 <see cref="ISettingsPage"/>：页面通过共享的 <see cref="SettingsSession"/>
/// 读写配置与触发实时刷新，不直接持有 HTTP 客户端或安全存储。</para>
/// <para>关闭窗口时统一解绑事件、清空密码框并取消在途请求，避免晚到的搜索结果或刷新结果写入已销毁的界面。</para>
/// <para>Mica 与沉浸深色在 <see cref="OnSourceInitialized"/> 里通过 DWM 应用，
/// 系统不支持时由系统回退为实色背景，这里不写兼容层。</para>
/// </remarks>
internal sealed partial class SettingsWindow : Window
{
    /// <summary>提示浮层的停留时长；到期淡出后计时器即停，空闲时不产生任何调度。</summary>
    private static readonly TimeSpan HintDuration = TimeSpan.FromSeconds(3);

    private readonly SettingsSession _session;
    private readonly List<ISettingsPage> _pages = [];
    private readonly DispatcherTimer _hintTimer;

    /// <summary>初始化设置窗口并创建五个设置导航页。</summary>
    /// <param name="session">设置会话：配置、存储、胶囊组合根与调度器的共享上下文。</param>
    public SettingsWindow(SettingsSession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        InitializeComponent();

        _session = session;

        _hintTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = HintDuration,
        };
        _hintTimer.Tick += OnHintTimerTick;

        NavVersionText.Text = $"桌面伴侣 · v{Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.1"}";

        var entries = new List<NavEntry>
        {
            AddPage("通用设置", NavIcons.General, new GeneralPage(session)),
            AddPage("陪伴外观", NavIcons.Pet, new PetPage()),
            AddPage("灵动岛", NavIcons.Island, new IslandPage(session)),
            AddPage("天气服务", NavIcons.Weather, new WeatherPage(session)),
            AddPage("模型用量", NavIcons.AiQuota, new AiQuotaPage(session)),
        };

        NavList.ItemsSource = entries;
        NavList.SelectedIndex = 0;

        Closed += OnWindowClosed;
    }

    /// <summary>同步小猫一行的状态文案，托盘切换可见性后由组合根调用。</summary>
    /// <param name="visible">小猫当前是否显示。</param>
    public void UpdatePetState(bool visible) => _session.NotifyPetVisibility(visible);

    /// <summary>在窗口顶部浮出一条一次性提示，3 秒后自动淡出。</summary>
    /// <param name="text">提示文本；为空时立即收起当前提示。</param>
    /// <remarks>浮层独立于滚动内容，弹出与收起都不改变任何卡片的尺寸与位置。</remarks>
    internal void ShowHint(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            HideHint();
            return;
        }

        HintToastText.Text = text;
        HintToast.Visibility = Visibility.Visible;
        HintToast.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(120)));

        _hintTimer.Stop();
        _hintTimer.Start();
    }

    /// <inheritdoc />
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        WindowMaterial.ApplyBackdrop(this, SystemBackdropType.MainWindow);
    }

    private NavEntry AddPage(string title, Geometry icon, ISettingsPage page)
    {
        _pages.Add(page);
        return new NavEntry(title, icon, page);
    }

    /// <summary>提示到期：停表并淡出。</summary>
    private void OnHintTimerTick(object? sender, EventArgs e)
    {
        _hintTimer.Stop();
        HideHint();
    }

    /// <summary>淡出并收起浮层。</summary>
    /// <remarks>淡出期间若来了新提示，计时器会重新启动，旧的收起动作不再把新提示带走。</remarks>
    private void HideHint()
    {
        _hintTimer.Stop();

        if (HintToast.Visibility != Visibility.Visible)
        {
            return;
        }

        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(160));
        fade.Completed += (_, _) =>
        {
            if (!_hintTimer.IsEnabled)
            {
                HintToast.Visibility = Visibility.Collapsed;
            }
        };

        HintToast.BeginAnimation(OpacityProperty, fade);
    }

    private void OnNavSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (NavList.SelectedItem is not NavEntry entry)
        {
            return;
        }

        // 先挂进窗口内容宿主再刷新，使页面和卡片在 Refresh 时即可经 Window.GetWindow 找到所属窗口。
        ContentHost.Content = entry.Page;
        entry.Page.Refresh();
        ContentScroll.ScrollToTop();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _hintTimer.Stop();
        _hintTimer.Tick -= OnHintTimerTick;

        // 先解绑页面（清空密码框、停掉滑块延时应用），再让会话取消在途请求。
        foreach (ISettingsPage page in _pages)
        {
            page.Detach();
        }

        _session.Dispose();
    }

    /// <summary>左侧导航的一项：标题、矢量图标与对应的分组页。</summary>
    /// <param name="Title">导航文案。</param>
    /// <param name="Icon">24×24 视图框下的线性描边图标路径。</param>
    /// <param name="Page">分组页实例。</param>
    private sealed record NavEntry(string Title, Geometry Icon, ISettingsPage Page);
}

/// <summary>
/// 设置窗口左侧导航的矢量图标（24×24 视图框，线性描边，显示尺寸 18）。
/// 对照设计稿 <c>03-1-settings-general.html</c> 的 5 个图标语义（<c>tune</c> / <c>pets</c> /
/// <c>dock_to_bottom</c> / <c>partly_cloudy_day</c> / <c>monitoring</c>），
/// 用内联 <see cref="Geometry"/> 而不是图标字体，避免依赖系统字体版本，也能随主题自动换色。
/// </summary>
internal static class NavIcons
{
    /// <summary>通用设置（tune）：三条带圆环滑块的水平调节线。</summary>
    public static readonly Geometry General = Geometry.Parse(
        "M 3.5 6 H 12.9 M 17.1 6 H 20.5 " +
        "M 15 3.9 A 2.1 2.1 0 1 0 15 8.1 A 2.1 2.1 0 1 0 15 3.9 Z " +
        "M 3.5 12 H 6.9 M 11.1 12 H 20.5 " +
        "M 9 9.9 A 2.1 2.1 0 1 0 9 14.1 A 2.1 2.1 0 1 0 9 9.9 Z " +
        "M 3.5 18 H 12.9 M 17.1 18 H 20.5 " +
        "M 15 15.9 A 2.1 2.1 0 1 0 15 20.1 A 2.1 2.1 0 1 0 15 15.9 Z");

    /// <summary>陪伴外观（pets）：四趾肉垫与主掌垫的线性爪印。</summary>
    public static readonly Geometry Pet = Geometry.Parse(
        "M 4.8 9 A 1.7 2.2 0 1 0 4.8 13.4 A 1.7 2.2 0 1 0 4.8 9 Z " +
        "M 9.2 4.5 A 1.8 2.3 0 1 0 9.2 9.1 A 1.8 2.3 0 1 0 9.2 4.5 Z " +
        "M 14.8 4.5 A 1.8 2.3 0 1 0 14.8 9.1 A 1.8 2.3 0 1 0 14.8 4.5 Z " +
        "M 19.2 9 A 1.7 2.2 0 1 0 19.2 13.4 A 1.7 2.2 0 1 0 19.2 9 Z " +
        "M 12 11.4 C 9.3 11.4 6.6 14.1 6.6 16.9 C 6.6 18.7 8.0 19.8 9.7 19.8 " +
        "C 10.6 19.8 11.3 19.3 12 19.3 C 12.7 19.3 13.4 19.8 14.3 19.8 " +
        "C 16.0 19.8 17.4 18.7 17.4 16.9 C 17.4 14.1 14.7 11.4 12 11.4 Z");

    /// <summary>灵动岛（dock_to_bottom）：圆角屏幕框与停靠栏分隔线。</summary>
    public static readonly Geometry Island = Geometry.Parse(
        "M 6 4 H 18 A 2.5 2.5 0 0 1 20.5 6.5 V 17.5 A 2.5 2.5 0 0 1 18 20 " +
        "H 6 A 2.5 2.5 0 0 1 3.5 17.5 V 6.5 A 2.5 2.5 0 0 1 6 4 Z " +
        "M 3.5 15.2 H 20.5");

    /// <summary>天气服务（partly_cloudy_day）：云后太阳与多云轮廓。</summary>
    public static readonly Geometry Weather = Geometry.Parse(
        "M 15.5 3.2 V 4.5 M 19.8 5.2 L 18.8 6.1 M 21.3 9.2 H 20.0 M 11.5 5.2 L 12.4 6.1 " +
        "M 12.6 9.8 A 3.1 3.1 0 1 1 18.3 10.9 " +
        "M 7.5 19.2 H 16.4 A 3.1 3.1 0 0 0 16.6 13.0 A 4.4 4.4 0 0 0 8.2 12.0 A 3.4 3.4 0 0 0 7.5 19.2 Z");

    /// <summary>模型用量（monitoring）：上升趋势折线与底部四根柱条。</summary>
    public static readonly Geometry AiQuota = Geometry.Parse(
        "M 4 12.2 L 9.2 7.4 L 13.6 10.8 L 19.8 4.8 " +
        "M 16.6 4.8 H 19.8 V 8.0 " +
        "M 5.2 19.5 V 15.0 M 10.2 19.5 V 12.2 M 15.2 19.5 V 14.0 M 19.6 19.5 V 11.2");
}
