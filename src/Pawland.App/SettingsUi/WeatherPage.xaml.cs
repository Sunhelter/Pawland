using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Pawland.Core.Capsules;
using Pawland.Core.Diagnostics;
using Pawland.Core.Location;
using Pawland.Core.Security;
using Pawland.Core.Settings;
using Pawland.Core.Weather;

namespace Pawland.App.SettingsUi;

/// <summary>
/// 设置窗口的第四个分组：天气服务（ADR-0006、ADR-0007）。
/// </summary>
/// <remarks>
/// <para>数据源、定位方式、刷新间隔改动后立即写盘；和风天气的专属 Host 由
/// <see cref="QWeatherProvider.TryNormalizeHost"/> 即时校验，API Key 只写 <see cref="ISecretStore"/>，
/// 界面上永远只显示「已配置 / 未配置」。</para>
/// <para>城市按定位方式互斥显示两行：自动定位订阅 <see cref="IAutoLocationService"/> 的状态并展示完整地名，
/// 手动选择优先检索内置大陆目录，本地无命中时才防抖查询其他地区接口。未选定有效地点前不写入手动模式。</para>
/// <para>非模态反馈统一走 <see cref="SettingsWindow.ShowHint"/>，页面内不再保留底部状态行。</para>
/// </remarks>
internal sealed partial class WeatherPage : UserControl, ISettingsPage
{
    /// <summary>手动刷新后的冷却时长（秒）：冷却期内按钮置灰并显示剩余时间。</summary>
    private const int RefreshCooldownSeconds = 60;

    /// <summary>其他地区检索的防抖时长（毫秒）：本地无命中后才开始计时。</summary>
    private const int CitySearchDebounceMilliseconds = 350;

    /// <summary>内置大陆目录的候选项上限：中文关键词常命中同城多个区县，需要足够多以支持滚动浏览。</summary>
    private const int MaxLocalCityCandidates = 60;

    /// <summary>其他地区接口的候选项上限：结果按相关度排序，取前若干条即可。</summary>
    private const int MaxRemoteCityCandidates = 15;

    /// <summary>检索框的默认说明行。</summary>
    private const string CitySearchHint = "支持中文、拼音、简拼与六位区划代码";

    /// <summary>检索无结果时的说明行。</summary>
    private const string CitySearchEmptyHint = "未找到匹配的地区，请尝试其他关键词";

    private readonly SettingsSession _session;
    private readonly IAutoLocationService? _autoLocation;
    private readonly ICurrentPlaceService? _currentPlace;
    private readonly DispatcherTimer _applyTimer;
    private readonly DispatcherTimer _refreshCooldownTimer;
    private readonly DispatcherTimer _citySearchTimer;

    private bool _loading = true;
    private bool _refreshing;
    private bool _relocating;
    private bool _manualSelected;
    private bool _suppressCityTextChange;
    private bool _detached;
    private int _refreshCooldownRemaining;
    private int _citySearchSequence;
    private CancellationTokenSource? _citySearchCancellation;

    /// <summary>已回填到检索框的地名；文本等于它说明是回填而非用户输入，不触发检索。</summary>
    private string _cityTextFromFill = string.Empty;

    /// <summary>初始化「天气服务」设置页。</summary>
    /// <param name="session">设置会话，提供配置、凭据、定位与天气服务。</param>
    public WeatherPage(SettingsSession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        InitializeComponent();

        BuildIntervalOptions();

        _session = session;
        _autoLocation = session.AutoLocation;
        _currentPlace = session.CurrentPlace;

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

        _citySearchTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(CitySearchDebounceMilliseconds),
        };
        _citySearchTimer.Tick += OnCitySearchTick;

        // 可编辑下拉的输入框是模板内的 TextBox，路由事件在这里统一接收，不直接依赖模板部件。
        CityBox.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler(OnCityTextChanged));

        _session.RefreshStateChanged += OnRefreshStateChanged;
        _session.Updated += OnSessionUpdated;

        if (_autoLocation is not null)
        {
            _autoLocation.StateChanged += OnAutoLocationStateChanged;
        }

        IsVisibleChanged += OnPageVisibilityChanged;

        Refresh();
        _loading = false;
        UpdateDependentState();
    }

    /// <inheritdoc />
    public void Refresh()
    {
        if (_detached)
        {
            return;
        }

        bool wasLoading = _loading;
        _loading = true;

        WeatherSettings weather = _session.Settings.Island.Weather;

        OpenMeteoOption.IsChecked = weather.Provider == WeatherProviderKind.OpenMeteo;
        QWeatherOption.IsChecked = weather.Provider == WeatherProviderKind.QWeather;

        _manualSelected = weather.LocationMode == WeatherLocationMode.Manual;
        AutoLocationOption.IsChecked = !_manualSelected;
        ManualLocationOption.IsChecked = _manualSelected;

        if (HostBox.Text != weather.QWeatherHost)
        {
            HostBox.Text = weather.QWeatherHost;
        }

        SelectInterval(weather.RefreshIntervalMinutes);

        QWeatherKeyBox.Clear();
        WeatherCapsuleSwitch.IsChecked = _session.Settings.Island.WeatherCapsuleEnabled;

        // 回填当前城市，用户切换分组后仍能看到当前使用的城市。
        CityBox.ItemsSource = null;
        CityBox.IsDropDownOpen = false;
        SetCityText(weather.HasPlace ? weather.FullName : string.Empty);
        ManualCityHintText.Text = CitySearchHint;

        _loading = wasLoading;
        UpdateDependentState();
    }

    /// <inheritdoc />
    public void Detach()
    {
        if (_detached)
        {
            return;
        }

        _detached = true;

        _applyTimer.Stop();
        _applyTimer.Tick -= OnApplyTimerTick;
        _refreshCooldownTimer.Stop();
        _refreshCooldownTimer.Tick -= OnRefreshCooldownTick;
        _citySearchTimer.Stop();
        _citySearchTimer.Tick -= OnCitySearchTick;

        // 放弃在途检索：晚到的响应由序号与令牌双重拦截，不会回到已关闭的界面。
        _citySearchSequence++;
        CancelCitySearch();

        _session.RefreshStateChanged -= OnRefreshStateChanged;
        _session.Updated -= OnSessionUpdated;

        if (_autoLocation is not null)
        {
            _autoLocation.StateChanged -= OnAutoLocationStateChanged;
        }

        IsVisibleChanged -= OnPageVisibilityChanged;

        // 关闭窗口时清空输入：Key 不允许停留在任何控件或后续代码路径里。
        QWeatherKeyBox.Clear();
        CityBox.ItemsSource = null;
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
        _manualSelected = mode == WeatherLocationMode.Manual;

        if (mode == WeatherLocationMode.Auto)
        {
            weather.LocationMode = WeatherLocationMode.Auto;
            UpdateDependentState();

            // 没有可用的自动定位结果时就地探测一次。
            EnsureAutoLocationProbe();
            Apply();
            return;
        }

        // 手动选择先展开检索行，未选定城市前不改动配置。
        UpdateDependentState();

        // 把当前城市带进检索框，切回手动不必重新输入。
        SetCityText(weather.HasPlace ? weather.FullName : string.Empty);
        CityBox.Focus();

        if (weather.HasPlace)
        {
            weather.LocationMode = WeatherLocationMode.Manual;
            Apply();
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
        string normalized = QWeatherProvider.TryDescribeHost(HostBox.Text, out string host, out _)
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
        ShowHint("已保存 API Key，正在刷新天气数据");
        _ = RefreshWeatherAfterCredentialChangeAsync();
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
        ShowHint("已清除 API Key，正在刷新天气数据");
        _ = RefreshWeatherAfterCredentialChangeAsync();
    }

    private async void OnRefreshNowClick(object sender, RoutedEventArgs e)
    {
        if (_session.Coordinator is not { } coordinator || _refreshing || _detached)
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

            if (!_detached)
            {
                UpdateCacheStatus();
            }
        }
    }

    /// <summary>丢弃现有定位结果并重新探测，天气开启时联动刷新天气。</summary>
    private async void OnRelocateClick(object sender, RoutedEventArgs e)
    {
        if (_detached || _relocating || _session.Coordinator is not { } coordinator)
        {
            return;
        }

        _relocating = true;
        RelocateButton.IsEnabled = false;

        try
        {
            await coordinator.ForceRelocateAndRefreshWeatherAsync(_session.Token);
        }
        catch (OperationCanceledException)
        {
            // 窗口关闭或应用退出时的正常取消。
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ShowHint("重新定位失败，请稍后重试");
        }
        finally
        {
            _relocating = false;

            if (!_detached)
            {
                UpdateAutoCityStatus();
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
        if (_detached || _refreshing)
        {
            return;
        }

        UpdateCacheStatus();
    }

    private void OnSessionUpdated(object? sender, EventArgs e)
    {
        if (!_detached)
        {
            UpdateCacheStatus();
        }
    }

    /// <summary>定位状态在后台线程变化，这里切回 UI 线程刷新文案与按钮。</summary>
    private void OnAutoLocationStateChanged(object? sender, EventArgs e)
    {
        if (_detached || Dispatcher.HasShutdownStarted)
        {
            return;
        }

        Dispatcher.BeginInvoke(UpdateAutoCityStatus, DispatcherPriority.Background);
    }

    /// <summary>页面显示后按需触发一次自动定位探测，天气关闭或已有结果时不触发。</summary>
    private void OnPageVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_detached || !IsVisible)
        {
            return;
        }

        EnsureAutoLocationProbe();
    }

    /// <summary>检索框输入变化：内置大陆目录优先，本地无命中时才启动防抖查询。</summary>
    private void OnCityTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading || _suppressCityTextChange || _detached)
        {
            return;
        }

        string query = CityBox.Text.Trim();
        if (query.Length == 0)
        {
            _citySearchTimer.Stop();
            _citySearchSequence++;
            CancelCitySearch();
            ClearCityCandidates();
            return;
        }

        // 回填的地名不算检索意图，保持下拉收起。
        if (string.Equals(query, _cityTextFromFill, StringComparison.Ordinal))
        {
            return;
        }

        _cityTextFromFill = string.Empty;

        List<LocationPlace> local = SearchMainlandPlaces(query);
        if (local.Count > 0)
        {
            // 本地命中即为最终结果：不发起任何外部请求。
            _citySearchTimer.Stop();
            _citySearchSequence++;
            CancelCitySearch();
            ShowCityCandidates(local);
            return;
        }

        _citySearchTimer.Stop();
        _citySearchTimer.Start();

        // 等待远程结果期间先收起旧候选，避免下拉里残留上一次关键词的条目。
        CityBox.IsDropDownOpen = false;
    }

    private void OnCitySearchTick(object? sender, EventArgs e)
    {
        _citySearchTimer.Stop();
        _ = SearchOtherRegionsAsync();
    }

    private void OnCitySelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // 下拉展开时用方向键浏览会连续触发本事件：此时不提交，等下拉关闭后再提交最终结果。
        if (_loading || _suppressCityTextChange || _detached || CityBox.IsDropDownOpen)
        {
            return;
        }

        if (CityBox.SelectedItem is LocationPlace place)
        {
            CommitCitySelection(place);
        }
    }

    /// <summary>下拉关闭时提交最终选中的城市：鼠标点击、回车与方向键浏览后关闭都走这里。</summary>
    private void OnCityDropDownClosed(object? sender, EventArgs e)
    {
        if (_loading || _suppressCityTextChange || _detached)
        {
            return;
        }

        if (CityBox.SelectedItem is LocationPlace place)
        {
            CommitCitySelection(place);
        }
    }

    /// <summary>把选中的城市写入唯一真源并切到手动定位。</summary>
    /// <param name="place">选中的位置。</param>
    private void CommitCitySelection(LocationPlace place)
    {
        if (!place.IsValid)
        {
            return;
        }

        WeatherSettings weather = _session.Settings.Island.Weather;
        weather.LocationMode = WeatherLocationMode.Manual;

        // 城市只写进唯一真源，天气与方向判定都读它。
        if (_currentPlace is { } currentPlace)
        {
            currentPlace.ApplyManual(place);
        }
        else
        {
            weather.ApplyPlace(place, PlaceOrigin.Manual, DateTimeOffset.Now);
        }

        // 手动确定城市后，在途的自动探测结果不能再覆盖它。
        _autoLocation?.Reset();
        _manualSelected = true;

        // 不能清空 ItemsSource：可编辑下拉会在事件返回后按新选中项再同步文本，覆写回填的地名。
        _cityTextFromFill = place.FullName;
        _suppressCityTextChange = true;
        try
        {
            CityBox.Text = place.FullName;
            CityBox.IsDropDownOpen = false;
        }
        finally
        {
            _suppressCityTextChange = false;
        }

        ManualCityHintText.Text = CitySearchHint;
        SetLocationModeOption(WeatherLocationMode.Manual);

        // 城市与定位方式已随 ApplyManual 一并落盘，这里只刷新界面，避免同一改动写两次文件。
        if (_currentPlace is not null)
        {
            UpdateDependentState();
        }
        else
        {
            Apply();
        }
    }

    /// <summary>同步依赖数据源与定位方式的可见性：和风天气子区、城市两种模式互斥显示。</summary>
    private void UpdateDependentState()
    {
        if (_detached)
        {
            return;
        }

        WeatherSettings weather = _session.Settings.Island.Weather;
        bool qweather = weather.Provider == WeatherProviderKind.QWeather;

        WeatherConfigGroup.Visibility = _session.Settings.Island.WeatherCapsuleEnabled
            ? Visibility.Visible
            : Visibility.Collapsed;

        // Host 与 Key 只在和风天气下出现：Open-Meteo 不需要任何凭据。
        QWeatherConfigRows.Visibility = qweather ? Visibility.Visible : Visibility.Collapsed;

        AutoCityRow.Visibility = _manualSelected ? Visibility.Collapsed : Visibility.Visible;
        ManualCityRow.Visibility = _manualSelected ? Visibility.Visible : Visibility.Collapsed;

        FallbackRow.Visibility = qweather && IsFallingBack() ? Visibility.Visible : Visibility.Collapsed;

        UpdateHostStatus();
        UpdateKeyStatus();
        UpdateCacheStatus();
        UpdateAutoCityStatus();
    }

    /// <summary>按定位状态刷新自动定位子区的文案与按钮可用性。</summary>
    private void UpdateAutoCityStatus()
    {
        if (_detached)
        {
            return;
        }

        IAutoLocationService? autoLocation = _autoLocation;
        LocationProbeState state = autoLocation?.State ?? LocationProbeState.Idle;

        AutoCityStatusText.Text = LocationProbeText.Describe(state, _currentPlace?.Current);
        RelocateButton.IsEnabled = !_relocating
            && autoLocation is not null
            && state != LocationProbeState.Locating;
    }

    private bool IsFallingBack()
    {
        if (_session.Composition is { } composition)
        {
            return composition.WeatherFallsBackToOpenMeteo;
        }

        WeatherSettings weather = _session.Settings.Island.Weather;
        return weather.Provider == WeatherProviderKind.QWeather
            && !QWeatherProvider.TryNormalizeHost(weather.QWeatherHost, out _);
    }

    private void UpdateHostStatus()
    {
        QWeatherProvider.TryDescribeHost(HostBox.Text, out _, out string message);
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
        bool wasLoading = _loading;
        _loading = true;
        _manualSelected = mode == WeatherLocationMode.Manual;
        AutoLocationOption.IsChecked = !_manualSelected;
        ManualLocationOption.IsChecked = _manualSelected;
        _loading = wasLoading;
    }

    /// <summary>在本地内置目录中检索，返回可直接展示的候选位置。</summary>
    /// <param name="query">检索关键词。</param>
    /// <returns>候选位置；未配置组合根或目录无命中时为空集合。</returns>
    private List<LocationPlace> SearchMainlandPlaces(string query)
    {
        if (_session.Composition is not { } composition)
        {
            return [];
        }

        IReadOnlyList<MainlandRegion> regions = composition.RegionCatalog.Search(query, MaxLocalCityCandidates);
        if (regions.Count == 0)
        {
            return [];
        }

        var places = new List<LocationPlace>(regions.Count);
        foreach (MainlandRegion region in regions)
        {
            if (region.ToPlace() is { } place)
            {
                places.Add(place);
            }
        }

        return places;
    }

    /// <summary>防抖到期后查询其他地区接口，结果按请求序号与取消令牌双重校验。</summary>
    private async Task SearchOtherRegionsAsync()
    {
        if (_detached || _session.Composition is not { } composition)
        {
            return;
        }

        string query = CityBox.Text.Trim();
        if (query.Length == 0)
        {
            return;
        }

        CancelCitySearch();

        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_session.Token);
        _citySearchCancellation = cancellation;
        int sequence = ++_citySearchSequence;

        try
        {
            IReadOnlyList<LocationPlace> places = await composition.LocationSearch
                .SearchAsync(query, MaxRemoteCityCandidates, cancellation.Token);

            if (_detached || cancellation.IsCancellationRequested || sequence != _citySearchSequence)
            {
                return;
            }

            ShowCityCandidates(places);
        }
        catch (OperationCanceledException)
        {
            // 输入已变化或窗口关闭：丢弃本次结果。
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!_detached && sequence == _citySearchSequence)
            {
                ShowHint("其他地区检索失败，请检查网络后重试");
            }
        }
        finally
        {
            if (ReferenceEquals(_citySearchCancellation, cancellation))
            {
                _citySearchCancellation = null;
            }

            cancellation.Dispose();
        }
    }

    /// <summary>更新检索框候选并保留用户当前输入。</summary>
    /// <param name="places">候选位置；空集合表示没有匹配结果。</param>
    private void ShowCityCandidates(IReadOnlyList<LocationPlace> places)
    {
        if (_detached)
        {
            return;
        }

        string text = CityBox.Text;

        // 换候选会重置选中项并可能清空可编辑文本，回填过程不得再触发检索。
        _suppressCityTextChange = true;
        try
        {
            CityBox.ItemsSource = places.Count == 0 ? null : places;
            CityBox.Text = text;
            CityBox.IsDropDownOpen = places.Count > 0;
        }
        finally
        {
            _suppressCityTextChange = false;
        }

        ManualCityHintText.Text = places.Count == 0 ? CitySearchEmptyHint : CitySearchHint;
    }

    /// <summary>清空检索框候选，恢复默认说明行（输入被清空时使用）。</summary>
    private void ClearCityCandidates()
    {
        if (_detached)
        {
            return;
        }

        // 输入已被清空，之后重新输入同名地区属于新的检索意图。
        _cityTextFromFill = string.Empty;

        _suppressCityTextChange = true;
        try
        {
            CityBox.ItemsSource = null;
            CityBox.IsDropDownOpen = false;
        }
        finally
        {
            _suppressCityTextChange = false;
        }

        ManualCityHintText.Text = CitySearchHint;
    }

    /// <summary>回填检索框文本，不触发输入处理。</summary>
    /// <param name="text">要回填的文本。</param>
    private void SetCityText(string text)
    {
        _cityTextFromFill = text;
        _suppressCityTextChange = true;
        try
        {
            CityBox.Text = text;
        }
        finally
        {
            _suppressCityTextChange = false;
        }
    }

    /// <summary>作废在途检索；令牌由检索方法自身释放。</summary>
    private void CancelCitySearch()
    {
        CancellationTokenSource? cancellation = _citySearchCancellation;
        _citySearchCancellation = null;

        if (cancellation is null)
        {
            return;
        }

        try
        {
            cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 检索已结束并释放令牌，无需再次取消。
        }
    }

    /// <summary>按需探测一次：天气关闭、已有可用的自动定位结果或非自动定位时均不触发。</summary>
    private void EnsureAutoLocationProbe()
    {
        if (_autoLocation is not { } autoLocation || _detached)
        {
            return;
        }

        // 天气关闭时保持网络静默（ADR-0007）：设置页同样不发起定位请求。
        if (!_session.Settings.Island.WeatherCapsuleEnabled
            || _session.Settings.Island.Weather.LocationMode != WeatherLocationMode.Auto)
        {
            return;
        }

        // 没有城市、结果过期或城市来自手动选择时都需要探测一次。
        if (!NeedsAutoLocationProbe())
        {
            return;
        }

        // 已有探测在途时直接复用，不重复发起。
        if (autoLocation.State == LocationProbeState.Locating)
        {
            return;
        }

        _ = ProbeAutoLocationAsync(autoLocation);

        // 探测会在首个 await 前切到「正在定位」，这里立即刷新文案，避免界面短暂显示「等待定位」。
        UpdateAutoCityStatus();
    }

    /// <summary>判断当前是否缺少可用的自动定位结果。</summary>
    /// <returns>没有城市、城市已过期，或城市由手动选择确定时为 <see langword="true"/>。</returns>
    private bool NeedsAutoLocationProbe()
        => _currentPlace is null
            || _currentPlace.Current is null
            || _currentPlace.IsStale
            || _currentPlace.Origin != PlaceOrigin.Auto;

    /// <summary>执行一次自动定位探测；结果由状态事件驱动界面更新。</summary>
    /// <param name="autoLocation">共享的自动定位服务。</param>
    private async Task ProbeAutoLocationAsync(IAutoLocationService autoLocation)
    {
        try
        {
            LocationPlace? place = await autoLocation.EnsureLocatedAsync(force: false, _session.Token);

            _session.Composition?.Diagnostics.Write(
                DateTimeOffset.Now,
                place is null ? LogLevel.Warning : LogLevel.Information,
                "location/probe",
                place is null
                    ? "设置页触发探测失败"
                    : string.Concat("设置页触发探测完成：", place.FullName, "（", place.LocationKey, "）"));
        }
        catch (OperationCanceledException)
        {
            // 窗口关闭时的正常取消。
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 失败状态由定位服务通知界面，这里只记录原因。
            _session.Composition?.Diagnostics.Write(DateTimeOffset.Now, LogLevel.Warning, "location/probe", ex);
        }
    }

    /// <summary>凭据变化后作废天气节拍并立即刷新一次，让新的 API Key 生效。</summary>
    private async Task RefreshWeatherAfterCredentialChangeAsync()
    {
        if (_detached || _session.Coordinator is not { } coordinator)
        {
            return;
        }

        try
        {
            await coordinator.RefreshWeatherAfterCredentialChangeAsync(_session.Token);
        }
        catch (OperationCanceledException)
        {
            // 窗口关闭时的正常取消。
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ShowHint("刷新天气数据失败，请稍后重试");
        }
        finally
        {
            if (!_detached)
            {
                UpdateCacheStatus();
            }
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

        if (_detached)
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

        string? error = _session.SaveAndApply();
        if (!string.IsNullOrEmpty(error))
        {
            ShowHint(error);
        }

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
        EnsureAutoLocationProbe();
    }

    private void OnOpenMeteoAttributionClick(object sender, RoutedEventArgs e)
        => _ = SettingsSession.TryOpenUrl("https://open-meteo.com/");

    private void OnLicenseAttributionClick(object sender, RoutedEventArgs e)
        => _ = SettingsSession.TryOpenUrl("https://creativecommons.org/licenses/by/4.0/");

    /// <summary>在设置窗口顶部浮层展示一条非模态反馈。</summary>
    /// <param name="text">提示文本；浮层文案按规范不加句末句号。</param>
    private void ShowHint(string? text)
    {
        if (_detached || string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        if (Window.GetWindow(this) is SettingsWindow window)
        {
            window.ShowHint(text.TrimEnd('。'));
        }
    }

    private static bool TryReadTag(object sender, out string tag)
    {
        tag = sender is FrameworkElement { Tag: string value } ? value : string.Empty;
        return tag.Length > 0;
    }
}
