using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Pawland.App.Diagnostics;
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
    private bool _snapThresholdDirty;
    private bool _hoverWakeDirty;

    public IslandPage(SettingsSession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        InitializeComponent();

        _session = session;
        _session.PlacementChanged += OnPlacementChanged;

        _applyTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(240),
        };
        _applyTimer.Tick += OnApplyTimerTick;

        Refresh();
        _loading = false;
    }

    public void Refresh()
    {
        bool wasLoading = _loading;
        _loading = true;

        IslandSettings island = _session.Settings.Island;

        TopDockOption.IsChecked = island.PositionMode == IslandPositionMode.Docked && island.DockEdge == IslandDockEdge.Top;
        BottomDockOption.IsChecked = island.PositionMode == IslandPositionMode.Docked && island.DockEdge == IslandDockEdge.Bottom;
        FreeModeOption.IsChecked = island.PositionMode == IslandPositionMode.Free;

        SnapThresholdSlider.Value = Math.Clamp(
            island.SnapThresholdDip,
            IslandSettings.MinSnapThresholdDip,
            IslandSettings.MaxSnapThresholdDip);

        WeatherCapsuleCheck.IsChecked = island.WeatherCapsuleEnabled;
        AiQuotaCapsuleCheck.IsChecked = island.AiQuotaCapsuleEnabled;

        ClickThroughOption.IsChecked = island.InteractionMode == IslandInteractionMode.ClickThrough;
        DirectInteractionOption.IsChecked = island.InteractionMode == IslandInteractionMode.Direct;
        HoverWakeSlider.Value = Math.Clamp(
            island.HoverWakeSeconds,
            IslandSettings.MinHoverWakeSeconds,
            IslandSettings.MaxHoverWakeSeconds);

        UpdateModuleRows(island);
        UpdateInteractionRows(island);
        UpdateSnapThresholdText();
        UpdateHoverWakeText();

        _loading = wasLoading;
    }

    public void Detach()
    {
        _session.PlacementChanged -= OnPlacementChanged;
        _applyTimer.Stop();
        _applyTimer.Tick -= OnApplyTimerTick;
    }

    private void OnPlacementChanged(object? sender, EventArgs e) => Refresh();

    private void OnPlacementChecked(object sender, RoutedEventArgs e)
    {
        if (_loading || !SettingsWindow.TryReadTag(sender, out string tag))
        {
            return;
        }

        IslandSettings island = _session.Settings.Island;

        switch (tag)
        {
            case "Top":
                island.PositionMode = IslandPositionMode.Docked;
                island.DockEdge = IslandDockEdge.Top;
                break;
            case "Bottom":
                island.PositionMode = IslandPositionMode.Docked;
                island.DockEdge = IslandDockEdge.Bottom;
                break;
            case "Free":
                island.PositionMode = IslandPositionMode.Free;
                break;
            default:
                return;
        }

        ApplyNow();
    }

    private void OnSnapThresholdChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        // XAML 初始化阶段会触发一次值变更，此时跳过待 Refresh 统一回填。
        if (_loading)
        {
            return;
        }

        UpdateSnapThresholdText();
        _session.Settings.Island.SnapThresholdDip = Math.Clamp(
            Math.Round(e.NewValue),
            IslandSettings.MinSnapThresholdDip,
            IslandSettings.MaxSnapThresholdDip);
        _snapThresholdDirty = true;
        ScheduleApply();
    }

    private void OnContentModuleToggleChanged(object sender, RoutedEventArgs e)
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

    private void OnInteractionModeChecked(object sender, RoutedEventArgs e)
    {
        if (_loading || !SettingsWindow.TryReadTag(sender, out string tag))
        {
            return;
        }

        IslandSettings island = _session.Settings.Island;
        island.InteractionMode = tag switch
        {
            "ClickThrough" => IslandInteractionMode.ClickThrough,
            "Direct" => IslandInteractionMode.Direct,
            _ => island.InteractionMode,
        };

        UpdateInteractionRows(island);
        ApplyNow();
    }

    private void OnHoverWakeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading)
        {
            return;
        }

        double rounded = Math.Clamp(
            Math.Round(e.NewValue * 2.0, MidpointRounding.AwayFromZero) / 2.0,
            IslandSettings.MinHoverWakeSeconds,
            IslandSettings.MaxHoverWakeSeconds);

        UpdateHoverWakeText();
        _session.Settings.Island.HoverWakeSeconds = rounded;
        _hoverWakeDirty = true;
        ScheduleApply();
    }

    private void OnApplyTimerTick(object? sender, EventArgs e)
    {
        _applyTimer.Stop();

        if (_snapThresholdDirty)
        {
            _snapThresholdDirty = false;
            UiInteractionLogger.LogInput(
                "IslandPage",
                "SnapThresholdSlider",
                string.Create(CultureInfo.InvariantCulture, $"value={_session.Settings.Island.SnapThresholdDip:0}px"));
        }

        if (_hoverWakeDirty)
        {
            _hoverWakeDirty = false;
            UiInteractionLogger.LogInput(
                "IslandPage",
                "HoverWakeSlider",
                string.Create(CultureInfo.InvariantCulture, $"value={_session.Settings.Island.HoverWakeSeconds:0.0}s"));
        }

        ApplyNow();
    }

    private void UpdateModuleRows(IslandSettings island)
    {
        bool weatherEnabled = island.Weather.Enabled;
        bool quotaEnabled = island.AiQuota.Enabled;

        WeatherModuleRow.Visibility = weatherEnabled ? Visibility.Visible : Visibility.Collapsed;
        AiQuotaModuleRow.Visibility = quotaEnabled ? Visibility.Visible : Visibility.Collapsed;
        ModuleDivider.Visibility = weatherEnabled && quotaEnabled ? Visibility.Visible : Visibility.Collapsed;
        NoModulesRow.Visibility = !weatherEnabled && !quotaEnabled ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateSnapThresholdText()
    {
        double value = Math.Round(SnapThresholdSlider.Value);
        SnapThresholdText.Text = string.Create(CultureInfo.InvariantCulture, $"{(int)value} px");
    }

    private void UpdateInteractionRows(IslandSettings island)
    {
        Visibility visibility = island.InteractionMode == IslandInteractionMode.ClickThrough
            ? Visibility.Visible
            : Visibility.Collapsed;

        HoverWakeDivider.Visibility = visibility;
        HoverWakeRow.Visibility = visibility;
    }

    private void UpdateHoverWakeText()
    {
        double value = Math.Round(HoverWakeSlider.Value * 2.0, MidpointRounding.AwayFromZero) / 2.0;
        HoverWakeText.Text = string.Create(CultureInfo.InvariantCulture, $"{value:0.0} 秒");
    }

    private void ScheduleApply()
    {
        _applyTimer.Stop();
        _applyTimer.Start();
    }

    private void ApplyNow()
    {
        _applyTimer.Stop();

        string? error = _session.SaveAndApply();
        if (!string.IsNullOrEmpty(error))
        {
            SettingsWindow.TryShowHint(this, error);
        }
    }
}
