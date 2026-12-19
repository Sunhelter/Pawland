using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Pawland.App.Diagnostics;
using Pawland.Core.Capsules;
using Pawland.Core.Diagnostics;
using Pawland.Core.Location;
using Pawland.Core.Security;
using Pawland.Core.Settings;
using Pawland.Core.Weather;

namespace Pawland.App.SettingsUi;

/// <summary>
/// 天气服务设置页
/// </summary>
internal sealed partial class WeatherPage : UserControl, ISettingsPage
{
    private const int RefreshCooldownSeconds = 60;
    private const int CitySearchDebounceMilliseconds = 350;

    // 中文关键词常命中同城多个区县，本地目录保留较大候选上限以支持滚动浏览。
    private const int MaxLocalCityCandidates = 60;
    private const int MaxRemoteCityCandidates = 15;

    private const string CitySearchHint = "支持中文、拼音、简拼与六位区划代码";
    private const string CitySearchEmptyHint = "未找到匹配的地区，请尝试其他关键词";

    // 和风天气控制台的专属 Host 与 API Key 获取入口。
    private const string HostConsoleUrl = "https://console.qweather.com/setting";
    private const string KeyConsoleUrl = "https://console.qweather.com/project";

    // 数据来源与许可协议链接。
    private const string QWeatherAttributionUrl = "https://www.qweather.com/";
    private const string OpenMeteoAttributionUrl = "https://open-meteo.com/";
    private const string LicenseAttributionUrl = "https://creativecommons.org/licenses/by/4.0/";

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

        // 统一接收可编辑下拉模板内文本框的输入变更事件。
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
        WeatherCapsuleSwitch.IsChecked = _session.Settings.Island.Weather.Enabled;

        CityBox.ItemsSource = null;
        CityBox.IsDropDownOpen = false;
        SetCityText(weather.HasPlace ? weather.FullName : string.Empty);
        ManualCityHintText.Text = CitySearchHint;

        _loading = wasLoading;
        UpdateDependentState();
    }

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
        // 停表并作废在途检索，防止晚到的响应写回已销毁界面。
        ResetPendingCitySearch();
        _citySearchTimer.Tick -= OnCitySearchTick;

        _session.RefreshStateChanged -= OnRefreshStateChanged;
        _session.Updated -= OnSessionUpdated;

        if (_autoLocation is not null)
        {
            _autoLocation.StateChanged -= OnAutoLocationStateChanged;
        }

        IsVisibleChanged -= OnPageVisibilityChanged;

        QWeatherKeyBox.Clear();
        CityBox.ItemsSource = null;
    }

    private void OnProviderChecked(object sender, RoutedEventArgs e)
    {
        if (_loading || !SettingsWindow.TryParseTag(sender, out WeatherProviderKind provider))
        {
            return;
        }

        _session.Settings.Island.Weather.Provider = provider;
        UpdateDependentState();
        Apply();
    }

    private void OnLocationModeChecked(object sender, RoutedEventArgs e)
    {
        if (_loading || !SettingsWindow.TryParseTag(sender, out WeatherLocationMode mode))
        {
            return;
        }

        WeatherSettings weather = _session.Settings.Island.Weather;
        _manualSelected = mode == WeatherLocationMode.Manual;

        if (mode == WeatherLocationMode.Auto)
        {
            weather.LocationMode = WeatherLocationMode.Auto;
            UpdateDependentState();
            EnsureAutoLocationProbe();
            Apply();
            return;
        }

        // 手动模式下先展开检索行，未选定城市前不覆盖原定位模式。
        UpdateDependentState();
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

        // 校验通过时写入标准化后的裸域名，去除协议前缀与大小写差异。
        bool isValid = QWeatherProvider.TryDescribeHost(HostBox.Text, out string host, out _);
        string normalized = isValid ? host : HostBox.Text.Trim();

        if (!string.Equals(_session.Settings.Island.Weather.QWeatherHost, normalized, StringComparison.Ordinal))
        {
            UiInteractionLogger.LogInput("WeatherPage", "HostBox", isValid ? "valid=true" : "valid=false");
        }

        _session.Settings.Island.Weather.QWeatherHost = normalized;
        Apply();
    }

    private void OnIntervalChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || IntervalBox.SelectedItem is not ComboBoxItem { Tag: int minutes })
        {
            return;
        }

        _session.Settings.Island.Weather.RefreshIntervalMinutes = minutes;
        UiInteractionLogger.LogInput(
            "WeatherPage",
            "IntervalBox",
            string.Create(CultureInfo.InvariantCulture, $"minutes={minutes} index={IntervalBox.SelectedIndex}"));
        ScheduleApply();
    }

    private void OnSaveKeyClick(object sender, RoutedEventArgs e)
    {
        MutateApiKey(
            secrets =>
            {
                string key = QWeatherKeyBox.Password.Trim();
                if (key.Length == 0)
                {
                    ShowHint("请先输入 API Key");
                    return false;
                }

                secrets.WriteString(SecretSlots.QWeatherKey, key);
                return true;
            },
            actionLabel: "保存",
            failPrefix: "保存失败",
            successHint: "已保存 API Key，正在刷新天气数据");
    }

    private void OnClearKeyClick(object sender, RoutedEventArgs e)
    {
        MutateApiKey(
            secrets =>
            {
                secrets.Delete(SecretSlots.QWeatherKey);
                return true;
            },
            actionLabel: "清除",
            failPrefix: "清除失败",
            successHint: "已清除 API Key，正在刷新天气数据");
    }

    private void MutateApiKey(
        Func<ISecretStore, bool> mutate,
        string actionLabel,
        string failPrefix,
        string successHint)
    {
        if (_session.Composition is not { } composition)
        {
            ShowHint($"当前无法访问安全存储，无法{actionLabel} API Key");
            return;
        }

        bool updated;
        try
        {
            updated = mutate(composition.Secrets);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ShowHint($"{failPrefix}：{ex.Message}");
            return;
        }
        finally
        {
            QWeatherKeyBox.Clear();
        }

        if (!updated)
        {
            return;
        }

        UpdateKeyStatus();
        ShowHint(successHint);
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
            // 窗口关闭时的正常取消。
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 失败原因已写入快照，由状态行统一展示。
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
            // 窗口关闭时的正常取消。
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
        if (!_detached && !_refreshing)
        {
            UpdateCacheStatus();
        }
    }

    private void OnSessionUpdated(object? sender, EventArgs e)
    {
        if (!_detached)
        {
            UpdateCacheStatus();
        }
    }

    private void OnAutoLocationStateChanged(object? sender, EventArgs e)
    {
        if (_detached || Dispatcher.HasShutdownStarted)
        {
            return;
        }

        // 定位事件在后台线程触发，需切回界面线程更新控件。
        Dispatcher.BeginInvoke(UpdateAutoCityStatus, DispatcherPriority.Background);
    }

    private void OnPageVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!_detached && IsVisible)
        {
            EnsureAutoLocationProbe();
        }
    }

    private void OnCityTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading || _suppressCityTextChange || _detached || !CityBox.IsLoaded)
        {
            return;
        }

        // 模板首次初始化与程序写回 Text 会触发 UndoAction.Clear，只有用户编辑才进入检索。
        if (e.UndoAction is UndoAction.Clear or UndoAction.None)
        {
            return;
        }

        string query = CityBox.Text.Trim();

        // 点选候选或方向键浏览时，ComboBox 会同步把文本框改成选中项全名，不能当作新检索词重置列表。
        if (CityBox.SelectedItem is LocationPlace selected
            && string.Equals(query, selected.FullName, StringComparison.Ordinal))
        {
            return;
        }

        if (CityBox.SelectedItem is not null)
        {
            UpdateCityBoxPreservingCaret(() => CityBox.SelectedItem = null);
        }

        if (query.Length == 0)
        {
            ResetPendingCitySearch();
            ClearCityCandidates();
            return;
        }

        List<LocationPlace> local = SearchMainlandPlaces(query);
        if (local.Count > 0)
        {
            // 内置目录命中时直接展示结果，不发起远程请求。
            ResetPendingCitySearch();
            ShowCityCandidates(local);
            return;
        }

        _citySearchTimer.Stop();
        _citySearchTimer.Start();
        CityBox.IsDropDownOpen = false;
    }

    private void OnCitySearchTick(object? sender, EventArgs e)
    {
        _citySearchTimer.Stop();
        _ = SearchOtherRegionsAsync();
    }

    private void OnCityPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || _loading || _detached)
        {
            return;
        }

        if (!CityBox.IsDropDownOpen)
        {
            TryCommitSelectedCity();
            e.Handled = true;
            return;
        }

        if (CityBox.SelectedItem is null && CityBox.Items.Count > 0 && CityBox.Items[0] is LocationPlace first)
        {
            CityBox.SelectedItem = first;
        }

        // 关闭下拉即统一触发 OnCityDropDownClosed 完成提交，避免重复落盘。
        CityBox.IsDropDownOpen = false;
        e.Handled = true;
    }

    private void OnCitySelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // 下拉展开浏览期间不提交，待下拉关闭后统一提交最终选中项。
        if (!CityBox.IsDropDownOpen)
        {
            TryCommitSelectedCity();
        }
    }

    private void OnCityDropDownClosed(object? sender, EventArgs e) => TryCommitSelectedCity();

    private void TryCommitSelectedCity()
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

    private void CommitCitySelection(LocationPlace place)
    {
        if (!place.IsValid)
        {
            return;
        }

        int selectedIndex = CityBox.SelectedIndex;

        WeatherSettings weather = _session.Settings.Island.Weather;
        weather.LocationMode = WeatherLocationMode.Manual;

        if (_currentPlace is { } currentPlace)
        {
            currentPlace.ApplyManual(place);
        }
        else
        {
            weather.ApplyPlace(place, PlaceOrigin.Manual, DateTimeOffset.Now);
        }

        UiInteractionLogger.LogInput(
            "WeatherPage",
            "CityBox",
            string.Create(CultureInfo.InvariantCulture, $"mode=manual index={selectedIndex}"));

        _autoLocation?.Reset();
        _manualSelected = true;

        RunWithSuppressedCityChange(() =>
        {
            CityBox.SelectedItem = null;
            CityBox.ItemsSource = null;
            CityBox.IsDropDownOpen = false;
            CityBox.Text = place.FullName;
        });

        ManualCityHintText.Text = CitySearchHint;
        SetLocationModeOption(WeatherLocationMode.Manual);

        // ApplyManual 已完成写盘，此处仅同步界面避免重复落盘。
        if (_currentPlace is not null)
        {
            UpdateDependentState();
        }
        else
        {
            Apply();
        }
    }

    private void UpdateDependentState()
    {
        if (_detached)
        {
            return;
        }

        WeatherSettings weather = _session.Settings.Island.Weather;
        bool qweather = weather.Provider == WeatherProviderKind.QWeather;

        WeatherConfigGroup.Visibility = _session.Settings.Island.Weather.Enabled
            ? Visibility.Visible
            : Visibility.Collapsed;

        QWeatherConfigRows.Visibility = qweather ? Visibility.Visible : Visibility.Collapsed;

        AutoCityRow.Visibility = _manualSelected ? Visibility.Collapsed : Visibility.Visible;
        ManualCityRow.Visibility = _manualSelected ? Visibility.Visible : Visibility.Collapsed;

        bool fallingBack = qweather && IsFallingBack();
        FallbackRow.Visibility = fallingBack ? Visibility.Visible : Visibility.Collapsed;

        // 声明随实际生效的数据源展示：和风天气不可用而回退时仍声明 Open-Meteo。
        bool qweatherActive = qweather && !fallingBack;
        QWeatherAttributionText.Visibility = qweatherActive ? Visibility.Visible : Visibility.Collapsed;
        OpenMeteoAttributionText.Visibility = qweatherActive ? Visibility.Collapsed : Visibility.Visible;

        UpdateHostStatus();
        UpdateKeyStatus();
        UpdateCacheStatus();
        UpdateAutoCityStatus();
    }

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
            ? "当前无法读取安全存储状态"
            : AiQuotaSettingsText.FormatApiKeyState(_session.HasSavedSecret(SecretSlots.QWeatherKey));

    private void UpdateCacheStatus()
    {
        WeatherSnapshot? snapshot = _session.Coordinator?.CurrentWeather;

        if (snapshot is null)
        {
            CacheStatusText.Text = "尚未获取天气数据，请点击「立即刷新」获取";
            return;
        }

        string city = string.IsNullOrWhiteSpace(snapshot.CityName) ? "当前位置" : snapshot.CityName;
        string temperature = CapsuleSummary.FormatTemperature(snapshot.TemperatureCelsius);
        string condition = string.IsNullOrWhiteSpace(snapshot.ConditionText) ? "天气未知" : snapshot.ConditionText;
        string time = snapshot.FetchedAt.ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture);

        string suffix = !string.IsNullOrWhiteSpace(snapshot.ErrorMessage)
            ? string.Concat(" · ", snapshot.ErrorMessage.TrimEnd('。'), "（缓存于 ", time, "）")
            : snapshot.IsExpiredAt(DateTimeOffset.Now)
                ? string.Concat(" · 缓存于 ", time)
                : string.Concat(" · 更新于 ", time);

        CacheStatusText.Text = string.Concat(city, " · ", temperature, " ", condition, suffix);
    }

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

    private void SetLocationModeOption(WeatherLocationMode mode)
    {
        bool wasLoading = _loading;
        _loading = true;
        _manualSelected = mode == WeatherLocationMode.Manual;
        AutoLocationOption.IsChecked = !_manualSelected;
        ManualLocationOption.IsChecked = _manualSelected;
        _loading = wasLoading;
    }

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

            // 按序号与取消令牌双重校验，防止慢响应覆盖最新检索结果。
            if (_detached || cancellation.IsCancellationRequested || sequence != _citySearchSequence)
            {
                return;
            }

            ShowCityCandidates(places);
        }
        catch (OperationCanceledException)
        {
            // 输入变化或窗口关闭时的正常取消。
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

    private void ShowCityCandidates(IReadOnlyList<LocationPlace> places)
    {
        if (_detached)
        {
            return;
        }

        UpdateCityBoxPreservingCaret(() =>
        {
            CityBox.SelectedItem = null;
            CityBox.ItemsSource = places.Count == 0 ? null : places;
            CityBox.IsDropDownOpen = places.Count > 0;
        });

        ManualCityHintText.Text = places.Count == 0 ? CitySearchEmptyHint : CitySearchHint;
    }

    // 展开下拉或清除选中项时，可编辑文本框容易全选或重置文本，统一保留原文与光标位置。
    private void UpdateCityBoxPreservingCaret(Action update)
    {
        string rawText = CityBox.Text;
        TextBox? editor = CityBox.Template?.FindName("PART_EditableTextBox", CityBox) as TextBox;
        int caretIndex = editor?.CaretIndex ?? rawText.Length;

        RunWithSuppressedCityChange(() =>
        {
            update();

            if (!string.Equals(CityBox.Text, rawText, StringComparison.Ordinal))
            {
                CityBox.Text = rawText;
            }

            if (editor is not null)
            {
                if (!string.Equals(editor.Text, rawText, StringComparison.Ordinal))
                {
                    editor.Text = rawText;
                }

                editor.CaretIndex = Math.Clamp(caretIndex, 0, editor.Text.Length);
                editor.SelectionLength = 0;
            }
        });
    }

    private void ClearCityCandidates()
    {
        if (_detached)
        {
            return;
        }

        RunWithSuppressedCityChange(() =>
        {
            CityBox.SelectedItem = null;
            CityBox.ItemsSource = null;
            CityBox.IsDropDownOpen = false;
        });

        ManualCityHintText.Text = CitySearchHint;
    }

    private void SetCityText(string text)
        => RunWithSuppressedCityChange(() =>
        {
            CityBox.SelectedItem = null;
            CityBox.Text = text;
        });

    private void RunWithSuppressedCityChange(Action update)
    {
        _suppressCityTextChange = true;
        try
        {
            update();
        }
        finally
        {
            _suppressCityTextChange = false;
        }
    }

    private void ResetPendingCitySearch()
    {
        _citySearchTimer.Stop();
        _citySearchSequence++;
        CancelCitySearch();
    }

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
            // 检索方法已自行释放令牌。
        }
    }

    private void EnsureAutoLocationProbe()
    {
        if (_autoLocation is not { } autoLocation || _detached)
        {
            return;
        }

        // 天气服务关闭时保持网络静默，不触发自动定位请求。
        if (!_session.Settings.Island.Weather.Enabled
            || _session.Settings.Island.Weather.LocationMode != WeatherLocationMode.Auto)
        {
            return;
        }

        if (!NeedsAutoLocationProbe() || autoLocation.State == LocationProbeState.Locating)
        {
            return;
        }

        _ = ProbeAutoLocationAsync(autoLocation);

        // 探测会在首个 await 前切换为定位中，立即刷新文案以同步显示状态。
        UpdateAutoCityStatus();
    }

    private bool NeedsAutoLocationProbe()
        => _currentPlace is null
            || _currentPlace.Current is null
            || _currentPlace.IsStale
            || _currentPlace.Origin != PlaceOrigin.Auto;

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
            _session.Composition?.Diagnostics.Write(DateTimeOffset.Now, LogLevel.Warning, "location/probe", ex);
        }
    }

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

    private void OnCapsuleEnabledChanged(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        _session.Settings.Island.Weather.Enabled = WeatherCapsuleSwitch.IsChecked == true;
        Apply();
        EnsureAutoLocationProbe();
    }

    private void OnOpenMeteoAttributionClick(object sender, RoutedEventArgs e)
        => OpenExternal(OpenMeteoAttributionUrl);

    private void OnLicenseAttributionClick(object sender, RoutedEventArgs e)
        => OpenExternal(LicenseAttributionUrl);

    private void OnQWeatherAttributionClick(object sender, RoutedEventArgs e)
        => OpenExternal(QWeatherAttributionUrl);

    private void OnOpenHostConsoleClick(object sender, RoutedEventArgs e)
        => OpenExternal(HostConsoleUrl);

    private void OnOpenKeyConsoleClick(object sender, RoutedEventArgs e)
        => OpenExternal(KeyConsoleUrl);

    private void OpenExternal(string url)
    {
        if (!SettingsSession.TryOpenUrl(url))
        {
            ShowHint($"无法自动打开浏览器，请手动访问 {url}");
        }
    }

    private void ShowHint(string? text)
    {
        if (!_detached && !string.IsNullOrWhiteSpace(text))
        {
            SettingsWindow.TryShowHint(this, text);
        }
    }
}
