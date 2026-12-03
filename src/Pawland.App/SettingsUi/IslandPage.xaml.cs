using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Pawland.Core.Capsules;
using Pawland.Core.Forms;
using Pawland.Core.Settings;

namespace Pawland.App.SettingsUi;

/// <summary>
/// 设置窗口的第三个分组：灵动岛（ADR-0006、ADR-0007）。
/// </summary>
/// <remarks>
/// <para>形态、停靠边、留白与槽位开关改动后立即写盘并调用宿主的 <c>ApplySettings()</c>，
/// 岛体当场换形态或换位置，不需要关闭设置窗口。</para>
/// <para>滑块拖动会连续触发变更，这里用一个短延时合并成一次应用，避免反复重建胶囊服务与轮询会话；
/// 标签文字仍然即时跟随拇指。</para>
/// </remarks>
internal sealed partial class IslandPage : UserControl, ISettingsPage
{
    private readonly SettingsSession _session;
    private readonly DispatcherTimer _applyTimer;

    private bool _loading = true;

    /// <param name="session">设置会话，提供配置对象与保存入口。</param>
    public IslandPage(SettingsSession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        InitializeComponent();

        FillFixedProviderBox();

        _session = session;
        _applyTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(240),
        };
        _applyTimer.Tick += OnApplyTimerTick;

        Refresh();
        _loading = false;
        UpdateDependentState();
    }

    /// <inheritdoc />
    public void Refresh()
    {
        bool wasLoading = _loading;
        _loading = true;

        IslandSettings island = _session.Settings.Island;
        AiQuotaSettings quota = island.AiQuota;

        FloatingCapsuleOption.IsChecked = island.Appearance == IslandAppearance.FloatingCapsule;
        NotchOption.IsChecked = island.Appearance == IslandAppearance.NotchAttached;

        DockedOption.IsChecked = island.PositionMode == IslandPositionMode.Docked;
        FreeOption.IsChecked = island.PositionMode == IslandPositionMode.Free;
        SelectDockEdge(island.DockEdge);

        EdgeMarginSlider.Value = Math.Clamp(
            island.EdgeMarginDip,
            IslandSettings.MinEdgeMarginDip,
            IslandSettings.MaxEdgeMarginDip);

        WeatherCapsuleCheck.IsChecked = island.WeatherCapsuleEnabled;
        AiQuotaCapsuleCheck.IsChecked = island.AiQuotaCapsuleEnabled;

        StaggeredIntervalSlider.Value = Math.Clamp(
            quota.StaggeredPollIntervalMinutes,
            AiQuotaSettings.MinStaggeredPollIntervalMinutes,
            AiQuotaSettings.MaxStaggeredPollIntervalMinutes);

        SelectCarouselMode(quota.CarouselMode);

        CarouselIntervalSlider.Value = Math.Clamp(
            quota.CarouselIntervalSeconds,
            AiQuotaSettings.MinCarouselIntervalSeconds,
            AiQuotaSettings.MaxCarouselIntervalSeconds);

        SelectFixedProvider(quota.FixedCarouselProvider);

        UpdateEdgeMarginText();
        UpdateIntervalText();

        _loading = wasLoading;
        UpdateDependentState();
    }

    /// <inheritdoc />
    public void Detach()
    {
        _applyTimer.Stop();
        _applyTimer.Tick -= OnApplyTimerTick;
    }

    private void OnAppearanceChecked(object sender, RoutedEventArgs e)
    {
        if (_loading || !TryReadTag(sender, out string tag) || !Enum.TryParse(tag, out IslandAppearance appearance))
        {
            return;
        }

        _session.Settings.Island.Appearance = appearance;
        UpdateDependentState();
        ApplyNow();
    }

    private void OnPositionModeChecked(object sender, RoutedEventArgs e)
    {
        if (_loading || !TryReadTag(sender, out string tag) || !Enum.TryParse(tag, out IslandPositionMode mode))
        {
            return;
        }

        _session.Settings.Island.PositionMode = mode;
        UpdateDependentState();
        ApplyNow();
    }

    private void OnDockEdgeChecked(object sender, RoutedEventArgs e)
    {
        if (_loading || !TryReadTag(sender, out string tag) || !Enum.TryParse(tag, out IslandDockEdge edge))
        {
            return;
        }

        _session.Settings.Island.DockEdge = edge;
        ApplyNow();
    }

    private void OnEdgeMarginChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        // XAML 载入期间也会触发一次：此时会话尚未注入，直接忽略，稍后由 Refresh 填齐文案。
        if (_loading)
        {
            return;
        }

        UpdateEdgeMarginText();
        _session.Settings.Island.EdgeMarginDip = Math.Clamp(
            Math.Round(e.NewValue),
            IslandSettings.MinEdgeMarginDip,
            IslandSettings.MaxEdgeMarginDip);
        ScheduleApply();
    }

    private void OnCapsuleToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        IslandSettings island = _session.Settings.Island;
        island.WeatherCapsuleEnabled = WeatherCapsuleCheck.IsChecked == true;
        island.AiQuotaCapsuleEnabled = AiQuotaCapsuleCheck.IsChecked == true;
        ApplyNow();
    }

    private void OnStaggeredIntervalChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading)
        {
            return;
        }

        UpdateIntervalText();
        _session.Settings.Island.AiQuota.StaggeredPollIntervalMinutes = (int)Math.Round(e.NewValue);
        ScheduleApply();
    }

    private void OnCarouselModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || CarouselModeBox.SelectedItem is not ComboBoxItem item
            || item.Tag is not string tag
            || !Enum.TryParse(tag, out AiQuotaCarouselMode mode))
        {
            return;
        }

        _session.Settings.Island.AiQuota.CarouselMode = mode;
        UpdateDependentState();
        ApplyNow();
    }

    private void OnCarouselIntervalChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading)
        {
            return;
        }

        UpdateIntervalText();
        _session.Settings.Island.AiQuota.CarouselIntervalSeconds = (int)Math.Round(e.NewValue);
        ScheduleApply();
    }

    private void OnFixedProviderChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || FixedProviderBox.SelectedItem is not ComboBoxItem item
            || item.Tag is not string tag
            || !Enum.TryParse(tag, out AiQuotaProviderKind kind))
        {
            return;
        }

        _session.Settings.Island.AiQuota.FixedCarouselProvider = kind;
        ApplyNow();
    }

    private void OnApplyTimerTick(object? sender, EventArgs e)
    {
        _applyTimer.Stop();
        ApplyNow();
    }

    /// <summary>同步依赖当前形态与轮播模式的控件可用状态与提示。</summary>
    private void UpdateDependentState()
    {
        IslandSettings island = _session.Settings.Island;
        bool notch = island.Appearance == IslandAppearance.NotchAttached;

        EdgeMarginSlider.IsEnabled = !notch;
        EdgeMarginHint.Text = notch
            ? "刘海附着态固定平齐贴边（0px），留白设置只在悬浮胶囊态生效。"
            : string.Create(
                CultureInfo.InvariantCulture,
                $"可调范围 {IslandSettings.MinEdgeMarginDip:0}–{IslandSettings.MaxEdgeMarginDip:0} DIP，默认 {IslandSettings.DefaultEdgeMarginDip:0}。");

        DockEdgeHost.IsEnabled = island.PositionMode == IslandPositionMode.Docked;

        bool timed = island.AiQuota.CarouselMode == AiQuotaCarouselMode.Timed;
        CarouselIntervalSlider.IsEnabled = timed;
        CarouselIntervalText.Opacity = timed ? 1.0 : 0.5;

        FixedProviderBox.IsEnabled = island.AiQuota.CarouselMode == AiQuotaCarouselMode.Fixed;
    }

    private void UpdateEdgeMarginText()
    {
        double value = Math.Round(EdgeMarginSlider.Value);
        EdgeMarginText.Text = _session.Settings.Island.Appearance == IslandAppearance.NotchAttached
            ? "0 px"
            : string.Create(CultureInfo.InvariantCulture, $"{(int)value} DIP");
    }

    private void UpdateIntervalText()
    {
        StaggeredIntervalText.Text = string.Create(
            CultureInfo.InvariantCulture,
            $"{(int)Math.Round(StaggeredIntervalSlider.Value)} 分钟");

        CarouselIntervalText.Text = string.Create(
            CultureInfo.InvariantCulture,
            $"{(int)Math.Round(CarouselIntervalSlider.Value)} 秒");
    }

    private void SelectDockEdge(IslandDockEdge edge)
    {
        if (DockEdgeHost.Child is not Panel panel)
        {
            return;
        }

        foreach (UIElement child in panel.Children)
        {
            if (child is RadioButton radio)
            {
                radio.IsChecked = TryReadTag(radio, out string tag)
                    && Enum.TryParse(tag, out IslandDockEdge candidate)
                    && candidate == edge;
            }
        }
    }

    private void SelectCarouselMode(AiQuotaCarouselMode mode)
    {
        foreach (object item in CarouselModeBox.Items)
        {
            if (item is ComboBoxItem combo
                && combo.Tag is string tag
                && Enum.TryParse(tag, out AiQuotaCarouselMode candidate)
                && candidate == mode)
            {
                CarouselModeBox.SelectedItem = combo;
                return;
            }
        }
    }

    /// <summary>按统一的展示名与顺序填充固定来源下拉框；账号卡片与添加账号弹窗用的是同一份文案。</summary>
    private void FillFixedProviderBox()
    {
        FixedProviderBox.Items.Clear();

        foreach (AiQuotaProviderKind kind in AiQuotaSettingsText.ProviderDisplayOrder)
        {
            FixedProviderBox.Items.Add(new ComboBoxItem
            {
                Content = AiQuotaSettingsText.ProviderName(kind),
                Tag = kind.ToString(),
            });
        }
    }

    private void SelectFixedProvider(AiQuotaProviderKind kind)
    {
        foreach (object item in FixedProviderBox.Items)
        {
            if (item is ComboBoxItem combo
                && combo.Tag is string tag
                && Enum.TryParse(tag, out AiQuotaProviderKind candidate)
                && candidate == kind)
            {
                FixedProviderBox.SelectedItem = combo;
                return;
            }
        }
    }

    private static bool TryReadTag(object sender, out string tag)
    {
        tag = sender is FrameworkElement { Tag: string value } ? value : string.Empty;
        return tag.Length > 0;
    }

    private void ScheduleApply()
    {
        _applyTimer.Stop();
        _applyTimer.Start();
    }

    private void ApplyNow()
    {
        _applyTimer.Stop();
        StatusText.Text = _session.SaveAndApply() ?? string.Empty;

        // 没有错误时不占位，避免卡片底部留一条空行。
        StatusText.Visibility = StatusText.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }
}
