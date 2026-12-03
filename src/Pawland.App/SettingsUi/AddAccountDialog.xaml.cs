using System.IO;
using System.Windows;
using System.Windows.Controls;
using Pawland.App.Capsules;
using Pawland.App.Shell;
using Pawland.Core.AiQuota;
using Pawland.Core.Capsules;
using Pawland.Core.Diagnostics;
using Pawland.Core.Security;
using Pawland.Core.Settings;
using Pawland.Native.Browser;
using Pawland.Native.Windowing;

namespace Pawland.App.SettingsUi;

/// <summary>
/// 「添加账号」弹窗（ADR-0007）：选来源、按需填备注，网页来源走浏览器远程调试引导，
/// OpenCode Go 走 API Key。
/// </summary>
/// <remarks>
/// <para>网页来源只能通过浏览器远程调试采集，后台轮询仍是纯 HTTP，只有显式刷新才会连一次浏览器。</para>
/// <para>弹窗只在用户点「保存」时改配置与凭据：取消不写任何东西，也不触发任何请求。
/// 保存成功后由 <see cref="AiQuotaPage"/> 打开该来源并立即刷一次，后台错峰轮询从下一轮开始接管。</para>
/// <para>端口检测只读 <c>DevToolsActivePort</c>，复用宿主 <see cref="CapsuleComposition.BrowserLocator"/>，不新建定位器。</para>
/// </remarks>
internal sealed partial class AddAccountDialog : Window
{
    private readonly SettingsSession _session;
    private readonly AiQuotaProviderKind? _editKind;

    private bool _loading = true;
    private bool _connecting;
    private bool _closed;

    /// <param name="session">设置会话，提供配置、凭据与浏览器定位器。</param>
    /// <param name="editKind">
    /// 编辑已有账号时传入来源：服务锁定为该项，只允许改备注并重新连接；
    /// 为 <see langword="null"/> 时是普通的新增账号。
    /// </param>
    public AddAccountDialog(SettingsSession session, AiQuotaProviderKind? editKind = null)
    {
        ArgumentNullException.ThrowIfNull(session);

        InitializeComponent();

        FillServiceBox();

        _session = session;
        _editKind = editKind;

        AiQuotaSettings quota = session.Settings.Island.AiQuota;

        SelectBrowserKind(quota.Browser);
        SelectService(editKind);
        UpdateServiceState();

        if (editKind is not null)
        {
            Title = "编辑账号";
            HeaderText.Text = "编辑账号";
            ServiceBox.IsEnabled = false;
        }

        _loading = false;

        UpdateBrowserState();
    }

    /// <summary>用户确认接入的来源；取消或未保存时为 <see langword="null"/>。</summary>
    public AiQuotaProviderKind? AddedProvider { get; private set; }

    /// <inheritdoc />
    protected override void OnClosed(EventArgs e)
    {
        _closed = true;

        base.OnClosed(e);
    }

    /// <inheritdoc />
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        WindowMaterial.ApplyBackdrop(this, SystemBackdropType.MainWindow);
    }

    private AiQuotaProviderKind? SelectedProvider
    {
        get
        {
            if (ServiceBox.SelectedItem is ComboBoxItem { Tag: string tag }
                && Enum.TryParse(tag, out AiQuotaProviderKind kind))
            {
                return kind;
            }

            return null;
        }
    }

    /// <summary>按来源切换 Key 区与浏览器区，并更新说明与按钮文案。</summary>
    private void UpdateServiceState()
    {
        if (SelectedProvider is not AiQuotaProviderKind kind)
        {
            return;
        }

        bool usesKey = kind == AiQuotaProviderKind.OpenCodeGo;
        AiQuotaSettings quota = _session.Settings.Island.AiQuota;

        BrowserPanel.Visibility = usesKey ? Visibility.Collapsed : Visibility.Visible;
        KeyPanel.Visibility = usesKey ? Visibility.Visible : Visibility.Collapsed;
        OpenUsagePageButton.Visibility = usesKey ? Visibility.Collapsed : Visibility.Visible;
        CancelButton.Visibility = usesKey ? Visibility.Visible : Visibility.Collapsed;
        SaveButton.Content = usesKey ? "保存并添加" : "从浏览器连接并保存";
        ServiceDescriptionText.Text = DescriptionOf(kind);
        AliasBox.Text = quota.GetAccountLabel(kind);
        ApiKeyBox.Clear();

        DebugPageText.Text = NormalizeDebugPage(SelectedBrowserKind());

        if (usesKey)
        {
            ClearStatus();
        }
    }

    private void OnServiceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        UpdateServiceState();
        UpdateBrowserState();
    }

    private void OnBrowserKindChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        DebugPageText.Text = NormalizeDebugPage(SelectedBrowserKind());
        UpdateBrowserState();
    }

    private void OnRedetectClick(object sender, RoutedEventArgs e) => UpdateBrowserState();

    private void OnCopyDebugPageClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(NormalizeDebugPage(SelectedBrowserKind()));
            ShowStatus("调试页地址已复制，在浏览器地址栏粘贴打开即可。");
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            ShowStatus("复制失败，请手动选中上面的地址复制。");
        }
    }

    private async void OnOpenUsagePageClick(object sender, RoutedEventArgs e)
    {
        if (_connecting || SelectedProvider is not AiQuotaProviderKind kind || _session.Composition is not { } composition)
        {
            return;
        }

        // 连不上调试端口时打开页面没有意义：只在调试浏览器里新开，不在别的浏览器兜底。
        bool opened = await composition
            .CreateSessionConnector()
            .TryOpenUsagePageAsync(kind, _session.Token)
            .ConfigureAwait(true);

        if (_closed)
        {
            return;
        }

        ShowStatus(opened
            ? "已在调试浏览器打开采集页面。"
            : "未连上调试端口，无法打开采集页面。");
    }

    /// <summary>
    /// 连接器发现浏览器里没有采集页面时回调：页面由连接器自己在调试浏览器里新开，
    /// 这里只更新弹窗状态，页面出现后会继续读会话并采集。
    /// </summary>
    /// <remarks>连接器在后台线程上回调，必须切回 UI 线程再动控件。</remarks>
    private void OnUsagePageOpening()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(OnUsagePageOpening));
            return;
        }

        if (!_closed)
        {
            ShowStatus("没有找到采集页面，已在调试浏览器打开，登录后会自动继续…");
        }
    }

    private void OnOpenLogsDirectoryClick(object sender, RoutedEventArgs e)
        => ShowStatus(SettingsSession.TryOpenDirectory(PawlandPaths.LogsDirectory) ?? "已在文件资源管理器中打开日志目录。");

    /// <summary>写入开关、备注与凭据，并让该来源开始参与后台刷新。</summary>
    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (_connecting || SelectedProvider is not AiQuotaProviderKind kind)
        {
            return;
        }

        AiQuotaSettings quota = _session.Settings.Island.AiQuota;
        bool usesKey = kind == AiQuotaProviderKind.OpenCodeGo;
        string key = ApiKeyBox.Password.Trim();

        if (!usesKey)
        {
            await ConnectAndSaveAsync(kind, quota).ConfigureAwait(true);
            return;
        }

        if (key.Length == 0 && !HasSavedKey())
        {
            ShowStatus("请先粘贴 OpenCode Go 的个人 API Key。");
            return;
        }

        if (key.Length > 0)
        {
            if (_session.Composition is not { } composition)
            {
                ShowStatus("本次会话未装载凭据存储，无法保存 Key。");
                return;
            }

            try
            {
                composition.Secrets.WriteString(SecretSlots.OpenCodeGoApiKey, key);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                ShowStatus($"保存 Key 失败：{ex.Message}");
                return;
            }
            finally
            {
                ApiKeyBox.Clear();
            }
        }

        quota.SetAccountLabel(kind, AliasBox.Text);
        quota.SetProviderEnabled(kind, true);

        string? error = _session.SaveAndApply();
        if (!string.IsNullOrEmpty(error))
        {
            ShowStatus(error);
            return;
        }

        AddedProvider = kind;
        DialogResult = true;
    }

    /// <summary>
    /// 网页来源的唯一取数入口：连一次浏览器读页面会话并立刻取一次额度，成功后才落配置并关闭。
    /// </summary>
    private async Task ConnectAndSaveAsync(AiQuotaProviderKind kind, AiQuotaSettings quota)
    {
        if (_session.Composition is not { } composition)
        {
            ShowStatus("本次会话未装载胶囊组合根，无法连接浏览器。");
            return;
        }

        SetBusy(true, "正在连接浏览器并读取会话，首次可能需要在浏览器里确认授权…");

        try
        {
            AiQuotaSnapshot? snapshot = await composition
                .CreateSessionConnector()
                .ConnectAsync(kind, notifyUsagePageOpening: OnUsagePageOpening)
                .ConfigureAwait(true);

            if (_closed)
            {
                return;
            }

            if (snapshot is null)
            {
                ShowStatus("没有找到该来源的实现，无法连接。");
                return;
            }

            if (!snapshot.Succeeded)
            {
                ShowStatus(string.IsNullOrWhiteSpace(snapshot.ErrorMessage)
                    ? "连接失败，请确认浏览器已登录对应页面后重试。"
                    : snapshot.ErrorMessage);
                return;
            }

            quota.Browser = SelectedBrowserKind();
            quota.SetAccountLabel(kind, AliasBox.Text);
            quota.SetProviderEnabled(kind, true);

            string? error = _session.SaveAndApply();
            if (!string.IsNullOrEmpty(error))
            {
                ShowStatus(error);
                return;
            }

            AddedProvider = kind;
            DialogResult = true;
        }
        catch (OperationCanceledException)
        {
            // 弹窗被关闭时的正常取消。
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogConnectFailure(ex);
            ShowStatus($"连接失败：{ex.Message}");
        }
        finally
        {
            if (!_closed)
            {
                SetBusy(false, null);
            }
        }
    }

    /// <summary>连接过程抛出未预期异常时落日志并回显，避免只在 VS 里看得到。</summary>
    private void LogConnectFailure(Exception exception)
        => _session.Composition?.Diagnostics.Write(
            DateTimeOffset.Now,
            LogLevel.Error,
            "settings/add-account",
            exception);

    /// <summary>连接期间锁住会改变来源的控件，避免连到一半又切走。</summary>
    private void SetBusy(bool busy, string? status)
    {
        _connecting = busy;
        SaveButton.IsEnabled = !busy;

        // 编辑模式下来源锁定，连接结束后也不要重新打开。
        ServiceBox.IsEnabled = !busy && _editKind is null;
        AliasBox.IsEnabled = !busy;
        BrowserKindBox.IsEnabled = !busy;

        if (status is not null)
        {
            ShowStatus(status);
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        ApiKeyBox.Clear();
        DialogResult = false;
    }

    /// <summary>同步端口检测结果：只读端口文件，不连接浏览器；没连上端口时不允许打开采集页面。</summary>
    private void UpdateBrowserState()
    {
        if (_session.Composition is not { } composition)
        {
            OpenUsagePageButton.IsEnabled = false;
            PortDetectText.Text = "本次会话未装载浏览器定位器，无法检测端口。";
            return;
        }

        ChromiumDiscoveryResult result = composition.BrowserLocator.Locate(
            SelectedBrowserKind(),
            _session.Settings.Island.AiQuota.UserDataDirectory);

        // 打开采集页面要走 CDP，端口不通就什么也做不了，按钮跟着检测结果置灰。
        OpenUsagePageButton.IsEnabled = result.IsFound;

        PortDetectText.Text = result.IsFound
            ? string.Concat(result.Message, " 保持额度页面打开即可采集。")
            : result.Message;
    }

    private ChromiumBrowserKind SelectedBrowserKind()
    {
        if (BrowserKindBox.SelectedItem is ComboBoxItem { Tag: string tag }
            && Enum.TryParse(tag, out ChromiumBrowserKind kind))
        {
            return kind;
        }

        return ChromiumBrowserKind.Edge;
    }

    /// <summary>按统一的展示名与顺序填充服务下拉框；卡片与灵动岛下拉框用的是同一份文案。</summary>
    private void FillServiceBox()
    {
        ServiceBox.Items.Clear();

        foreach (AiQuotaProviderKind kind in AiQuotaSettingsText.ProviderDisplayOrder)
        {
            ServiceBox.Items.Add(new ComboBoxItem
            {
                Content = AiQuotaSettingsText.ProviderName(kind),
                Tag = kind.ToString(),
            });
        }
    }

    /// <summary>选中指定来源；为 <see langword="null"/> 时停在第一项（新增账号的默认）。</summary>
    private void SelectService(AiQuotaProviderKind? kind)
    {
        if (kind is not AiQuotaProviderKind target)
        {
            ServiceBox.SelectedIndex = 0;
            return;
        }

        foreach (object item in ServiceBox.Items)
        {
            if (item is ComboBoxItem combo
                && combo.Tag is string tag
                && Enum.TryParse(tag, out AiQuotaProviderKind candidate)
                && candidate == target)
            {
                ServiceBox.SelectedItem = combo;
                return;
            }
        }

        ServiceBox.SelectedIndex = 0;
    }

    private void SelectBrowserKind(ChromiumBrowserKind kind)
    {
        // 这条引导只提供 Edge 与 Chrome，自定义 Chromium 目录不在这里配置。
        ChromiumBrowserKind target = kind == ChromiumBrowserKind.Chrome
            ? ChromiumBrowserKind.Chrome
            : ChromiumBrowserKind.Edge;

        foreach (object item in BrowserKindBox.Items)
        {
            if (item is ComboBoxItem combo
                && combo.Tag is string tag
                && Enum.TryParse(tag, out ChromiumBrowserKind candidate)
                && candidate == target)
            {
                BrowserKindBox.SelectedItem = combo;
                return;
            }
        }
    }

    private bool HasSavedKey()
    {
        if (_session.Composition is not { } composition)
        {
            return false;
        }

        try
        {
            return !string.IsNullOrWhiteSpace(composition.Secrets.ReadString(SecretSlots.OpenCodeGoApiKey));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return false;
        }
    }

    private void ShowStatus(string text)
    {
        StatusText.Text = text;
        StatusText.Visibility = Visibility.Visible;
    }

    private void ClearStatus()
    {
        StatusText.Text = string.Empty;
        StatusText.Visibility = Visibility.Collapsed;
    }

    private static string DescriptionOf(AiQuotaProviderKind kind) => kind switch
    {
        AiQuotaProviderKind.GeminiWeb => "读取 Gemini 网页的 5 小时与每周额度。",
        AiQuotaProviderKind.OpenCodeGo => "用个人 API Key 读取滚动、每周与每月额度，不需要浏览器。",
        AiQuotaProviderKind.AntigravityWeb => "读取 Antigravity 网页的 5 小时与每周额度。",
        AiQuotaProviderKind.WorkBuddy => "读取 WorkBuddy 网页的积分余额与赠分状态。",
        AiQuotaProviderKind.DeepSeekWeb => "读取 DeepSeek 网页的账户余额与时段用量。",
        _ => string.Empty,
    };

    private static string NormalizeDebugPage(ChromiumBrowserKind browser) => browser switch
    {
        ChromiumBrowserKind.Chrome => "chrome://inspect/#remote-debugging",
        _ => "edge://inspect/#remote-debugging",
    };
}
