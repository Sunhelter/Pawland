using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Pawland.Core.Capsules;
using Pawland.Core.Forms;
using Pawland.Core.Settings;

namespace Pawland.App.SettingsUi;

/// <summary>
/// 灵动岛设置页
/// </summary>
internal sealed partial class IslandPage : UserControl, ISettingsPage
{
    private readonly SettingsSession _session;
    private readonly DispatcherTimer _applyTimer;

    private bool _loading = true;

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

        CarouselDisplayOption.IsChecked = quota.CapsuleDisplayMode == AiQuotaCapsuleDisplayMode.SingleCarousel;
        SpreadDisplayOption.IsChecked = quota.CapsuleDisplayMode == AiQuotaCapsuleDisplayMode.AllSpread;

        SettingsWindow.SelectComboItemByTag(CarouselModeBox, quota.CarouselMode);

        CarouselIntervalSlider.Value = Math.Clamp(
            quota.CarouselIntervalSeconds,
            AiQuotaSettings.MinCarouselIntervalSeconds,
            AiQuotaSettings.MaxCarouselIntervalSeconds);

        SettingsWindow.SelectComboItemByTag(FixedProviderBox, quota.FixedCarouselProvider);

        UpdateEdgeMarginText();
        UpdateIntervalText();

        _loading = wasLoading;
        UpdateDependentState();
    }

    public void Detach()
    {
        _applyTimer.Stop();
        _applyTimer.Tick -= OnApplyTimerTick;
    }

    private void OnAppearanceChecked(object sender, RoutedEventArgs e)
    {
        if (_loading || !SettingsWindow.TryParseTag(sender, out IslandAppearance appearance))
        {
            return;
        }

        _session.Settings.Island.Appearance = appearance;
        UpdateDependentState();
        ApplyNow();
    }

    private void OnPositionModeChecked(object sender, RoutedEventArgs e)
    {
        if (_loading || !SettingsWindow.TryParseTag(sender, out IslandPositionMode mode))
        {
            return;
        }

        _session.Settings.Island.PositionMode = mode;
        UpdateDependentState();
        ApplyNow();
    }

    private void OnDockEdgeChecked(object sender, RoutedEventArgs e)
    {
        if (_loading || !SettingsWindow.TryParseTag(sender, out IslandDockEdge edge))
        {
            return;
        }

        _session.Settings.Island.DockEdge = edge;
        ApplyNow();
    }

    private void OnEdgeMarginChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        // XAML 初始化阶段会触发一次值变更，此时跳过待 Refresh 统一回填。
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

    private void OnDisplayModeChecked(object sender, RoutedEventArgs e)
    {
        if (_loading || !SettingsWindow.TryParseTag(sender, out AiQuotaCapsuleDisplayMode mode))
        {
            return;
        }

        _session.Settings.Island.AiQuota.CapsuleDisplayMode = mode;
        UpdateDependentState();

        // 展示模式直接改变岛体宽度，立即重排而不是等防抖。
        ApplyNow();
    }

    private void OnCarouselModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || !SettingsWindow.TryParseTag(CarouselModeBox.SelectedItem, out AiQuotaCarouselMode mode))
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
        if (_loading || !SettingsWindow.TryParseTag(FixedProviderBox.SelectedItem, out AiQuotaProviderKind kind))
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

    private void UpdateDependentState()
    {
        IslandSettings island = _session.Settings.Island;
        bool notch = island.Appearance == IslandAppearance.NotchAttached;

        EdgeMarginSlider.IsEnabled = !notch;
        EdgeMarginHint.Text = notch
            ? "刘海附着态固定平齐贴边（0 px），留白设置仅在悬浮胶囊态生效"
            : string.Create(
                CultureInfo.InvariantCulture,
                $"可调范围 {IslandSettings.MinEdgeMarginDip:0}–{IslandSettings.MaxEdgeMarginDip:0} px，默认 {IslandSettings.DefaultEdgeMarginDip:0} px");

        DockEdgeHost.IsEnabled = island.PositionMode == IslandPositionMode.Docked;

        // 全部铺开不轮播，轮播模式、间隔与固定来源三行随之禁用。
        bool carousel = island.AiQuota.CapsuleDisplayMode == AiQuotaCapsuleDisplayMode.SingleCarousel;
        bool timed = carousel && island.AiQuota.CarouselMode == AiQuotaCarouselMode.Timed;

        CarouselModeBox.IsEnabled = carousel;
        CarouselIntervalSlider.IsEnabled = timed;
        CarouselIntervalText.Opacity = timed ? 1.0 : 0.5;

        FixedProviderBox.IsEnabled = carousel && island.AiQuota.CarouselMode == AiQuotaCarouselMode.Fixed;
    }

    private void UpdateEdgeMarginText()
    {
        double value = Math.Round(EdgeMarginSlider.Value);
        EdgeMarginText.Text = _session.Settings.Island.Appearance == IslandAppearance.NotchAttached
            ? "0 px"
            : string.Create(CultureInfo.InvariantCulture, $"{(int)value} px");
    }

    private void UpdateIntervalText()
    {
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
                radio.IsChecked = SettingsWindow.TryParseTag(radio, out IslandDockEdge candidate)
                    && candidate == edge;
            }
        }
    }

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

    private void ScheduleApply()
    {
        _applyTimer.Stop();
        _applyTimer.Start();
    }

    private void ApplyNow()
    {
        _applyTimer.Stop();
        StatusText.Text = _session.SaveAndApply() ?? string.Empty;
        StatusText.Visibility = StatusText.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }
}
