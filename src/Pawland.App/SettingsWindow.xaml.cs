using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Pawland.App.Diagnostics;
using Pawland.App.SettingsUi;
using Pawland.App.Shell;
using Pawland.Core.Settings;
using Pawland.Native.Windowing;

namespace Pawland.App;

/// <summary>
/// 应用设置窗口
/// </summary>
internal sealed partial class SettingsWindow : Window
{
    private static readonly TimeSpan HintDuration = TimeSpan.FromSeconds(3);

    private readonly SettingsSession _session;
    private readonly List<ISettingsPage> _pages = [];
    private readonly DispatcherTimer _hintTimer;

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

        string version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.1";
        if (AppBuildProfile.Current.IsDebug)
        {
            Title = "Pawland 设置（开发版）";
        }

        NavVersionText.Text = AppBuildProfile.Current.IsDebug
            ? $"桌面灵动岛 · v{version} · 开发版"
            : $"桌面灵动岛 · v{version}";

        var entries = new List<NavEntry>
        {
            AddPage(SettingsSection.General, "通用设置", NavIcons.General, new GeneralPage(session)),
            AddPage(SettingsSection.Island, "灵动岛", NavIcons.Island, new IslandPage(session)),
            AddPage(SettingsSection.Weather, "天气服务", NavIcons.Weather, new WeatherPage(session)),
            AddPage(SettingsSection.AiQuota, "模型用量", NavIcons.AiQuota, new AiQuotaPage(session)),
        };

        NavList.ItemsSource = entries;
        NavList.SelectedIndex = 0;

        Closed += OnWindowClosed;
    }

    /// <summary>
    /// 同步灵动岛拖拽后的定位形态
    /// </summary>
    public void UpdateIslandPlacement() => _session.NotifyPlacementChanged();

    /// <summary>
    /// 切换到指定设置导航页
    /// </summary>
    public void NavigateTo(SettingsSection section)
    {
        if (NavList.ItemsSource is not IEnumerable<NavEntry> entries)
        {
            return;
        }

        foreach (NavEntry entry in entries)
        {
            if (entry.Section != section)
            {
                continue;
            }

            if (ReferenceEquals(NavList.SelectedItem, entry))
            {
                entry.Page.Refresh();
            }
            else
            {
                NavList.SelectedItem = entry;
            }

            return;
        }
    }

    /// <summary>
    /// 在主题切换重套模板前后保留内容区滚动位置
    /// </summary>
    internal void PreserveScrollOffset(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);

        double offset = ContentScroll.VerticalOffset;
        action();

        if (offset <= 0.0 || _session.IsClosed)
        {
            return;
        }

        RestoreVerticalOffset(offset);

        // 若主题资源切换后的模板重建延后至下一帧完成度量，在布局就绪后再次对齐滚动位置。
        Dispatcher.BeginInvoke(
            DispatcherPriority.Loaded,
            () => RestoreVerticalOffset(offset));
    }

    /// <summary>
    /// 在窗口顶部显示非模态提示
    /// </summary>
    internal void ShowHint(string? text)
    {
        // 浮层提示统一不带句末句号，避免同一入口出现两种标点口径。
        string normalized = text?.Trim().TrimEnd('。') ?? string.Empty;

        if (normalized.Length == 0)
        {
            HideHint();
            return;
        }

        HintToastText.Text = normalized;
        HintToast.Visibility = Visibility.Visible;
        HintToast.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(120)));

        _hintTimer.Stop();
        _hintTimer.Start();
    }

    /// <summary>
    /// 向所属设置窗口发送顶部浮层提示
    /// </summary>
    internal static bool TryShowHint(DependencyObject source, string? text)
    {
        if (Window.GetWindow(source) is not SettingsWindow window)
        {
            return false;
        }

        window.ShowHint(text);
        return true;
    }

    /// <summary>
    /// 读取控件上的非空字符串 Tag
    /// </summary>
    internal static bool TryReadTag(object? sender, out string tag)
    {
        tag = sender is FrameworkElement { Tag: string value } ? value : string.Empty;
        return tag.Length > 0;
    }

    /// <summary>
    /// 读取并解析控件 Tag 对应的枚举值
    /// </summary>
    internal static bool TryParseTag<TEnum>(object? sender, out TEnum value)
        where TEnum : struct, Enum
    {
        if (TryReadTag(sender, out string tag) && Enum.TryParse(tag, out value))
        {
            return true;
        }

        value = default;
        return false;
    }

    /// <summary>
    /// 按枚举 Tag 选中下拉列表对应项
    /// </summary>
    internal static bool SelectComboItemByTag<TEnum>(ComboBox comboBox, TEnum value)
        where TEnum : struct, Enum
    {
        foreach (object item in comboBox.Items)
        {
            if (item is ComboBoxItem combo
                && TryParseTag(combo, out TEnum candidate)
                && EqualityComparer<TEnum>.Default.Equals(candidate, value))
            {
                comboBox.SelectedItem = combo;
                return true;
            }
        }

        return false;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        WindowMaterial.ApplyBackdrop(this, SystemBackdropType.MainWindow);
    }

    private NavEntry AddPage(SettingsSection section, string title, Geometry icon, ISettingsPage page)
    {
        _pages.Add(page);
        return new NavEntry(section, title, icon, page);
    }

    private void OnHintTimerTick(object? sender, EventArgs e)
    {
        _hintTimer.Stop();
        HideHint();
    }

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
            // 淡出期间若重启了计时器，说明已有新提示展示，不能将其隐藏。
            if (!_hintTimer.IsEnabled)
            {
                HintToast.Visibility = Visibility.Collapsed;
            }
        };

        HintToast.BeginAnimation(OpacityProperty, fade);
    }

    private void RestoreVerticalOffset(double offset)
    {
        if (_session.IsClosed)
        {
            return;
        }

        ContentScroll.UpdateLayout();
        double target = Math.Clamp(offset, 0.0, ContentScroll.ScrollableHeight);
        if (Math.Abs(ContentScroll.VerticalOffset - target) > 0.5)
        {
            ContentScroll.ScrollToVerticalOffset(target);
        }
    }

    private void OnNavSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (NavList.SelectedItem is not NavEntry entry || ReferenceEquals(ContentHost.Content, entry.Page))
        {
            return;
        }

        bool isNavigationChange = ContentHost.Content is not null;

        // 先挂载到宿主再刷新，确保页面和卡片可通过 Window.GetWindow 找到设置窗口。
        ContentHost.Content = entry.Page;
        entry.Page.Refresh();
        ContentScroll.ScrollToTop();

        if (isNavigationChange)
        {
            UiInteractionLogger.LogInput("SettingsWindow", "NavList", $"section={entry.Section}");
        }
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _hintTimer.Stop();
        _hintTimer.Tick -= OnHintTimerTick;

        // 先解绑页面并清理敏感输入，再释放会话取消在途请求。
        foreach (ISettingsPage page in _pages)
        {
            page.Detach();
        }

        _session.Dispose();
    }

    private sealed record NavEntry(SettingsSection Section, string Title, Geometry Icon, ISettingsPage Page);
}

/// <summary>
/// 设置导航栏矢量图标路径
/// </summary>
internal static class NavIcons
{
    public static readonly Geometry General = Geometry.Parse(
        "M 3.5 6 H 12.9 M 17.1 6 H 20.5 " +
        "M 15 3.9 A 2.1 2.1 0 1 0 15 8.1 A 2.1 2.1 0 1 0 15 3.9 Z " +
        "M 3.5 12 H 6.9 M 11.1 12 H 20.5 " +
        "M 9 9.9 A 2.1 2.1 0 1 0 9 14.1 A 2.1 2.1 0 1 0 9 9.9 Z " +
        "M 3.5 18 H 12.9 M 17.1 18 H 20.5 " +
        "M 15 15.9 A 2.1 2.1 0 1 0 15 20.1 A 2.1 2.1 0 1 0 15 15.9 Z");

    public static readonly Geometry Island = Geometry.Parse(
        "M 6 4 H 18 A 2.5 2.5 0 0 1 20.5 6.5 V 17.5 A 2.5 2.5 0 0 1 18 20 " +
        "H 6 A 2.5 2.5 0 0 1 3.5 17.5 V 6.5 A 2.5 2.5 0 0 1 6 4 Z " +
        "M 3.5 15.2 H 20.5");

    public static readonly Geometry Weather = Geometry.Parse(
        "M 15.5 3.2 V 4.5 M 19.8 5.2 L 18.8 6.1 M 21.3 9.2 H 20.0 M 11.5 5.2 L 12.4 6.1 " +
        "M 12.6 9.8 A 3.1 3.1 0 1 1 18.3 10.9 " +
        "M 7.5 19.2 H 16.4 A 3.1 3.1 0 0 0 16.6 13.0 A 4.4 4.4 0 0 0 8.2 12.0 A 3.4 3.4 0 0 0 7.5 19.2 Z");

    public static readonly Geometry AiQuota = Geometry.Parse(
        "M 4 12.2 L 9.2 7.4 L 13.6 10.8 L 19.8 4.8 " +
        "M 16.6 4.8 H 19.8 V 8.0 " +
        "M 5.2 19.5 V 15.0 M 10.2 19.5 V 12.2 M 15.2 19.5 V 14.0 M 19.6 19.5 V 11.2");
}
