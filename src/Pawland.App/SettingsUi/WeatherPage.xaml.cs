using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Pawland.Core.Capsules;
using Pawland.Core.Security;
using Pawland.Core.Settings;
using Pawland.Core.Weather;

namespace Pawland.App.SettingsUi;

/// <summary>
/// 设置窗口的第四个分组：天气服务（ADR-0006、ADR-0007）。
/// </summary>
/// <remarks>
/// <para>数据源、定位方式、刷新间隔改动后立即写盘；和风天气的专属 Host 由
/// <see cref="QWeatherHostValidator"/> 即时校验，API Key 只写 <see cref="ISecretStore"/>，
/// 界面上永远只显示「已配置 / 未配置」。</para>
/// <para>城市只在自动定位与手动选择两种方式之间切换，两种方式的内容行当前留空；
/// 切换为手动选择时若没有可用位置，配置保持自动定位，避免写入无法使用的位置。</para>
/// </remarks>
internal sealed partial class WeatherPage : UserControl, ISettingsPage
{
    /// <summary>手动刷新后的冷却时长（秒）：冷却期内按钮置灰并显示剩余时间。</summary>
    private const int RefreshCooldownSeconds = 60;

    private readonly SettingsSession _session;
    private readonly DispatcherTimer _applyTimer;
    private readonly DispatcherTimer _refreshCooldownTimer;

    private bool _loading = true;
    private bool _refreshing;
    private int _refreshCooldownRemaining;

    /// <summary>初始化「天气服务」设置页。</summary>
    /// <param name="session">设置会话，提供配置、凭据与天气服务。</param>
    public WeatherPage(SettingsSession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        InitializeComponent();

        BuildIntervalOptions();

        _session = session;
        _applyTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(320),
        };
        _applyTimer.Tick += OnApplyTimerTick;

        _refreshCooldownTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(1),
        };
        _refreshCooldownTimer.Tick += OnRefreshCooldownTick;

        _session.RefreshStateChanged += OnRefreshStateChanged;

        Refresh();
        _loading = false;
        UpdateDependentState();
    }

    /// <inheritdoc />
    public void Refresh()
    {
        bool wasLoading = _loading;
        _loading = true;

        WeatherSettings weather = _session.Settings.Island.Weather;

        OpenMeteoOption.IsChecked = weather.Provider == WeatherProviderKind.OpenMeteo;
        QWeatherOption.IsChecked = weather.Provider == WeatherProviderKind.QWeather;

        AutoLocationOption.IsChecked = weather.LocationMode == WeatherLocationMode.Auto;
        ManualLocationOption.IsChecked = weather.LocationMode == WeatherLocationMode.Manual;

        if (HostBox.Text != weather.QWeatherHost)
        {
            HostBox.Text = weather.QWeatherHost;
        }

        SelectInterval(weather.RefreshIntervalMinutes);

        QWeatherKeyBox.Clear();
        WeatherCapsuleSwitch.IsChecked = _session.Settings.Island.WeatherCapsuleEnabled;

        _loading = wasLoading;
        UpdateDependentState();
    }

    /// <inheritdoc />
    public void Detach()
    {
        _applyTimer.Stop();
        _applyTimer.Tick -= OnApplyTimerTick;
        _refreshCooldownTimer.Stop();
        _refreshCooldownTimer.Tick -= OnRefreshCooldownTick;
        _session.RefreshStateChanged -= OnRefreshStateChanged;

        // 关闭窗口时清空输入：Key 不允许停留在任何控件或后续代码路径里。
        QWeatherKeyBox.Clear();
    }

    private void OnProviderChecked(object sender, RoutedEventArgs e)
    {
        if (_loading || !TryReadTag(sender, out string tag) || !Enum.TryParse(tag, out WeatherProviderKind provider))
        {
            return;
        }

        _session.Settings.Island.Weather.Provider = provider;
        UpdateDependentState();
        Apply();
    }

    private void OnLocationModeChecked(object sender, RoutedEventArgs e)
    {
        if (_loading || !TryReadTag(sender, out string tag) || !Enum.TryParse(tag, out WeatherLocationMode mode))
        {
            return;
        }

        WeatherSettings weather = _session.Settings.Island.Weather;

        // 手动选择尚无可选位置的入口：缺少位置时维持自动定位，避免写入无法使用的位置。
        if (mode == WeatherLocationMode.Manual && !weather.HasManualPlace)
        {
            SetLocationModeOption(WeatherLocationMode.Auto);
            UpdateDependentState();
            return;
        }

        weather.LocationMode = mode;
        UpdateDependentState();
        Apply();
    }

    private void OnHostTextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateHostStatus();

        if (_loading)
        {
            return;
        }

        _session.Settings.Island.Weather.QWeatherHost = HostBox.Text.Trim();
        ScheduleApply();
    }

    private void OnHostLostFocus(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        // 校验通过时存标准化后的裸域名，避免把协议前缀或大小写带进配置。
        string normalized = QWeatherHostText.TryDescribe(HostBox.Text, out string host, out _)
            ? host
            : HostBox.Text.Trim();

        _session.Settings.Island.Weather.QWeatherHost = normalized;
        Apply();
    }

    private void OnIntervalChanged(object sender, SelectionChangedEventArgs e)
    {
        // XAML 载入与 Refresh 回填都会触发一次：此时会话尚未注入，忽略即可。
        if (_loading || IntervalBox.SelectedItem is not ComboBoxItem { Tag: int minutes })
        {
            return;
        }

        _session.Settings.Island.Weather.RefreshIntervalMinutes = minutes;
        ScheduleApply();
    }

    private void OnSaveKeyClick(object sender, RoutedEventArgs e)
    {
        if (_session.Composition is not { } composition)
        {
            KeyStatusText.Text = "当前无法访问安全存储，无法保存 API Key。";
            return;
        }

        string key = QWeatherKeyBox.Password.Trim();
        if (key.Length == 0)
        {
            KeyStatusText.Text = "请先输入 API Key。";
            return;
        }

        try
        {
            composition.Secrets.WriteString(SecretSlots.QWeatherKey, key);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            KeyStatusText.Text = $"保存失败：{ex.Message}";
            return;
        }
        finally
        {
            // 明文仅在本次写入时读取，操作完成后立即清空输入框。
            QWeatherKeyBox.Clear();
        }

        UpdateKeyStatus();
    }

    private void OnClearKeyClick(object sender, RoutedEventArgs e)
    {
        if (_session.Composition is not { } composition)
        {
            KeyStatusText.Text = "当前无法访问安全存储，无法清除 API Key。";
            return;
        }

        try
        {
            composition.Secrets.Delete(SecretSlots.QWeatherKey);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            KeyStatusText.Text = $"清除失败：{ex.Message}";
            return;
        }

        QWeatherKeyBox.Clear();
        UpdateKeyStatus();
    }

    private async void OnRefreshNowClick(object sender, RoutedEventArgs e)
    {
        if (_session.Coordinator is not { } coordinator || _refreshing)
        {
            return;
        }

        _refreshing = true;
        StartRefreshCooldown();

        try
        {
            await coordinator.RefreshWeatherNowAsync(_session.Token);
        }
        catch (OperationCanceledException)
        {
            // 窗口关闭或应用退出时的正常取消。
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 失败原因已写入快照，「当前数据」行在收尾时统一展示。
        }
        finally
        {
            _refreshing = false;

            if (!_session.IsClosed)
            {
                UpdateCacheStatus();
            }
        }
    }

    private void OnApplyTimerTick(object? sender, EventArgs e)
    {
        _applyTimer.Stop();
        Apply();
    }

    private void OnRefreshStateChanged(object? sender, EventArgs e)
    {
        if (_session.IsClosed || _refreshing)
        {
            return;
        }

        UpdateCacheStatus();
    }

    /// <summary>同步依赖数据源与定位方式的可见性：和风天气子区、城市两种模式互斥显示。</summary>
    private void UpdateDependentState()
    {
        WeatherSettings weather = _session.Settings.Island.Weather;
        bool qweather = weather.Provider == WeatherProviderKind.QWeather;
        bool manual = weather.LocationMode == WeatherLocationMode.Manual;

        WeatherConfigGroup.Visibility = _session.Settings.Island.WeatherCapsuleEnabled
            ? Visibility.Visible
            : Visibility.Collapsed;

        // Host 与 Key 只在和风天气下出现：Open-Meteo 不需要任何凭据。
        QWeatherConfigRows.Visibility = qweather ? Visibility.Visible : Visibility.Collapsed;

        AutoCityRow.Visibility = manual ? Visibility.Collapsed : Visibility.Visible;
        ManualCityRow.Visibility = manual ? Visibility.Visible : Visibility.Collapsed;

        FallbackRow.Visibility = qweather && IsFallingBack() ? Visibility.Visible : Visibility.Collapsed;

        UpdateHostStatus();
        UpdateKeyStatus();
        UpdateCacheStatus();
    }

    private bool IsFallingBack()
    {
        if (_session.Composition is { } composition)
        {
            return composition.WeatherFallsBackToOpenMeteo;
        }

        WeatherSettings weather = _session.Settings.Island.Weather;
        return weather.Provider == WeatherProviderKind.QWeather
            && !QWeatherHostValidator.TryNormalize(weather.QWeatherHost, out _);
    }

    private void UpdateHostStatus()
    {
        QWeatherHostText.TryDescribe(HostBox.Text, out _, out string message);
        HostStatusText.Text = message;
    }

    private void UpdateKeyStatus()
        => KeyStatusText.Text = _session.Composition is null
            ? "当前无法读取安全存储状态。"
            : AiQuotaSettingsText.FormatApiKeyState(
                !string.IsNullOrWhiteSpace(_session.Composition.Secrets.ReadString(SecretSlots.QWeatherKey)));

    private void UpdateCacheStatus()
    {
        WeatherSnapshot? snapshot = _session.Coordinator?.CurrentWeather;

        if (snapshot is null)
        {
            CacheStatusText.Text = "尚未获取天气数据，请点击「立即刷新」获取。";
            return;
        }

        string city = string.IsNullOrWhiteSpace(snapshot.CityName) ? "当前位置" : snapshot.CityName;
        string temperature = CapsuleSummary.FormatTemperature(snapshot.TemperatureCelsius);
        string condition = string.IsNullOrWhiteSpace(snapshot.ConditionText) ? "天气未知" : snapshot.ConditionText;
        string time = snapshot.FetchedAt.ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture);

        string suffix = !string.IsNullOrWhiteSpace(snapshot.ErrorMessage)
            ? string.Concat(" · ", snapshot.ErrorMessage.TrimEnd('。'), "（缓存于 ", time, "）")
            : snapshot.IsStale
                ? string.Concat(" · 缓存于 ", time)
                : string.Concat(" · 更新于 ", time);

        CacheStatusText.Text = string.Concat(city, " · ", temperature, " ", condition, suffix);
    }

    /// <summary>按 <see cref="WeatherSettings.RefreshIntervalOptions"/> 填下拉档位，避免界面与核心口径各写一份。</summary>
    private void BuildIntervalOptions()
    {
        foreach (int minutes in WeatherSettings.RefreshIntervalOptions)
        {
            IntervalBox.Items.Add(new ComboBoxItem
            {
                Content = string.Create(CultureInfo.InvariantCulture, $"{minutes} 分钟"),
                Tag = minutes,
            });
        }
    }

    /// <summary>选中与当前配置最接近的档位；配置已由 <see cref="WeatherSettings"/> 收敛，正常是精确命中。</summary>
    private void SelectInterval(int minutes)
    {
        ComboBoxItem? matched = null;
        long nearest = long.MaxValue;

        foreach (object item in IntervalBox.Items)
        {
            if (item is not ComboBoxItem { Tag: int option })
            {
                continue;
            }

            long distance = Math.Abs((long)minutes - option);
            if (distance < nearest)
            {
                nearest = distance;
                matched = (ComboBoxItem)item;
            }
        }

        IntervalBox.SelectedItem = matched;
    }

    /// <summary>把定位方式选择框同步到指定模式，不触发改动处理。</summary>
    /// <param name="mode">要回显的定位方式。</param>
    private void SetLocationModeOption(WeatherLocationMode mode)
    {
        _loading = true;
        AutoLocationOption.IsChecked = mode == WeatherLocationMode.Auto;
        ManualLocationOption.IsChecked = mode == WeatherLocationMode.Manual;
        _loading = false;
    }

    /// <summary>手动刷新的冷却：按钮立即置灰并逐秒显示剩余时间，到点自动恢复。</summary>
    private void StartRefreshCooldown()
    {
        _refreshCooldownRemaining = RefreshCooldownSeconds;
        RefreshNowButton.IsEnabled = false;
        UpdateRefreshCooldownText();

        _refreshCooldownTimer.Stop();
        _refreshCooldownTimer.Start();
    }

    private void OnRefreshCooldownTick(object? sender, EventArgs e)
    {
        _refreshCooldownRemaining--;

        if (_refreshCooldownRemaining > 0)
        {
            UpdateRefreshCooldownText();
            return;
        }

        _refreshCooldownTimer.Stop();

        if (_session.IsClosed)
        {
            return;
        }

        RefreshNowButton.Content = "立即刷新";
        RefreshNowButton.IsEnabled = true;
    }

    private void UpdateRefreshCooldownText()
        => RefreshNowButton.Content = string.Create(
            CultureInfo.InvariantCulture,
            $"{_refreshCooldownRemaining} 秒后可刷新");

    private void ScheduleApply()
    {
        _applyTimer.Stop();
        _applyTimer.Start();
    }

    private void Apply()
    {
        _applyTimer.Stop();
        _session.SaveAndApply();
        UpdateDependentState();
    }

    /// <summary>天气信息胶囊的总开关：关闭后收起态不再显示天气，也不再发起请求。</summary>
    private void OnCapsuleEnabledChanged(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        _session.Settings.Island.WeatherCapsuleEnabled = WeatherCapsuleSwitch.IsChecked == true;
        Apply();
    }

    private void OnOpenMeteoAttributionClick(object sender, RoutedEventArgs e)
        => _ = SettingsSession.TryOpenUrl("https://open-meteo.com/");

    private void OnLicenseAttributionClick(object sender, RoutedEventArgs e)
        => _ = SettingsSession.TryOpenUrl("https://creativecommons.org/licenses/by/4.0/");

    private static bool TryReadTag(object sender, out string tag)
    {
        tag = sender is FrameworkElement { Tag: string value } ? value : string.Empty;
        return tag.Length > 0;
    }
}
