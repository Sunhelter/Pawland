using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Pawland.App.Capsules;
using Pawland.App.Shell;
using Pawland.Core.Security;
using Pawland.Core.Settings;
using Pawland.Core.Weather;
using Pawland.Native.Browser;
using Pawland.Native.Windowing;

namespace Pawland.App;

/// <summary>
/// 设置窗口：Windows 11 原生 Mica 材质 + Fluent 2 排版（ADR-0006），
/// 承载天气与 AI 额度两个胶囊的全部配置（ADR-0007）。
/// </summary>
/// <remarks>
/// <para>除 API Key 外，所有修改即时落盘并通过 <see cref="SettingsChanged"/> 通知组合根立即生效；
/// 这样用户不必记住点保存，也不会出现「界面改了但胶囊没变」的状态。</para>
/// <para>和风 Key 与 OpenCode Go Key 只写 <see cref="ISecretStore"/>（DPAPI 加密），
/// 界面只回显「已保存 / 未设置」，密码框内容在关闭窗口时清空，任何情况下都不落 <c>settings.json</c>。</para>
/// <para>本次会话没有装配组合根时（例如设计器或测试宿主），凭据与城市搜索相关控件只读展示，
/// 其余配置仍可正常编辑。</para>
/// </remarks>
internal sealed partial class SettingsWindow : Window
{
    /// <summary>天气刷新间隔的预设档位（分钟）。</summary>
    private static readonly int[] WeatherIntervalPresets = [15, 30, 60, 120];

    /// <summary>额度刷新间隔的预设档位（分钟）。</summary>
    private static readonly int[] QuotaIntervalPresets = [1, 5, 10, 30];

    private readonly PawlandSettings _settings;
    private readonly ISettingsStore? _store;
    private readonly ISecretStore? _secrets;
    private readonly OpenMeteoGeocodingService? _geocoding;
    private readonly NativeChromiumEndpointResolver? _resolver;

    /// <summary>初始化控件期间为 <see langword="true"/>，用于压制选择变化引发的自动保存。</summary>
    private bool _loading;

    /// <param name="settings">当前生效的配置实例，就地修改后落盘。</param>
    /// <param name="store">配置存储，为 <see langword="null"/> 表示本次会话不持久化。</param>
    /// <param name="settingsFilePath">配置文件路径，用于告诉用户配置存在哪里。</param>
    /// <param name="composition">组合根，提供凭据存储、城市搜索与浏览器探测。</param>
    internal SettingsWindow(
        PawlandSettings? settings,
        ISettingsStore? store,
        string? settingsFilePath,
        CapsuleComposition? composition)
    {
        InitializeComponent();

        _settings = settings ?? PawlandSettings.CreateDefault();
        _store = store;
        _secrets = composition?.Secrets;
        _geocoding = composition?.Geocoding;
        _resolver = composition?.EndpointResolver;

        _loading = true;
        LoadFromSettings();
        _loading = false;

        VersionText.Text = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.1";

        ConfigPathText.Text = string.IsNullOrEmpty(settingsFilePath)
            ? "本次会话未启用配置存储。"
            : settingsFilePath;

        UpdateSecretStates();
    }

    /// <summary>任一配置被修改并落盘后触发，携带本次改动影响的胶囊范围。</summary>
    public event EventHandler<CapsuleRefreshScope>? SettingsChanged;

    /// <summary>同步「小猫」一行的状态文案，托盘切换可见性后由组合根调用。</summary>
    /// <param name="visible">小猫当前是否显示。</param>
    public void UpdatePetState(bool visible) => PetStateText.Text = visible ? "显示中" : "已隐藏";

    /// <inheritdoc />
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        WindowMaterial.ApplyBackdrop(this, SystemBackdropType.MainWindow);
    }

    /// <inheritdoc />
    protected override void OnClosed(EventArgs e)
    {
        // 失焦才落盘的输入项（Host、自定义目录）可能在焦点还在框内时就关窗，这里补一次。
        _settings.Island.Weather.QWeatherHost = QWeatherHostBox.Text.Trim();
        _settings.Island.AiQuota.UserDataDirectory = UserDataDirectoryBox.Text.Trim();

        // 临时密码输入不留在内存里：未点「保存」的内容随窗口关闭一起丢弃。
        QWeatherKeyBox.Clear();
        OpenCodeKeyBox.Clear();

        Commit(CapsuleRefreshScope.None);

        base.OnClosed(e);
    }

    /// <summary>把配置填进控件；期间 <see cref="_loading"/> 为真，不会触发保存。</summary>
    private void LoadFromSettings()
    {
        IslandSettings island = _settings.Island;
        WeatherSettings weather = island.Weather;
        AiQuotaSettings quota = island.AiQuota;

        WeatherEnabledCheck.IsChecked = island.WeatherCapsuleEnabled;
        WeatherProviderCombo.SelectedIndex = (int)weather.Provider;
        LocationModeCombo.SelectedIndex = (int)weather.LocationMode;
        QWeatherHostBox.Text = weather.QWeatherHost;
        CitySearchBox.Text = weather.CityName;

        WeatherIntervalCombo.ItemsSource = BuildIntervals(WeatherIntervalPresets, weather.RefreshIntervalMinutes);
        WeatherIntervalCombo.SelectedItem = weather.RefreshIntervalMinutes;

        AiQuotaEnabledCheck.IsChecked = island.AiQuotaCapsuleEnabled;
        BrowserCombo.SelectedIndex = (int)quota.Browser;
        UserDataDirectoryBox.Text = quota.UserDataDirectory;

        QuotaIntervalCombo.ItemsSource = BuildIntervals(QuotaIntervalPresets, quota.RefreshIntervalMinutes);
        QuotaIntervalCombo.SelectedItem = quota.RefreshIntervalMinutes;

        GeminiWebCheck.IsChecked = quota.GeminiWebEnabled;
        WorkBuddyCheck.IsChecked = quota.WorkBuddyEnabled;
        OpenCodeGoCheck.IsChecked = quota.OpenCodeGoEnabled;
        AntigravityCheck.IsChecked = quota.AntigravityWebEnabled;

        UpdateLocationRows();
        UpdateProviderRows();
        UpdateBrowserRows();
        UpdateQWeatherHostHint();
        UpdateCityHint();
    }

    /// <summary>把当前值并入预设档位，避免用户手改过的间隔在界面上选不中。</summary>
    /// <param name="presets">预设档位。</param>
    /// <param name="current">当前生效值。</param>
    private static int[] BuildIntervals(int[] presets, int current)
        => presets.Contains(current) ? presets : [.. presets.Append(current).Order()];

    // ---------- 天气胶囊 ----------

    private void OnWeatherEnabledChanged(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        _settings.Island.WeatherCapsuleEnabled = WeatherEnabledCheck.IsChecked == true;
        Commit(CapsuleRefreshScope.Weather);
    }

    private void OnWeatherProviderChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        _settings.Island.Weather.Provider = (WeatherProviderKind)Math.Max(WeatherProviderCombo.SelectedIndex, 0);
        UpdateProviderRows();
        UpdateQWeatherHostHint();
        Commit(CapsuleRefreshScope.Weather);
    }

    private void OnLocationModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        _settings.Island.Weather.LocationMode = (WeatherLocationMode)Math.Max(LocationModeCombo.SelectedIndex, 0);
        UpdateLocationRows();
        Commit(CapsuleRefreshScope.Weather);
    }

    private void OnWeatherIntervalChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || WeatherIntervalCombo.SelectedItem is not int minutes)
        {
            return;
        }

        _settings.Island.Weather.RefreshIntervalMinutes = Math.Clamp(
            minutes,
            WeatherSettings.MinRefreshIntervalMinutes,
            WeatherSettings.MaxRefreshIntervalMinutes);

        Commit(CapsuleRefreshScope.Weather);
    }

    /// <summary>Host 输入时只做即时校验，落盘放在失焦时，避免每敲一个字符写一次配置。</summary>
    private void OnQWeatherHostChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        _settings.Island.Weather.QWeatherHost = QWeatherHostBox.Text.Trim();
        UpdateQWeatherHostHint();
    }

    private void OnQWeatherHostCommit(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        _settings.Island.Weather.QWeatherHost = QWeatherHostBox.Text.Trim();
        UpdateQWeatherHostHint();
        Commit(CapsuleRefreshScope.Weather);
    }

    /// <summary>城市搜索：调用 Open-Meteo 地理编码，结果列表选中后写入坐标与时区。</summary>
    private async void OnSearchCity(object sender, RoutedEventArgs e)
    {
        string query = CitySearchBox.Text.Trim();

        if (query.Length == 0)
        {
            CitySearchHint.Text = "请输入城市名。";
            return;
        }

        if (_geocoding is null)
        {
            CitySearchHint.Text = "本次会话未启用城市搜索。";
            return;
        }

        CitySearchHint.Text = "正在搜索…";

        try
        {
            IReadOnlyList<WeatherLocation> results = await _geocoding.SearchAsync(query);
            CityResultsList.ItemsSource = results;
            CitySearchHint.Text = results.Count == 0
                ? "没有找到匹配的城市，换个写法再试。"
                : $"找到 {results.Count} 个候选，请选择一个。";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            CitySearchHint.Text = "城市搜索失败，请检查网络后重试。";
        }
    }

    private void OnCitySelected(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || CityResultsList.SelectedItem is not WeatherLocation location)
        {
            return;
        }

        WeatherSettings weather = _settings.Island.Weather;
        weather.LocationMode = WeatherLocationMode.Manual;
        weather.CityName = location.Name;
        weather.Latitude = location.Latitude;
        weather.Longitude = location.Longitude;
        weather.TimeZone = location.TimeZone;

        // 同步下拉框但不重复走一次选择回调，保存统一放到最后做一次。
        _loading = true;
        LocationModeCombo.SelectedIndex = (int)WeatherLocationMode.Manual;
        _loading = false;

        UpdateLocationRows();
        CitySearchHint.Text = $"已选择：{location.Name}";
        Commit(CapsuleRefreshScope.Weather);
    }

    private void OnSaveQWeatherKey(object sender, RoutedEventArgs e)
    {
        string key = QWeatherKeyBox.Password.Trim();

        if (key.Length == 0)
        {
            QWeatherKeyState.Text = "请先输入 API Key。";
            return;
        }

        if (!TryWriteSecret(SecretSlots.QWeatherKey, key))
        {
            QWeatherKeyState.Text = "凭据保存失败，请稍后重试。";
            return;
        }

        QWeatherKeyBox.Clear();
        UpdateSecretStates();
        Commit(CapsuleRefreshScope.Weather);
    }

    private void OnClearQWeatherKey(object sender, RoutedEventArgs e)
    {
        TryDeleteSecret(SecretSlots.QWeatherKey);
        UpdateSecretStates();
        Commit(CapsuleRefreshScope.Weather);
    }

    // ---------- AI 额度胶囊 ----------

    private void OnAiQuotaEnabledChanged(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        _settings.Island.AiQuotaCapsuleEnabled = AiQuotaEnabledCheck.IsChecked == true;
        Commit(CapsuleRefreshScope.AiQuota);
    }

    private void OnBrowserChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        _settings.Island.AiQuota.Browser = (ChromiumBrowserKind)Math.Max(BrowserCombo.SelectedIndex, 0);
        UpdateBrowserRows();
        Commit(CapsuleRefreshScope.AiQuota);
    }

    private void OnUserDataDirectoryCommit(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        _settings.Island.AiQuota.UserDataDirectory = UserDataDirectoryBox.Text.Trim();
        Commit(CapsuleRefreshScope.AiQuota);
    }

    private void OnQuotaIntervalChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || QuotaIntervalCombo.SelectedItem is not int minutes)
        {
            return;
        }

        _settings.Island.AiQuota.RefreshIntervalMinutes = Math.Clamp(
            minutes,
            AiQuotaSettings.MinRefreshIntervalMinutes,
            AiQuotaSettings.MaxRefreshIntervalMinutes);

        Commit(CapsuleRefreshScope.AiQuota);
    }

    private void OnSourceToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        AiQuotaSettings quota = _settings.Island.AiQuota;
        quota.GeminiWebEnabled = GeminiWebCheck.IsChecked == true;
        quota.WorkBuddyEnabled = WorkBuddyCheck.IsChecked == true;
        quota.OpenCodeGoEnabled = OpenCodeGoCheck.IsChecked == true;
        quota.AntigravityWebEnabled = AntigravityCheck.IsChecked == true;

        Commit(CapsuleRefreshScope.AiQuota);
    }

    /// <summary>测试连接：只读探测端口文件，并把中文引导直接显示在按钮右侧。</summary>
    private void OnTestBrowserConnection(object sender, RoutedEventArgs e)
    {
        if (_resolver is null)
        {
            BrowserStatusText.Text = "本次会话未启用浏览器探测。";
            return;
        }

        ChromiumDiscoveryResult? result = _resolver.Probe();

        if (result is null)
        {
            BrowserStatusText.Text = "探测时出错，请确认浏览器仍在运行后重试。";
            return;
        }

        BrowserStatusText.Text = result.IsFound ? result.Message : string.Concat(result.Message, BuildBrowserHint());
    }

    private void OnSaveOpenCodeKey(object sender, RoutedEventArgs e)
    {
        string key = OpenCodeKeyBox.Password.Trim();

        if (key.Length == 0)
        {
            OpenCodeKeyState.Text = "请先输入 API Key。";
            return;
        }

        if (!TryWriteSecret(SecretSlots.OpenCodeGoApiKey, key))
        {
            OpenCodeKeyState.Text = "凭据保存失败，请稍后重试。";
            return;
        }

        OpenCodeKeyBox.Clear();
        UpdateSecretStates();
        Commit(CapsuleRefreshScope.AiQuota);
    }

    private void OnClearOpenCodeKey(object sender, RoutedEventArgs e)
    {
        TryDeleteSecret(SecretSlots.OpenCodeGoApiKey);
        UpdateSecretStates();
        Commit(CapsuleRefreshScope.AiQuota);
    }

    private void OnClearGeminiSession(object sender, RoutedEventArgs e)
    {
        TryDeleteSecret(SecretSlots.GeminiSession);
        UpdateSecretStates();
        Commit(CapsuleRefreshScope.AiQuota);
    }

    private void OnClearWorkBuddySession(object sender, RoutedEventArgs e)
    {
        TryDeleteSecret(SecretSlots.WorkBuddySession);
        UpdateSecretStates();
        Commit(CapsuleRefreshScope.AiQuota);
    }

    // ---------- 状态同步 ----------

    private void UpdateLocationRows()
        => ManualCityPanel.Visibility = _settings.Island.Weather.LocationMode == WeatherLocationMode.Manual
            ? Visibility.Visible
            : Visibility.Collapsed;

    private void UpdateProviderRows()
    {
        Visibility visibility = _settings.Island.Weather.Provider == WeatherProviderKind.QWeather
            ? Visibility.Visible
            : Visibility.Collapsed;

        QWeatherHostRow.Visibility = visibility;
        QWeatherKeyRow.Visibility = visibility;
    }

    private void UpdateBrowserRows()
        => CustomDirectoryPanel.Visibility = _settings.Island.AiQuota.Browser == ChromiumBrowserKind.Custom
            ? Visibility.Visible
            : Visibility.Collapsed;

    private void UpdateQWeatherHostHint()
    {
        string raw = QWeatherHostBox.Text.Trim();

        if (raw.Length == 0)
        {
            QWeatherHostHint.Text = "填写和风控制台分配的专属 Host，形如 abcd.qweatherapi.com。未填写时会退回 Open-Meteo。";
            return;
        }

        QWeatherHostHint.Text = QWeatherHostValidator.TryNormalize(raw, out string host)
            ? $"已识别 Host：{host}"
            : "Host 必须是官方 *.qweatherapi.com 域名，可带 https:// 前缀，不能包含路径、端口或查询参数。";
    }

    private void UpdateCityHint()
    {
        WeatherSettings weather = _settings.Island.Weather;

        CitySearchHint.Text = weather.CityName.Length > 0
            ? $"当前城市：{weather.CityName}"
            : "搜索城市后从结果中选择，坐标与时区会一并保存。";
    }

    /// <summary>刷新「已保存 / 未设置」状态；只读凭据存储，不回显任何明文。</summary>
    private void UpdateSecretStates()
    {
        QWeatherKeyState.Text = HasSecret(SecretSlots.QWeatherKey)
            ? "已保存（DPAPI 加密）。输入新 Key 可覆盖。"
            : "未设置。Key 只会写入 DPAPI 加密凭据，不写入配置文件。";

        OpenCodeKeyState.Text = HasSecret(SecretSlots.OpenCodeGoApiKey)
            ? "已保存（DPAPI 加密）。输入新 Key 可覆盖。"
            : "未设置。Key 只会写入 DPAPI 加密凭据，不写入配置文件。";

        GeminiSessionState.Text = HasSecret(SecretSlots.GeminiSession) ? "已保存会话" : "未保存会话";
        WorkBuddySessionState.Text = HasSecret(SecretSlots.WorkBuddySession) ? "已保存会话" : "未保存会话";
    }

    private bool HasSecret(string slot)
    {
        if (_secrets is null)
        {
            return false;
        }

        try
        {
            return _secrets.ReadString(slot) is { Length: > 0 };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    private bool TryWriteSecret(string slot, string value)
    {
        if (_secrets is null)
        {
            return false;
        }

        try
        {
            _secrets.WriteString(slot, value);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or ArgumentException)
        {
            Debug.WriteLine($"写入凭据失败：{ex.Message}");
            return false;
        }
    }

    private void TryDeleteSecret(string slot)
    {
        if (_secrets is null)
        {
            return;
        }

        try
        {
            _secrets.Delete(slot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or ArgumentException)
        {
            Debug.WriteLine($"删除凭据失败：{ex.Message}");
        }
    }

    /// <summary>按所选浏览器给出开启远程调试的具体页面，避免用户去搜。</summary>
    private string BuildBrowserHint() => _settings.Island.AiQuota.Browser switch
    {
        ChromiumBrowserKind.Chrome => " 请在 Chrome 地址栏打开 chrome://inspect/#remote-debugging 开启远程调试，并保持浏览器运行。",
        ChromiumBrowserKind.Custom => " 请确认自定义目录下存在 DevToolsActivePort 文件，且浏览器仍在运行。",
        _ => " 请在 Edge 地址栏打开 edge://inspect/#remote-debugging 开启远程调试，并保持浏览器运行。",
    };

    /// <summary>落盘并通知组合根立即生效。写盘失败只提示，内存配置仍会应用。</summary>
    /// <param name="scope">本次改动影响的胶囊范围；只落盘不刷新时传 <see cref="CapsuleRefreshScope.None"/>。</param>
    private void Commit(CapsuleRefreshScope scope)
    {
        if (_loading)
        {
            return;
        }

        try
        {
            _store?.Save(_settings);
            SaveStateText.Text = "已保存并立即生效。";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SaveStateText.Text = $"保存失败：{ex.Message}";
        }

        SettingsChanged?.Invoke(this, scope);
    }
}
