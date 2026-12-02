using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using Pawland.App.Shell;
using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Settings;
using Pawland.Native.Browser;
using Pawland.Native.Windowing;

namespace Pawland.App;

/// <summary>
/// 设置窗口：Windows 11 原生 Mica 材质 + Fluent 2 排版（ADR-0006）。
/// </summary>
/// <remarks>
/// <para>本期补上「AI 额度采集」的浏览器采集开关与开启指引；毛色、天气城市等其余分组留在 Phase 2C。</para>
/// <para>浏览器采集默认关闭，未开启时本窗口只做端口文件探测（只读文件），不会连接浏览器。</para>
/// <para>Mica 与沉浸深色在 <see cref="OnSourceInitialized"/> 里通过 DWM 应用，
/// 系统不支持时由系统回退为实色背景，这里不写兼容层。</para>
/// </remarks>
public partial class SettingsWindow : Window
{
    private readonly PawlandSettings? _settings;
    private readonly ISettingsStore? _store;
    private readonly Action? _onSettingsApplied;
    private readonly ChromiumBrowserLocator _locator = new();

    private bool _loading = true;

    /// <param name="settings">当前生效的配置，用于展示小猫与托盘行为。</param>
    /// <param name="settingsFilePath">配置文件路径，用于告诉用户配置存在哪里。</param>
    /// <param name="settingsStore">配置存储；为 <see langword="null"/> 时开关只在本会话生效。</param>
    /// <param name="onSettingsApplied">保存后通知宿主重新应用配置的回调。</param>
    public SettingsWindow(
        PawlandSettings? settings = null,
        string? settingsFilePath = null,
        ISettingsStore? settingsStore = null,
        Action? onSettingsApplied = null)
    {
        InitializeComponent();

        _settings = settings;
        _store = settingsStore;
        _onSettingsApplied = onSettingsApplied;

        UpdatePetState(settings?.Pet.Visible ?? true);
        VersionText.Text = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.1";

        ConfigPathText.Text = string.IsNullOrEmpty(settingsFilePath)
            ? "本次会话未启用配置存储。"
            : settingsFilePath;

        bool enabled = settings?.Island.AiQuota.BrowserCollectionEnabled ?? false;
        BrowserCollectionCheck.IsChecked = enabled;
        BrowserDebugPageText.Text = BuildDebugPageText();
        UpdateBrowserCollectionState();
        _loading = false;
    }

    /// <summary>同步「小猫」一行的状态文案，托盘切换可见性后由组合根调用。</summary>
    /// <param name="visible">小猫当前是否显示。</param>
    public void UpdatePetState(bool visible) => PetStateText.Text = visible ? "显示中" : "已隐藏";

    /// <inheritdoc />
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        WindowMaterial.ApplyBackdrop(this, SystemBackdropType.MainWindow);
    }

    private void OnBrowserCollectionChanged(object sender, RoutedEventArgs e)
    {
        if (_loading || _settings is null)
        {
            return;
        }

        _settings.Island.AiQuota.BrowserCollectionEnabled = BrowserCollectionCheck.IsChecked == true;
        SaveSettings();
        UpdateBrowserCollectionState();
        _onSettingsApplied?.Invoke();
    }

    private void OnRedetectClick(object sender, RoutedEventArgs e) => UpdateBrowserCollectionState();

    private void OnCopyDebugPageClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(NormalizeDebugPage(_settings?.Island.AiQuota.Browser ?? ChromiumBrowserKind.Edge));
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            BrowserDetectText.Text = "复制失败，请手动选中上面的地址复制。";
        }
    }

    private void OnOpenUsagePagesClick(object sender, RoutedEventArgs e)
    {
        if (_settings is null)
        {
            return;
        }

        AiQuotaSettings quota = _settings.Island.AiQuota;
        var pages = new List<string>(4);

        if (quota.GeminiWebEnabled)
        {
            pages.Add(GeminiWebQuotaProvider.UsagePageUrl);
        }

        if (quota.WorkBuddyEnabled)
        {
            pages.Add(WorkBuddyQuotaProvider.UsagePageUrl);
        }

        if (quota.AntigravityWebEnabled)
        {
            pages.Add(AntigravityWebQuotaProvider.RemotePageUrl);
        }

        if (quota.DeepSeekWebEnabled)
        {
            pages.Add(DeepSeekWebQuotaProvider.UsagePageUrl);
        }

        if (pages.Count == 0)
        {
            BrowserDetectText.Text = "没有启用任何需要浏览器的额度来源。";
            return;
        }

        int opened = 0;
        foreach (string page in pages)
        {
            if (TryOpenInBrowser(page))
            {
                opened++;
            }
        }

        BrowserDetectText.Text = opened == pages.Count
            ? $"已在默认浏览器打开 {opened} 个采集页面，登录后回到 Pawland 刷新即可。"
            : $"已打开 {opened} / {pages.Count} 个页面，其余请在浏览器中手动打开。";
    }

    /// <summary>刷新开关说明与只读探测结果。</summary>
    private void UpdateBrowserCollectionState()
    {
        bool enabled = BrowserCollectionCheck.IsChecked == true;
        OpenUsagePagesButton.IsEnabled = enabled;

        if (_settings is null)
        {
            BrowserDetectText.Text = "本次会话未加载配置，无法检测浏览器状态。";
            return;
        }

        if (!enabled)
        {
            BrowserDetectText.Text = "浏览器采集已关闭：不会连接浏览器，也不会读取任何标签页。";
            return;
        }

        ChromiumDiscoveryResult result = _locator.Locate(
            _settings.Island.AiQuota.Browser,
            _settings.Island.AiQuota.UserDataDirectory);

        BrowserDetectText.Text = result.IsFound
            ? string.Concat(result.Message, " 保持额度页面打开即可采集。")
            : result.Message;
    }

    private string BuildDebugPageText() =>
        $"调试页：{NormalizeDebugPage(_settings?.Island.AiQuota.Browser ?? ChromiumBrowserKind.Edge)}";

    /// <summary>按所选浏览器给出远程调试页地址。</summary>
    /// <param name="browser">浏览器类型。</param>
    private static string NormalizeDebugPage(ChromiumBrowserKind browser) => browser switch
    {
        ChromiumBrowserKind.Chrome => "chrome://inspect/#remote-debugging",
        ChromiumBrowserKind.Custom => "chrome://inspect/#remote-debugging（自定义 Chromium）",
        _ => "edge://inspect/#remote-debugging",
    };

    /// <summary>用默认浏览器打开一个 https 页面；失败只返回 <see langword="false"/>，不抛异常。</summary>
    /// <param name="url">目标页面。</param>
    private static bool TryOpenInBrowser(string url)
    {
        try
        {
            using Process? process = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            return process is not null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    private void SaveSettings()
    {
        if (_store is null || _settings is null)
        {
            return;
        }

        try
        {
            _store.Save(_settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            BrowserDetectText.Text = $"保存配置失败：{ex.Message}";
        }
    }
}
