using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;
using Pawland.Core.Settings;
using Pawland.Native.Browser;

namespace Pawland.App.SettingsUi;

/// <summary>
/// 设置窗口的第五个分组：模型用量（ADR-0006、ADR-0007）。
/// </summary>
/// <remarks>
/// <para>顶部是浏览器远程调试的总开关、首选浏览器与只读端口检测；下面是五个来源的独立卡片。
/// 端口检测直接复用宿主的 <see cref="CapsuleComposition.BrowserLocator"/>，不另建定位器。</para>
/// <para>卡片各自处理单源刷新与断开会话，本页只负责总开关与浏览器选择的持久化，
/// 以及导航到本页时整体重绘。</para>
/// </remarks>
internal sealed partial class AiQuotaPage : UserControl, ISettingsPage
{
    private static readonly (AiQuotaProviderKind Kind, string Title)[] Sources =
    [
        (AiQuotaProviderKind.GeminiWeb, "Gemini Web"),
        (AiQuotaProviderKind.OpenCodeGo, "OpenCode Go"),
        (AiQuotaProviderKind.AntigravityWeb, "Antigravity Web"),
        (AiQuotaProviderKind.WorkBuddy, "WorkBuddy"),
        (AiQuotaProviderKind.DeepSeekWeb, "DeepSeek Web"),
    ];

    private readonly SettingsSession _session;
    private readonly List<ProviderCard> _cards = [];

    private bool _loading = true;

    /// <param name="session">设置会话，提供浏览器定位器、凭据与单源刷新入口。</param>
    public AiQuotaPage(SettingsSession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        InitializeComponent();

        _session = session;

        foreach ((AiQuotaProviderKind kind, string title) in Sources)
        {
            var card = new ProviderCard(kind, title, session);
            _cards.Add(card);
            ProviderPanel.Children.Add(card);
        }

        _session.Updated += OnSessionUpdated;
        _session.RefreshStateChanged += OnSessionRefreshStateChanged;

        Refresh();
        _loading = false;
    }

    /// <inheritdoc />
    public void Refresh()
    {
        bool wasLoading = _loading;
        _loading = true;

        AiQuotaSettings quota = _session.Settings.Island.AiQuota;

        BrowserCollectionCheck.IsChecked = quota.BrowserCollectionEnabled;
        AiQuotaCapsuleSwitch.IsChecked = _session.Settings.Island.AiQuotaCapsuleEnabled;
        SelectBrowserKind(quota.Browser);
        UserDataDirectoryBox.Text = quota.UserDataDirectory;
        UserDataDirectoryBox.Visibility = quota.Browser == ChromiumBrowserKind.Custom
            ? Visibility.Visible
            : Visibility.Collapsed;

        BrowserDebugPageText.Text = BuildDebugPageText(quota.Browser);

        _loading = wasLoading;

        UpdateBrowserState();

        foreach (ProviderCard card in _cards)
        {
            card.Refresh();
        }
    }

    /// <inheritdoc />
    public void Detach()
    {
        _session.Updated -= OnSessionUpdated;
        _session.RefreshStateChanged -= OnSessionRefreshStateChanged;

        foreach (ProviderCard card in _cards)
        {
            card.Detach();
        }
    }

    /// <summary>收起态额度槽位的总开关：关闭后不再轮播，也不再调度后台轮询。</summary>
    private void OnCapsuleEnabledChanged(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        _session.Settings.Island.AiQuotaCapsuleEnabled = AiQuotaCapsuleSwitch.IsChecked == true;
        BrowserStatusText.Text = _session.SaveAndApply() ?? BrowserStatusText.Text;
    }

    private void OnBrowserCollectionChanged(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        _session.Settings.Island.AiQuota.BrowserCollectionEnabled = BrowserCollectionCheck.IsChecked == true;
        string? error = _session.SaveAndApply();
        UpdateBrowserState();
        BrowserStatusText.Text = error ?? BrowserStatusText.Text;
    }

    private void OnBrowserKindChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || BrowserKindBox.SelectedItem is not ComboBoxItem item
            || item.Tag is not string tag
            || !Enum.TryParse(tag, out ChromiumBrowserKind kind))
        {
            return;
        }

        _session.Settings.Island.AiQuota.Browser = kind;
        UserDataDirectoryBox.Visibility = kind == ChromiumBrowserKind.Custom
            ? Visibility.Visible
            : Visibility.Collapsed;
        BrowserDebugPageText.Text = BuildDebugPageText(kind);

        string? error = _session.SaveAndApply();
        UpdateBrowserState();
        BrowserStatusText.Text = error ?? BrowserStatusText.Text;
    }

    private void OnUserDataDirectoryLostFocus(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        _session.Settings.Island.AiQuota.UserDataDirectory = UserDataDirectoryBox.Text.Trim();
        string? error = _session.SaveAndApply();
        UpdateBrowserState();
        BrowserStatusText.Text = error ?? BrowserStatusText.Text;
    }

    private void OnRedetectClick(object sender, RoutedEventArgs e) => UpdateBrowserState();

    private void OnCopyDebugPageClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(NormalizeDebugPage(_session.Settings.Island.AiQuota.Browser));
            BrowserStatusText.Text = "调试页地址已复制，在浏览器地址栏粘贴打开即可。";
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            BrowserStatusText.Text = "复制失败，请手动选中上面的地址复制。";
        }
    }

    private void OnOpenUsagePagesClick(object sender, RoutedEventArgs e)
    {
        AiQuotaSettings quota = _session.Settings.Island.AiQuota;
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
            BrowserStatusText.Text = "当前没有启用任何需要浏览器的额度来源。";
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

        BrowserStatusText.Text = opened == pages.Count
            ? $"已在默认浏览器打开 {opened} 个采集页面，登录后回到这里点对应来源的「从浏览器连接」。"
            : $"已打开 {opened} / {pages.Count} 个页面，其余请在浏览器中手动打开。";
    }

    private void OnOpenLogsDirectoryClick(object sender, RoutedEventArgs e)
        => BrowserStatusText.Text = SettingsSession.TryOpenDirectory(PawlandPaths.LogsDirectory) ?? "已在资源管理器中打开错误日志目录。";

    private void OnSessionUpdated(object? sender, EventArgs e)
    {
        if (_session.IsClosed)
        {
            return;
        }

        foreach (ProviderCard card in _cards)
        {
            card.Refresh();
        }
    }

    private void OnSessionRefreshStateChanged(object? sender, EventArgs e)
    {
        if (_session.IsClosed)
        {
            return;
        }

        UpdateUsagePagesState();
    }

    /// <summary>同步总开关、端口检测结果与按启用源打开页面按钮的可用状态。</summary>
    private void UpdateBrowserState()
    {
        bool enabled = _session.Settings.Island.AiQuota.BrowserCollectionEnabled;
        BrowserKindBox.IsEnabled = true;
        UserDataDirectoryBox.IsEnabled = _session.Settings.Island.AiQuota.Browser == ChromiumBrowserKind.Custom;
        UpdateUsagePagesState();

        if (!enabled)
        {
            BrowserDetectText.Text = "浏览器采集已关闭：不会探测端口，也不会读取任何标签页。";
            return;
        }

        if (_session.Composition is not { } composition)
        {
            BrowserDetectText.Text = "本次会话未装载浏览器定位器，无法检测端口。";
            return;
        }

        ChromiumDiscoveryResult result = composition.BrowserLocator.Locate(
            _session.Settings.Island.AiQuota.Browser,
            _session.Settings.Island.AiQuota.UserDataDirectory);

        BrowserDetectText.Text = result.IsFound
            ? string.Concat(result.Message, " 保持额度页面打开即可采集。")
            : result.Message;
    }

    private void UpdateUsagePagesState()
    {
        bool anyBrowserSource = _session.Settings.Island.AiQuota.BrowserCollectionEnabled
            && (_session.Settings.Island.AiQuota.GeminiWebEnabled
                || _session.Settings.Island.AiQuota.WorkBuddyEnabled
                || _session.Settings.Island.AiQuota.AntigravityWebEnabled
                || _session.Settings.Island.AiQuota.DeepSeekWebEnabled);

        OpenUsagePagesButton.IsEnabled = anyBrowserSource;
    }

    private void SelectBrowserKind(ChromiumBrowserKind kind)
    {
        foreach (object item in BrowserKindBox.Items)
        {
            if (item is ComboBoxItem combo
                && combo.Tag is string tag
                && Enum.TryParse(tag, out ChromiumBrowserKind candidate)
                && candidate == kind)
            {
                BrowserKindBox.SelectedItem = combo;
                return;
            }
        }
    }

    /// <summary>按所选浏览器给出远程调试页地址。</summary>
    /// <param name="browser">浏览器类型。</param>
    private static string BuildDebugPageText(ChromiumBrowserKind browser)
        => string.Concat("调试页：", NormalizeDebugPage(browser));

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
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException
            or PlatformNotSupportedException or IOException)
        {
            return false;
        }
    }
}
