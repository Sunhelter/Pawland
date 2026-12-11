using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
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

        _session = session;
        _session.PlacementChanged += OnPlacementChanged;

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

        TopDockOption.IsChecked = island.PositionMode == IslandPositionMode.Docked && island.DockEdge == IslandDockEdge.Top;
        BottomDockOption.IsChecked = island.PositionMode == IslandPositionMode.Docked && island.DockEdge == IslandDockEdge.Bottom;
        FreeModeOption.IsChecked = island.PositionMode == IslandPositionMode.Free;

        SnapThresholdSlider.Value = Math.Clamp(
            island.SnapThresholdDip,
            IslandSettings.MinSnapThresholdDip,
            IslandSettings.MaxSnapThresholdDip);

        WeatherCapsuleCheck.IsChecked = island.WeatherCapsuleEnabled;
        AiQuotaCapsuleCheck.IsChecked = island.AiQuotaCapsuleEnabled;

        UpdateModuleRows(island);
        UpdateSnapThresholdText();

        _loading = wasLoading;
        UpdateDependentState();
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

    private void OnApplyTimerTick(object? sender, EventArgs e)
    {
        _applyTimer.Stop();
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

    private void UpdateDependentState()
    {
        SnapThresholdHint.Text = string.Create(
            CultureInfo.InvariantCulture,
            $"可调范围 {IslandSettings.MinSnapThresholdDip:0}–{IslandSettings.MaxSnapThresholdDip:0} px，默认 {IslandSettings.DefaultSnapThresholdDip:0} px；拖动到阈值内显示贴边虚影，松手后自动切换为刘海");
    }

    private void UpdateSnapThresholdText()
    {
        double value = Math.Round(SnapThresholdSlider.Value);
        SnapThresholdText.Text = string.Create(CultureInfo.InvariantCulture, $"{(int)value} px");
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
            SettingsWindow.TryShowHint(this, error.TrimEnd('。'));
        }
    }
}
