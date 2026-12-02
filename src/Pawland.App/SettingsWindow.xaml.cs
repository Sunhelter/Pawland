using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Pawland.App.SettingsUi;
using Pawland.App.Shell;
using Pawland.Native.Windowing;

namespace Pawland.App;

/// <summary>
/// 设置窗口：Windows 11 原生 Mica 材质 + Fluent 2 左侧导航与右侧卡片（ADR-0006）。
/// </summary>
/// <remarks>
/// <para>五个分组各自是一个 <see cref="ISettingsPage"/>：页面只读写共享的 <see cref="SettingsSession"/>，
/// 不自己建 HTTP 客户端、凭据存储或浏览器定位器。</para>
/// <para>关闭窗口时统一解绑事件、清空密码框并取消在途请求，避免晚到的搜索结果或刷新结果写进已销毁的界面。</para>
/// <para>Mica 与沉浸深色在 <see cref="OnSourceInitialized"/> 里通过 DWM 应用，
/// 系统不支持时由系统回退为实色背景，这里不写兼容层。</para>
/// </remarks>
internal sealed partial class SettingsWindow : Window
{
    private readonly SettingsSession _session;
    private readonly List<ISettingsPage> _pages = [];

    /// <param name="session">设置会话：配置、存储、胶囊组合根与调度器的共享上下文。</param>
    public SettingsWindow(SettingsSession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        InitializeComponent();

        _session = session;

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

    private void OnNavSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (NavList.SelectedItem is not NavEntry entry)
        {
            return;
        }

        entry.Page.Refresh();
        ContentHost.Content = entry.Page;
        ContentScroll.ScrollToTop();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        // 先解绑页面（清空密码框、停掉滑块延时应用），再让会话取消在途请求。
        foreach (ISettingsPage page in _pages)
        {
            page.Detach();
        }

        _session.Dispose();
    }

    /// <summary>左侧导航的一项：标题、矢量图标与对应的分组页。</summary>
    /// <param name="Title">导航文案。</param>
    /// <param name="Icon">15×15 视图框下的图标路径。</param>
    /// <param name="Page">分组页实例。</param>
    private sealed record NavEntry(string Title, Geometry Icon, ISettingsPage Page);
}

/// <summary>
/// 设置窗口左侧导航的矢量图标（15×15 视图框，显示尺寸 18）。用内联 <see cref="Geometry"/> 而不是图标字体，
/// 避免依赖系统字体版本，也能随主题自动换色。
/// </summary>
internal static class NavIcons
{
    /// <summary>通用设置：窗口外框加两条内容线。</summary>
    public static readonly Geometry General = Geometry.Parse(
        "M2,4 A2,2 0 0 1 4,2 H11 A2,2 0 0 1 13,4 V11 A2,2 0 0 1 11,13 H4 A2,2 0 0 1 2,11 Z " +
        "M4.5,5 H10.5 V6.4 H4.5 Z M4.5,8.2 H10.5 V9.6 H4.5 Z");

    /// <summary>陪伴外观：猫耳与头部轮廓。</summary>
    public static readonly Geometry Pet = Geometry.Parse(
        "M2.6,5.2 L2,1.6 L5.6,3.6 Z M12.4,5.2 L13,1.6 L9.4,3.6 Z " +
        "M1.6,8.4 A5.9,5.2 0 1 1 13.4,8.4 A5.9,5.2 0 1 1 1.6,8.4 Z");

    /// <summary>灵动岛：横向胶囊轮廓。</summary>
    public static readonly Geometry Island = Geometry.Parse(
        "M5,4.2 H10 A3.8,3.8 0 0 1 10,11.8 H5 A3.8,3.8 0 0 1 5,4.2 Z M5,6.2 A1.8,1.8 0 0 0 5,9.8 H10 " +
        "A1.8,1.8 0 0 0 10,6.2 Z");

    /// <summary>天气服务：云朵轮廓。</summary>
    public static readonly Geometry Weather = Geometry.Parse(
        "M4.4,12.4 A3,3 0 0 1 4.2,6.4 A4.1,4.1 0 0 1 11.6,6.6 A2.9,2.9 0 0 1 11.4,12.4 Z");

    /// <summary>模型用量：三根高低不同的柱子。</summary>
    public static readonly Geometry AiQuota = Geometry.Parse(
        "M1.8,12.6 H4.6 V8.4 H1.8 Z M6.1,12.6 H8.9 V4.4 H6.1 Z M10.4,12.6 H13.2 V6.8 H10.4 Z");
}
