using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Pawland.Core.Capsules;
using Pawland.Core.Diagnostics;
using Pawland.Core.Security;
using Pawland.Core.Settings;
using Pawland.Core.Weather;

namespace Pawland.App.SettingsUi;

/// <summary>
/// 设置窗口的第四个分组：天气服务（ADR-0006、ADR-0007）。
/// </summary>
/// <remarks>
/// <para>数据源、定位方式、刷新间隔改动后立即写盘；和风天气的 Host 由
/// <see cref="QWeatherHostValidator"/> 即时校验，API Key 只写 <see cref="ISecretStore"/>，
/// 界面上永远只显示「已配置 / 未配置」。</para>
/// <para>城市搜索复用宿主 <see cref="CapsuleComposition.Geocoding"/> 的共享 <c>HttpClient</c>，
/// 请求带窗口级取消令牌：窗口关闭后晚到的结果不再写界面。</para>
/// </remarks>
internal sealed partial class WeatherPage : UserControl, ISettingsPage
{
    /// <summary>手动刷新后的冷却时长（秒）：冷却期内按钮置灰并显示剩余时间。</summary>
    private const int RefreshCooldownSeconds = 60;

    private readonly SettingsSession _session;
    private readonly List<CityChoice> _candidates = [];
    private readonly DispatcherTimer _applyTimer;
    private readonly DispatcherTimer _refreshCooldownTimer;

    private bool _loading = true;
    private bool _searching;
    private bool _refreshing;
    private bool _manualCityPending;
    private int _refreshCooldownRemaining;

    /// <summary>本次会话按出口 IP 取到的城市；为空表示还没取到或取失败。</summary>
    private string? _detectedCity;

    /// <summary>按出口 IP 定位已经失败过：界面改提示手动选择城市，不再显示「按出口 IP 自动定位」。</summary>
    private bool _detectedCityFailed;

    /// <param name="session">设置会话，提供配置、凭据、地理编码与天气服务。</param>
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

        // 天气开着且为自动定位时，按出口 IP 取一次城市名填进「当前定位城市」。
        _ = RefreshDetectedCityAsync();
    }

    /// <inheritdoc />
    public void Refresh()
    {
        bool wasLoading = _loading;
        _loading = true;

        WeatherSettings weather = _session.Settings.Island.Weather;

        OpenMeteoOption.IsChecked = weather.Provider == WeatherProviderKind.OpenMeteo;
        QWeatherOption.IsChecked = weather.Provider == WeatherProviderKind.QWeather;

        // 每次进页面都按配置重算定位方式，未落地的手动选择不再保留。
        _manualCityPending = false;
        AutoLocationOption.IsChecked = weather.LocationMode == WeatherLocationMode.Auto;
        ManualLocationOption.IsChecked = weather.LocationMode == WeatherLocationMode.Manual;

        if (HostBox.Text != weather.QWeatherHost)
        {
            HostBox.Text = weather.QWeatherHost;
        }

        SelectInterval(weather.RefreshIntervalMinutes);

        // 手动定位下把已选城市回填到输入框，否则面板里看不到当前用的是哪个城市。
        if (weather.LocationMode == WeatherLocationMode.Manual && !string.IsNullOrWhiteSpace(weather.CityName))
        {
            CitySearchBox.Text = weather.CityName;
        }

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

        if (mode == WeatherLocationMode.Manual && (weather.Latitude is null || weather.Longitude is null))
        {
            // 还没有坐标：先展开手动选择面板让用户挑城市，选中后才真正切到手动定位。
            // 配置此时仍是自动定位，选中城市时再一并写入经纬度。
            _manualCityPending = true;
            UpdateDependentState();
            return;
        }

        _manualCityPending = false;
        weather.LocationMode = mode;
        UpdateDependentState();
        Apply();

        // 切回自动定位时补一次城市查询，已有结果会直接复用。
        _ = RefreshDetectedCityAsync();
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
        _manualCityPending = false;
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
        SetStatus("API Key 已加密保存，下一次刷新生效。");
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
        SetStatus("已清除和风天气 API Key。");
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
            if (!_session.IsClosed)
            {
                SetStatus($"刷新失败：{ex.Message}");
            }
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

    /// <summary>同步依赖数据源与定位方式的可见性：和风天气子区、城市两种模式互斥显示。</summary>
    private void UpdateDependentState()
    {
        WeatherSettings weather = _session.Settings.Island.Weather;
        bool qweather = weather.Provider == WeatherProviderKind.QWeather;

        WeatherConfigGroup.Visibility = _session.Settings.Island.WeatherCapsuleEnabled
            ? Visibility.Visible
            : Visibility.Collapsed;

        // Host 与 Key 只在和风天气下出现：Open-Meteo 不需要任何凭据。
        QWeatherConfigRows.Visibility = qweather ? Visibility.Visible : Visibility.Collapsed;

        AutoCityRow.Visibility = IsManualCityActive(weather) ? Visibility.Collapsed : Visibility.Visible;
        ManualCityRow.Visibility = IsManualCityActive(weather) ? Visibility.Visible : Visibility.Collapsed;

        FallbackRow.Visibility = qweather && IsFallingBack() ? Visibility.Visible : Visibility.Collapsed;

        UpdateHostStatus();
        UpdateKeyStatus();
        UpdateCacheStatus();
        SelectedCityText.Text = BuildSelectedCityText(weather);
    }

    /// <summary>手动选择面板是否展开：已设为手动定位，或刚点了手动选择但还没挑城市。</summary>
    private bool IsManualCityActive(WeatherSettings weather)
        => _manualCityPending || weather.LocationMode == WeatherLocationMode.Manual;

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
            CacheStatusText.Text = "还没有取到天气数据，点「立即刷新」取一次。";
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

    /// <summary>
    /// 天气开启且为自动定位时，按出口 IP 取一次城市名。
    /// 取不到就把城市标签换成「自动定位失败，请手动选择城市」，并记一条 Warning。
    /// </summary>
    /// <remarks>本步只取城市，不解析坐标，也不发起天气请求。</remarks>
    private async Task RefreshDetectedCityAsync()
    {
        if (_detectedCity is not null
            || !_session.Settings.Island.WeatherCapsuleEnabled
            || _session.Settings.Island.Weather.LocationMode != WeatherLocationMode.Auto
            || _session.Composition is not { } composition)
        {
            return;
        }

        try
        {
            IpCityResult? result = await composition.IpCity.LookupAsync(_session.Token);

            if (_session.IsClosed)
            {
                return;
            }

            if (result is null || string.IsNullOrWhiteSpace(result.City))
            {
                composition.Diagnostics.Write(
                    DateTimeOffset.Now,
                    LogLevel.Warning,
                    "weather/ip-city",
                    "自动定位失败：接口没有返回城市，界面提示手动选择城市。");

                _detectedCityFailed = true;
                SelectedCityText.Text = BuildSelectedCityText(_session.Settings.Island.Weather);
                return;
            }

            composition.Diagnostics.Write(
                DateTimeOffset.Now,
                LogLevel.Information,
                "weather/ip-city",
                string.Concat("自动定位成功：", result.City, "（", result.Ip, "）"));

            _detectedCityFailed = false;
            _detectedCity = result.City;
            SelectedCityText.Text = BuildSelectedCityText(_session.Settings.Island.Weather);
        }
        catch (OperationCanceledException)
        {
            // 窗口关闭时的正常取消。
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (_session.IsClosed)
            {
                return;
            }

            composition.Diagnostics.Write(DateTimeOffset.Now, LogLevel.Error, "weather/ip-city", ex);
            _detectedCityFailed = true;
            SelectedCityText.Text = BuildSelectedCityText(_session.Settings.Island.Weather);
        }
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

    /// <summary>统一的状态提示：空消息直接收起，避免页面上留一段空白行距。</summary>
    private void SetStatus(string? message)
    {
        StatusText.Text = message ?? string.Empty;
        StatusText.Visibility = StatusText.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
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
        SetStatus(_session.SaveAndApply());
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

        // 打开天气后立刻按出口 IP 取城市；关闭时方法内部直接返回。
        _ = RefreshDetectedCityAsync();
    }

    private void OnOpenMeteoAttributionClick(object sender, RoutedEventArgs e)
        => OpenExternal("https://open-meteo.com/");

    private void OnLicenseAttributionClick(object sender, RoutedEventArgs e)
        => OpenExternal("https://creativecommons.org/licenses/by/4.0/");

    /// <summary>用默认浏览器打开公开链接；失败不打断设置页，也不弹错误框。</summary>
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

    /// <summary>自动定位下显示按 IP 取到的城市或失败提示，手动定位下显示城市与坐标。</summary>
    private string BuildSelectedCityText(WeatherSettings weather)
    {
        if (weather.LocationMode == WeatherLocationMode.Auto)
        {
            if (!string.IsNullOrEmpty(_detectedCity))
            {
                return _detectedCity;
            }

            return _detectedCityFailed ? "自动定位失败，请手动选择城市" : "按出口 IP 自动定位";
        }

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
