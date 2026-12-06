using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Pawland.App.Capsules;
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
/// <para>数据源、定位方式、刷新间隔改动后立即写盘；和风天气的专属 Host 由
/// <see cref="QWeatherHostValidator"/> 即时校验，API Key 只写 <see cref="ISecretStore"/>，
/// 界面上永远只显示「已配置 / 未配置」。</para>
/// <para>地区检索完全由宿主 <c>CapsuleComposition.RegionCatalog</c> 的本地行政区划目录完成，
/// 不请求第三方天气或地理编码接口；请求带窗口级取消令牌，窗口关闭后晚到的结果不再写界面。</para>
/// <para>自动定位不在本页单独查询：界面只读 <c>CapsuleCoordinator.Weather</c> 的定位结果，
/// 与灵动岛共用同一真源，避免设置页与调度器各持一份可能过期的地区名。</para>
/// </remarks>
internal sealed partial class WeatherPage : UserControl, ISettingsPage
{
    /// <summary>手动刷新后的冷却时长（秒）：冷却期内按钮置灰并显示剩余时间。</summary>
    private const int RefreshCooldownSeconds = 60;

    /// <summary>地区输入框的过滤防抖间隔，避免每次按键都检索整份目录。</summary>
    private static readonly TimeSpan CityFilterDelay = TimeSpan.FromMilliseconds(220);

    private readonly SettingsSession _session;
    private readonly ObservableCollection<AdministrativeRegion> _cityCandidates = [];
    private readonly DispatcherTimer _applyTimer;
    private readonly DispatcherTimer _refreshCooldownTimer;
    private readonly DispatcherTimer _cityFilterTimer;

    private TextBox? _cityInput;
    private bool _loading = true;
    private bool _refreshing;
    private bool _manualCityPending;
    private bool _fillingCity;
    private bool _autoLocationRequested;
    private bool _autoLocationFailed;
    private bool _autoLocationFailureLogged;
    private int _refreshCooldownRemaining;

    /// <summary>初始化「天气服务」设置页。</summary>
    /// <param name="session">设置会话，提供配置、凭据、行政区划目录与天气服务。</param>
    public WeatherPage(SettingsSession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        InitializeComponent();

        BuildIntervalOptions();

        _session = session;

        // 每次过滤只改集合内容、不替换 ItemsSource，避免编辑中的文本被重新绑定打断。
        CityBox.ItemsSource = _cityCandidates;
        CityBox.Loaded += OnCityBoxLoaded;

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

        _cityFilterTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = CityFilterDelay,
        };
        _cityFilterTimer.Tick += OnCityFilterTimerTick;

        _session.RefreshStateChanged += OnRefreshStateChanged;
        _session.Updated += OnSessionUpdated;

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

        // 每次进页面都按配置重算定位方式，未落地的手动选择不再保留。
        _manualCityPending = false;
        AutoLocationOption.IsChecked = weather.LocationMode == WeatherLocationMode.Auto;
        ManualLocationOption.IsChecked = weather.LocationMode == WeatherLocationMode.Manual;

        if (HostBox.Text != weather.QWeatherHost)
        {
            HostBox.Text = weather.QWeatherHost;
        }

        SelectInterval(weather.RefreshIntervalMinutes);

        // 手动定位下回填已选地区的完整展示名，自动定位下清空，避免留下上一个地区的文本。
        bool manual = weather.LocationMode == WeatherLocationMode.Manual;
        FillCityBox(manual ? weather.ToRegion()?.FullName ?? string.Empty : string.Empty);

        QWeatherKeyBox.Clear();
        WeatherCapsuleSwitch.IsChecked = _session.Settings.Island.WeatherCapsuleEnabled;

        _loading = wasLoading;
        UpdateDependentState();

        // 天气开启时确保本地目录可用：有效期内直接命中磁盘缓存，不产生网络请求。
        if (_session.Settings.Island.WeatherCapsuleEnabled)
        {
            _ = EnsureRegionCatalogAsync();
        }

        // 天气已开启且尚无定位结果时补一次定位，结果经会话事件回到本页。
        RequestAutoLocation();
    }

    /// <inheritdoc />
    public void Detach()
    {
        _applyTimer.Stop();
        _applyTimer.Tick -= OnApplyTimerTick;
        _refreshCooldownTimer.Stop();
        _refreshCooldownTimer.Tick -= OnRefreshCooldownTick;
        _cityFilterTimer.Stop();
        _cityFilterTimer.Tick -= OnCityFilterTimerTick;
        _session.RefreshStateChanged -= OnRefreshStateChanged;
        _session.Updated -= OnSessionUpdated;

        CityBox.Loaded -= OnCityBoxLoaded;
        if (_cityInput is not null)
        {
            _cityInput.TextChanged -= OnCityInputTextChanged;
            _cityInput = null;
        }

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

        if (mode == WeatherLocationMode.Manual && !weather.HasManualRegion)
        {
            // 尚未配置区划：先展开手动选择面板供用户选择地区，选中后才切换为手动定位，
            // 并一并写入结构化区划。
            _manualCityPending = true;
            UpdateDependentState();
            _ = EnsureRegionCatalogAsync();
            return;
        }

        _manualCityPending = false;
        weather.LocationMode = mode;

        if (mode == WeatherLocationMode.Manual && weather.ToRegion() is { } region)
        {
            // 已有手动区划时回填完整展示名，避免展开面板后输入框是空的。
            FillCityBox(region.FullName);
        }

        UpdateDependentState();
        Apply();

        // 切回自动定位时补一次刷新，让协调器重新定位并把结果显示到胶囊上。
        if (mode == WeatherLocationMode.Auto)
        {
            RequestAutoLocation();
        }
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

    /// <summary>取到可编辑下拉框内部的输入框，用于监听用户输入并触发本地过滤。</summary>
    /// <param name="sender">下拉框本身。</param>
    /// <param name="e">事件参数。</param>
    private void OnCityBoxLoaded(object sender, RoutedEventArgs e) => AttachCityInput();

    /// <summary>绑定输入框的文本变化事件；模板尚未生成时等下一次 <see cref="FrameworkElement.Loaded"/> 再试。</summary>
    private void AttachCityInput()
    {
        if (_cityInput is not null)
        {
            return;
        }

        CityBox.ApplyTemplate();

        if (CityBox.Template?.FindName("PART_EditableTextBox", CityBox) is TextBox input)
        {
            _cityInput = input;
            input.TextChanged += OnCityInputTextChanged;
        }
    }

    private void OnCityInputTextChanged(object sender, TextChangedEventArgs e)
    {
        // 回填已选地区或被选中条目时的文本变化不触发过滤，否则下拉会被反复展开。
        if (_loading || _fillingCity)
        {
            return;
        }

        _cityFilterTimer.Stop();

        if (CityBox.Text.Trim().Length == 0)
        {
            ClearCityCandidates();
            return;
        }

        _cityFilterTimer.Start();
    }

    private void OnCityFilterTimerTick(object? sender, EventArgs e)
    {
        _cityFilterTimer.Stop();
        _ = FilterCityAsync();
    }

    private void OnCitySelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || _fillingCity || CityBox.SelectedItem is not AdministrativeRegion region)
        {
            return;
        }

        CommitRegion(region);
    }

    private void OnCityKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        e.Handled = true;
        CommitSelectedCity();
    }

    private void OnSaveKeyClick(object sender, RoutedEventArgs e)
    {
        if (_session.Composition is not { } composition)
        {
            ShowHint("当前无法访问安全存储，无法保存 API Key");
            return;
        }

        string key = QWeatherKeyBox.Password.Trim();
        if (key.Length == 0)
        {
            ShowHint("请先输入 API Key");
            return;
        }

        try
        {
            composition.Secrets.WriteString(SecretSlots.QWeatherKey, key);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ShowHint($"保存失败：{ex.Message}");
            return;
        }
        finally
        {
            // 明文仅在本次写入时读取，操作完成后立即清空输入框。
            QWeatherKeyBox.Clear();
        }

        UpdateKeyStatus();

        // 凭据变化只影响数据源实现内部的熔断状态，必须重建服务才能解除原凭据留下的暂停。
        _session.Coordinator?.ResetWeatherAfterCredentialChange();
        ShowHint("API Key 已加密保存");
    }

    private void OnClearKeyClick(object sender, RoutedEventArgs e)
    {
        if (_session.Composition is not { } composition)
        {
            ShowHint("当前无法访问安全存储，无法清除 API Key");
            return;
        }

        try
        {
            composition.Secrets.Delete(SecretSlots.QWeatherKey);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ShowHint($"清除失败：{ex.Message}");
            return;
        }

        QWeatherKeyBox.Clear();
        UpdateKeyStatus();
        _session.Coordinator?.ResetWeatherAfterCredentialChange();
        ShowHint("已清除和风天气 API Key");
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
                ShowHint($"刷新失败：{ex.Message}");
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

    private void OnApplyTimerTick(object? sender, EventArgs e)
    {
        _applyTimer.Stop();
        Apply();
    }

    private void OnRefreshStateChanged(object? sender, EventArgs e)
    {
        if (_session.IsClosed)
        {
            return;
        }

        UpdateAutoCityText();

        if (!_refreshing)
        {
            UpdateCacheStatus();
        }
    }

    /// <summary>后台自动定位或天气刷新完成后即时更新定位胶囊与当前数据摘要。</summary>
    /// <param name="sender">设置会话。</param>
    /// <param name="e">事件参数。</param>
    private void OnSessionUpdated(object? sender, EventArgs e)
    {
        if (_session.IsClosed)
        {
            return;
        }

        UpdateAutoCityText();
        UpdateCacheStatus();
    }

    /// <summary>同步依赖数据源与定位方式的可见性：和风天气子区、地区两种模式互斥显示。</summary>
    private void UpdateDependentState()
    {
        WeatherSettings weather = _session.Settings.Island.Weather;
        bool qweather = weather.Provider == WeatherProviderKind.QWeather;

        WeatherConfigGroup.Visibility = _session.Settings.Island.WeatherCapsuleEnabled
            ? Visibility.Visible
            : Visibility.Collapsed;

        // Host 与 Key 只在和风天气下出现：Open-Meteo 不需要任何凭据。
        QWeatherConfigRows.Visibility = qweather ? Visibility.Visible : Visibility.Collapsed;

        bool manual = IsManualCityActive(weather);
        AutoCityRow.Visibility = manual ? Visibility.Collapsed : Visibility.Visible;
        ManualCityRow.Visibility = manual ? Visibility.Visible : Visibility.Collapsed;

        if (manual)
        {
            // 面板首次展开时模板才真正生成，这里补一次绑定，确保输入即可过滤。
            AttachCityInput();
        }

        FallbackRow.Visibility = qweather && IsFallingBack() ? Visibility.Visible : Visibility.Collapsed;

        UpdateHostStatus();
        UpdateKeyStatus();
        UpdateCacheStatus();
        UpdateAutoCityText();
    }

    /// <summary>手动选择面板是否展开：已设为手动定位，或刚点了手动选择但还没挑地区。</summary>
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

    /// <summary>自动定位胶囊按协调器的定位结果重绘，口径与灵动岛一致。</summary>
    private void UpdateAutoCityText() => SelectedCityText.Text = BuildAutoCityText();

    /// <summary>
    /// 自动定位胶囊的展示文本：已匹配区划显示完整展示名，未匹配时区分定位失败与进行中。
    /// </summary>
    /// <returns>自动定位一行的文本。</returns>
    private string BuildAutoCityText()
    {
        if (_session.Coordinator is not { } coordinator)
        {
            return "自动定位";
        }

        WeatherCapsuleService weather = coordinator.Weather;

        if (weather.AutoLocation is { } region)
        {
            _autoLocationFailed = false;
            return region.FullName;
        }

        if (weather.LastAutoLocationFailed || _autoLocationFailed)
        {
            LogAutoLocationFailure();
            return "自动定位失败，请手动选择地区";
        }

        return _autoLocationRequested ? "正在定位…" : "自动定位";
    }

    /// <summary>
    /// 天气开启且处于自动定位、但协调器还没有定位结果时补一次刷新，让定位结果经
    /// <see cref="SettingsSession.Updated"/> 回到本页；每个页面会话只补一次，避免反复请求。
    /// </summary>
    private void RequestAutoLocation()
    {
        if (_autoLocationRequested
            || _session.Coordinator is not { } coordinator
            || !_session.Settings.Island.WeatherCapsuleEnabled
            || _session.Settings.Island.Weather.LocationMode != WeatherLocationMode.Auto
            || coordinator.Weather.AutoLocation is not null
            || coordinator.Weather.LastAutoLocationFailed)
        {
            return;
        }

        _autoLocationRequested = true;
        _autoLocationFailed = false;
        WriteLog(LogLevel.Information, "自动定位补刷新已发起。");
        _ = RefreshForAutoLocationAsync(coordinator);
    }

    /// <summary>为补全自动定位执行一次刷新；失败只影响本页的补定位，不打断其余操作。</summary>
    /// <param name="coordinator">胶囊调度器。</param>
    private async Task RefreshForAutoLocationAsync(CapsuleCoordinator coordinator)
    {
        try
        {
            await coordinator.RefreshWeatherNowAsync(_session.Token);
        }
        catch (OperationCanceledException)
        {
            // 窗口关闭时的正常取消。
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!_session.IsClosed)
            {
                _session.Composition?.Diagnostics.Write(DateTimeOffset.Now, LogLevel.Warning, "weather/auto-location", ex);
            }
        }
        finally
        {
            if (!_session.IsClosed)
            {
                // 补定位结束仍无结果时按失败展示，下次进页面可以重新发起。
                _autoLocationRequested = false;
                _autoLocationFailed = coordinator.Weather.AutoLocation is null;
                WriteLog(
                    _autoLocationFailed ? LogLevel.Warning : LogLevel.Information,
                    _autoLocationFailed ? "自动定位补刷新结束，未获得区划。" : "自动定位补刷新结束，已获得区划。");

                UpdateAutoCityText();
            }
        }
    }

    /// <summary>自动定位失败只在本次页面会话内记一次 Warning，避免每次重绘都写日志。</summary>
    private void LogAutoLocationFailure()
    {
        if (_autoLocationFailureLogged)
        {
            return;
        }

        _autoLocationFailureLogged = true;
        WriteLog(LogLevel.Warning, "自动定位没有匹配到区划，界面提示手动选择地区。");
    }

    /// <summary>写一条设置页诊断日志；组合根缺失时忽略。</summary>
    /// <param name="level">日志级别。</param>
    /// <param name="message">日志内容。</param>
    private void WriteLog(LogLevel level, string message)
        => _session.Composition?.Diagnostics.Write(DateTimeOffset.Now, level, "weather/auto-location", message);

    /// <summary>确保本地行政区划目录已载入；目录不可用时只提示，不阻塞输入。</summary>
    private async Task EnsureRegionCatalogAsync()
    {
        if (_session.Composition is not { } composition || _session.IsClosed)
        {
            return;
        }

        try
        {
            await composition.RegionCatalog.GetRegionsAsync(_session.Token);
        }
        catch (OperationCanceledException)
        {
            // 窗口关闭时的正常取消。
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!_session.IsClosed)
            {
                ShowHint("本地区划目录暂时不可用，请稍后重试");
            }
        }
    }

    /// <summary>按输入关键词刷新下拉候选；关键词已变化时丢弃本轮结果，交给下一轮过滤。</summary>
    private async Task FilterCityAsync()
    {
        if (_loading || _fillingCity || _session.IsClosed || _session.Composition is not { } composition)
        {
            return;
        }

        string query = CityBox.Text.Trim();
        if (query.Length == 0)
        {
            ClearCityCandidates();
            return;
        }

        try
        {
            await composition.RegionCatalog.GetRegionsAsync(_session.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!_session.IsClosed)
            {
                ShowHint("本地区划目录暂时不可用，请稍后重试");
            }

            return;
        }

        if (_session.IsClosed || _fillingCity || !string.Equals(CityBox.Text.Trim(), query, StringComparison.Ordinal))
        {
            return;
        }

        ApplyCityCandidates(composition.RegionCatalog.Search(query));
    }

    /// <summary>把检索结果写入下拉候选，有结果时展开下拉供直接点选。</summary>
    /// <param name="regions">按匹配程度排序的区划条目。</param>
    private void ApplyCityCandidates(IReadOnlyList<AdministrativeRegion> regions)
    {
        _fillingCity = true;
        try
        {
            _cityCandidates.Clear();
            foreach (AdministrativeRegion region in regions)
            {
                _cityCandidates.Add(region);
            }
        }
        finally
        {
            _fillingCity = false;
        }

        CityBox.IsDropDownOpen = _cityCandidates.Count > 0;
    }

    /// <summary>清空下拉候选并收起下拉。</summary>
    private void ClearCityCandidates()
    {
        _fillingCity = true;
        try
        {
            _cityCandidates.Clear();
        }
        finally
        {
            _fillingCity = false;
        }

        CityBox.IsDropDownOpen = false;
    }

    /// <summary>回车确认：优先用下拉里选中的条目，其次用与输入完全一致的条目，最后取首个候选。</summary>
    private void CommitSelectedCity()
    {
        if (_cityCandidates.Count == 0)
        {
            ShowHint("没有匹配的地区，请尝试加上省份后重试");
            return;
        }

        if (CityBox.SelectedItem is AdministrativeRegion selected)
        {
            CommitRegion(selected);
            return;
        }

        string text = CityBox.Text.Trim();
        AdministrativeRegion? exact = null;
        foreach (AdministrativeRegion region in _cityCandidates)
        {
            if (string.Equals(region.FullName, text, StringComparison.Ordinal))
            {
                exact = region;
                break;
            }
        }

        CommitRegion(exact ?? _cityCandidates[0]);
    }

    /// <summary>把一个区划条目落盘为手动定位目标，并让灵动岛按新地区刷新。</summary>
    /// <param name="region">用户选中的区划条目。</param>
    private void CommitRegion(AdministrativeRegion region)
    {
        WeatherSettings weather = _session.Settings.Island.Weather;

        _manualCityPending = false;
        weather.LocationMode = WeatherLocationMode.Manual;
        weather.RegionCode = region.Code;
        weather.Province = region.Province;
        weather.City = region.City;
        weather.District = region.District;

        // 回填完整展示名，用户能直接看到当前生效的三级区划。
        FillCityBox(region.FullName);

        _loading = true;
        ManualLocationOption.IsChecked = true;
        _loading = false;

        UpdateDependentState();

        // 保存后由调度器按定位变化重置节拍并立即刷新，本页不重复发起请求。
        Apply();
        ShowHint($"已切换地区为「{region.FullName}」");
    }

    /// <summary>回填输入框文本；回填期间不触发过滤，也不展开下拉。</summary>
    /// <param name="text">要显示的完整展示名，自动定位或未选择时为空串。</param>
    private void FillCityBox(string text)
    {
        // 回填前停掉待执行的过滤：否则它会对回填后的展示名再检索一次并重新展开下拉。
        _cityFilterTimer.Stop();

        _fillingCity = true;
        try
        {
            _cityCandidates.Clear();
            CityBox.SelectedItem = null;
            CityBox.Text = text;
            CityBox.IsDropDownOpen = false;
        }
        finally
        {
            _fillingCity = false;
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

    /// <summary>在设置窗口顶部浮层显示一行提示；单行提示不带句末句号。</summary>
    /// <param name="message">提示文本；为空时不显示。</param>
    private void ShowHint(string? message)
    {
        if (string.IsNullOrWhiteSpace(message) || _session.IsClosed)
        {
            return;
        }

        if (Window.GetWindow(this) is SettingsWindow window)
        {
            window.ShowHint(message.TrimEnd('。'));
        }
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
        ShowHint(_session.SaveAndApply());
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

        // 打开天气后补一次定位；关闭时方法内部直接返回。
        RequestAutoLocation();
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
