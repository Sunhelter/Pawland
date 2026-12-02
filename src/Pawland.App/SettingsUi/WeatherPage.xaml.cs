using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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
/// <para>数据源、定位方式、刷新间隔改动后立即写盘；和风天气的 Host 走
/// <see cref="QWeatherHostValidator"/> 即时校验，API Key 只写 <see cref="ISecretStore"/>，
/// 界面上永远只显示「已配置 / 未配置」。</para>
/// <para>城市搜索复用宿主 <see cref="CapsuleComposition.Geocoding"/> 的共享 <c>HttpClient</c>，
/// 请求带窗口级取消令牌：窗口关闭后晚到的结果不再写界面。</para>
/// </remarks>
internal sealed partial class WeatherPage : UserControl, ISettingsPage
{
    private readonly SettingsSession _session;
    private readonly List<CityChoice> _candidates = [];
    private readonly DispatcherTimer _applyTimer;

    private bool _loading = true;
    private bool _searching;
    private bool _refreshing;

    /// <param name="session">设置会话，提供配置、凭据、地理编码与天气服务。</param>
    public WeatherPage(SettingsSession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        InitializeComponent();

        _session = session;
        _applyTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(320),
        };
        _applyTimer.Tick += OnApplyTimerTick;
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

        IntervalSlider.Value = Math.Clamp(
            weather.RefreshIntervalMinutes,
            WeatherSettings.MinRefreshIntervalMinutes,
            WeatherSettings.MaxRefreshIntervalMinutes);

        IntervalText.Text = string.Create(
            CultureInfo.InvariantCulture,
            $"{(int)Math.Round(IntervalSlider.Value)} 分钟");

        SelectedCityText.Text = BuildSelectedCityText(weather);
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

        if (mode == WeatherLocationMode.Manual && (weather.Latitude is null || weather.Longitude is null))
        {
            StatusText.Text = "手动定位需要先搜索并选择一个城市，否则会退回自动定位。";
            _loading = true;
            AutoLocationOption.IsChecked = true;
            _loading = false;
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

    private void OnIntervalChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        // XAML 载入期间也会触发一次：此时会话尚未注入，忽略后由 Refresh 填齐文案。
        if (_loading)
        {
            return;
        }

        IntervalText.Text = string.Create(
            CultureInfo.InvariantCulture,
            $"{(int)Math.Round(e.NewValue)} 分钟");
        _session.Settings.Island.Weather.RefreshIntervalMinutes = (int)Math.Round(e.NewValue);
        ScheduleApply();
    }

    private async void OnCitySearchClick(object sender, RoutedEventArgs e) => await SearchCityAsync();

    private async void OnCitySearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        e.Handled = true;
        await SearchCityAsync();
    }

    private void OnCitySearchTextChanged(object sender, TextChangedEventArgs e)
    {
        // 输入变化后旧候选不再对应当前查询，收起列表避免误点。
        if (!_loading)
        {
            CityResults.Visibility = Visibility.Collapsed;
        }
    }

    private void OnCitySelected(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || CityResults.SelectedItem is not CityChoice choice)
        {
            return;
        }

        WeatherSettings weather = _session.Settings.Island.Weather;
        weather.LocationMode = WeatherLocationMode.Manual;
        weather.CityName = choice.Location.Name;
        weather.Latitude = choice.Location.Latitude;
        weather.Longitude = choice.Location.Longitude;
        weather.TimeZone = choice.Location.TimeZone;

        _loading = true;
        ManualLocationOption.IsChecked = true;
        _loading = false;

        SelectedCityText.Text = BuildSelectedCityText(weather);
        CitySearchStatusText.Text = $"已选择「{choice.Location.Name}」，正在按新城市刷新。";
        UpdateDependentState();
        Apply();
    }

    private void OnSaveKeyClick(object sender, RoutedEventArgs e)
    {
        if (_session.Composition is not { } composition)
        {
            KeyStatusText.Text = "本次会话未装载凭据存储，无法保存 Key。";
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
            // 明文只在这一次调用里出现，立刻清空输入框。
            QWeatherKeyBox.Clear();
        }

        UpdateKeyStatus();
        StatusText.Text = "API Key 已加密保存，下一次刷新生效。";
    }

    private void OnClearKeyClick(object sender, RoutedEventArgs e)
    {
        if (_session.Composition is not { } composition)
        {
            KeyStatusText.Text = "本次会话未装载凭据存储，无法清除 Key。";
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
        StatusText.Text = "已清除和风天气 API Key。";
    }

    private async void OnRefreshNowClick(object sender, RoutedEventArgs e)
    {
        if (_session.Coordinator is not { } coordinator || _refreshing)
        {
            return;
        }

        _refreshing = true;
        RefreshNowButton.IsEnabled = false;
        RefreshNowButton.Content = "刷新中…";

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
            if (!_session.IsClosed)
            {
                StatusText.Text = $"刷新失败：{ex.Message}";
            }
        }
        finally
        {
            _refreshing = false;

            if (!_session.IsClosed)
            {
                RefreshNowButton.IsEnabled = true;
                RefreshNowButton.Content = "立即刷新";
                UpdateCacheStatus();
            }
        }
    }

    private async Task SearchCityAsync()
    {
        if (_session.Composition is not { } composition)
        {
            CitySearchStatusText.Text = "本次会话未装载胶囊服务，无法搜索城市。";
            return;
        }

        if (_searching)
        {
            return;
        }

        string query = CitySearchBox.Text.Trim();
        if (query.Length == 0)
        {
            CitySearchStatusText.Text = "请输入城市名，例如「杭州」。";
            return;
        }

        _searching = true;
        CitySearchButton.IsEnabled = false;
        CitySearchStatusText.Text = $"正在搜索「{query}」…";

        try
        {
            IReadOnlyList<WeatherLocation> results = await composition.Geocoding
                .SearchAsync(query, _session.Token);

            // 窗口已关闭：结果直接丢弃，不碰任何控件。
            if (_session.IsClosed)
            {
                return;
            }

            _candidates.Clear();
            foreach (WeatherLocation location in results)
            {
                _candidates.Add(new CityChoice(location));
            }

            CityResults.ItemsSource = null;
            CityResults.ItemsSource = _candidates;
            CityResults.Visibility = _candidates.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            CitySearchStatusText.Text = _candidates.Count > 0
                ? "从候选里选一个，会立即改为手动定位并刷新。"
                : "没有找到匹配的城市，换个写法或加上省份再试。";
        }
        catch (OperationCanceledException)
        {
            // 窗口关闭时的正常取消。
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!_session.IsClosed)
            {
                CitySearchStatusText.Text = $"搜索失败：{ex.Message}";
            }
        }
        finally
        {
            _searching = false;

            if (!_session.IsClosed)
            {
                CitySearchButton.IsEnabled = true;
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

    /// <summary>同步依赖数据源与定位方式的控件状态与提示。</summary>
    private void UpdateDependentState()
    {
        WeatherSettings weather = _session.Settings.Island.Weather;
        bool qweather = weather.Provider == WeatherProviderKind.QWeather;

        WeatherConfigGroup.Visibility = _session.Settings.Island.WeatherCapsuleEnabled
            ? Visibility.Visible
            : Visibility.Collapsed;

        ManualCityPanel.Visibility = weather.LocationMode == WeatherLocationMode.Manual
            ? Visibility.Visible
            : Visibility.Collapsed;

        ProviderHint.Text = qweather
            ? "和风天气需要专属 Host 与 API Key；任一项缺失都会回退为 Open-Meteo。"
            : "Open-Meteo 免 Key、全球可用，是默认数据源。";

        FallbackNotice.Visibility = IsFallingBack() ? Visibility.Visible : Visibility.Collapsed;

        // 两个输入框始终可编辑：允许用户先填 Host 与 Key，再切到和风天气，省一次来回切换。

        UpdateHostStatus();
        UpdateKeyStatus();
        UpdateCacheStatus();
        SelectedCityText.Text = BuildSelectedCityText(weather);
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
            ? "本次会话未装载凭据存储。"
            : AiQuotaSettingsText.FormatApiKeyState(
                !string.IsNullOrWhiteSpace(_session.Composition.Secrets.ReadString(SecretSlots.QWeatherKey)));

    private void UpdateCacheStatus()
    {
        WeatherSnapshot? snapshot = _session.Coordinator?.CurrentWeather;

        if (snapshot is null)
        {
            CacheStatusText.Text = "还没有取到天气数据，点「立即刷新」拉一次。";
            return;
        }

        string city = string.IsNullOrWhiteSpace(snapshot.CityName) ? "当前位置" : snapshot.CityName;
        string temperature = CapsuleSummary.FormatTemperature(snapshot.TemperatureCelsius);
        string condition = string.IsNullOrWhiteSpace(snapshot.ConditionText) ? "天气未知" : snapshot.ConditionText;
        string time = snapshot.FetchedAt.ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture);

        string suffix = !string.IsNullOrWhiteSpace(snapshot.ErrorMessage)
            ? string.Concat(" · ", snapshot.ErrorMessage, "（显示 ", time, " 的数据）")
            : snapshot.IsStale
                ? string.Concat(" · 显示 ", time, " 的缓存")
                : string.Concat(" · 更新于 ", time);

        CacheStatusText.Text = string.Concat(city, " · ", temperature, " ", condition, suffix);
    }

    private void ScheduleApply()
    {
        _applyTimer.Stop();
        _applyTimer.Start();
    }

    private void Apply()
    {
        _applyTimer.Stop();
        StatusText.Text = _session.SaveAndApply() ?? string.Empty;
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
        => OpenExternal("https://open-meteo.com/");

    private void OnLicenseAttributionClick(object sender, RoutedEventArgs e)
        => OpenExternal("https://creativecommons.org/licenses/by/4.0/");

    /// <summary>用默认浏览器打开公开链接；失败不打断设置页，也不弹错误框。</summary>
    /// <param name="url">目标地址。</param>
    private static void OpenExternal(string url)
    {
        try
        {
            using Process? process = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException
            or PlatformNotSupportedException or IOException)
        {
            // 打不开浏览器属于环境问题，界面上已有数据来源文字，不需要再提示。
        }
    }

    private static string BuildSelectedCityText(WeatherSettings weather)
    {
        if (weather.Latitude is not double latitude || weather.Longitude is not double longitude)
        {
            return "按出口 IP 自动定位";
        }

        string name = string.IsNullOrWhiteSpace(weather.CityName) ? "当前位置" : weather.CityName;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{name} · {latitude:0.00}, {longitude:0.00}");
    }

    private static bool TryReadTag(object sender, out string tag)
    {
        tag = sender is FrameworkElement { Tag: string value } ? value : string.Empty;
        return tag.Length > 0;
    }

    /// <summary>城市搜索候选的展示包装：名称 + 坐标，选中后直接写回配置。</summary>
    private sealed class CityChoice
    {
        public CityChoice(WeatherLocation location)
        {
            Location = location;
            Display = string.Create(
                CultureInfo.InvariantCulture,
                $"{location.Name} · {location.Latitude:0.00}, {location.Longitude:0.00}");
        }

        public WeatherLocation Location { get; }

        public string Display { get; }
    }
}
