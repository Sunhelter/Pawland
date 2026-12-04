using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Pawland.App.Shell;
using Pawland.Core.AiQuota;
using Pawland.Core.Capsules;
using Pawland.Core.Security;
using Pawland.Native.Windowing;
using Pawland.Core.Settings;

namespace Pawland.App.SettingsUi;

/// <summary>
/// 「添加账号」弹窗（ADR-0007、ADR-0008）：选来源、按需填备注，
/// 网页来源走篡改猴脚本同步引导，OpenCode Go 走 API Key。
/// </summary>
/// <remarks>
/// <para>网页源的数据由篡改猴脚本在浏览器内采集后经本机桥接推来，弹窗只做引导：安装脚本、一键配对、
/// 打开站点登录，不再有任何浏览器远程调试与端口检测。</para>
/// <para>弹窗只在用户点保存时改配置与凭据：取消不写任何东西，也不触发任何请求。
/// 网页源保存后立刻把该来源排进桥接队列，OpenCode Go 由设置页卡片触发一次 HTTP 拉取。</para>
/// </remarks>
internal sealed partial class AddAccountDialog : Window
{
    /// <summary>篡改猴脚本在 GreasyFork 上的正式地址。</summary>
    private const string ScriptInstallUrl = "https://greasyfork.org/zh-CN/scripts/608986";

    /// <summary>配对状态轻检间隔：脚本在另一个进程里完成配对，界面靠轮询感知。</summary>
    private static readonly TimeSpan PairCheckInterval = TimeSpan.FromSeconds(2);

    private readonly SettingsSession _session;
    private readonly AiQuotaProviderKind? _editKind;
    private readonly DispatcherTimer _pairTimer;

    private bool _loading = true;
    private bool _saving;
    private bool _closed;

    /// <param name="session">设置会话，提供配置、凭据与桥接状态。</param>
    /// <param name="editKind">
    /// 编辑已有账号时传入来源：服务锁定为该项，只允许改备注；
    /// 为 <see langword="null"/> 时是普通的新增账号。
    /// </param>
    public AddAccountDialog(SettingsSession session, AiQuotaProviderKind? editKind = null)
    {
        ArgumentNullException.ThrowIfNull(session);

        InitializeComponent();

        FillServiceBox();

        _session = session;
        _editKind = editKind;

        SelectService(editKind);
        UpdateServiceState();

        if (editKind is not null)
        {
            Title = "编辑账号";
            HeaderText.Text = "编辑账号";
            ServiceBox.IsEnabled = false;
        }

        _loading = false;

        // 配对结果来自另一个进程：窗口激活时立刻核对一次，其余时间每 2 秒轻检一次。
        _pairTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = PairCheckInterval,
        };
        _pairTimer.Tick += OnPairTimerTick;
        _pairTimer.Start();

        UpdatePairState();
    }

    /// <summary>用户确认接入的来源；取消或未保存时为 <see langword="null"/>。</summary>
    public AiQuotaProviderKind? AddedProvider { get; private set; }

    /// <inheritdoc />
    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _pairTimer.Stop();
        _pairTimer.Tick -= OnPairTimerTick;
        ApiKeyBox.Clear();

        base.OnClosed(e);
    }

    /// <inheritdoc />
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        WindowMaterial.ApplyBackdrop(this, SystemBackdropType.MainWindow);
    }

    /// <inheritdoc />
    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);

        if (!_closed)
        {
            UpdatePairState();
        }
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

    /// <summary>按来源切换 Key 区与网页引导区，并更新说明、站点提示与按钮。</summary>
    private void UpdateServiceState()
    {
        if (SelectedProvider is not AiQuotaProviderKind kind)
        {
            return;
        }

        bool usesKey = kind == AiQuotaProviderKind.OpenCodeGo;
        AiQuotaSettings quota = _session.Settings.Island.AiQuota;

        WebPanel.Visibility = usesKey ? Visibility.Collapsed : Visibility.Visible;
        WebActions.Visibility = usesKey ? Visibility.Collapsed : Visibility.Visible;
        KeyPanel.Visibility = usesKey ? Visibility.Visible : Visibility.Collapsed;
        KeyActions.Visibility = usesKey ? Visibility.Visible : Visibility.Collapsed;

        ServiceDescriptionText.Text = DescriptionOf(kind);
        SiteHintRun.Text = SiteHintOf(kind);
        AliasBox.Text = quota.GetAccountLabel(kind);
        ApiKeyBox.Clear();

        if (usesKey)
        {
            ClearStatus();
            return;
        }

        UpdatePairState();
    }

    private void OnServiceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        UpdateServiceState();
    }

    /// <summary>按桥接配对状态切换两条状态条：已配对给确认，未配对给安装与一键配对入口。</summary>
    private void UpdatePairState()
    {
        if (_closed || SelectedProvider is not AiQuotaProviderKind kind || kind == AiQuotaProviderKind.OpenCodeGo)
        {
            return;
        }

        bool paired = _session.Coordinator?.BridgeAuth?.IsPaired ?? false;

        PairReadyBar.Visibility = paired ? Visibility.Visible : Visibility.Collapsed;
        PairMissingBar.Visibility = paired ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnPairTimerTick(object? sender, EventArgs e) => UpdatePairState();

    /// <summary>安装脚本：打开 GreasyFork 正式发布页，交给篡改猴扩展接管安装。</summary>
    private void OnInstallScriptClick(object sender, RoutedEventArgs e)
    {
        ShowStatus(SettingsSession.TryOpenUrl(ScriptInstallUrl)
            ? "已用默认浏览器打开脚本安装页，安装后回到这里点「一键配对」。"
            : $"无法自动打开浏览器，请手动访问 {ScriptInstallUrl}");
    }

    /// <summary>一键配对：签发一次性配对码并打开本地配对页，脚本读到配对码后自动完成配对。</summary>
    private void OnPairScriptClick(object sender, RoutedEventArgs e)
    {
        Uri? uri = _session.Coordinator?.IssueBridgePairingUri();

        if (uri is null)
        {
            ShowStatus("本地桥接服务未运行，无法生成配对页。请检查端口是否被占用后重试。");
            return;
        }

        if (!SettingsSession.TryOpenUrl(uri.AbsoluteUri))
        {
            ShowStatus("无法自动打开浏览器，请检查默认浏览器设置后重试。");
            return;
        }

        ShowStatus("已打开配对页，篡改猴脚本会自动读取配对码完成配对。");
        UpdatePairState();
    }

    /// <summary>打开该来源的真实登录页，让用户先把浏览器登录态准备好。</summary>
    private void OnOpenSiteLoginClick(object sender, RoutedEventArgs e)
    {
        if (SelectedProvider is not AiQuotaProviderKind kind)
        {
            return;
        }

        string url = SiteUrlOf(kind);

        ShowStatus(SettingsSession.TryOpenUrl(url)
            ? $"已用默认浏览器打开 {url}，登录后在浏览器里保持该站点可用即可。"
            : $"无法自动打开浏览器，请手动访问 {url}");
    }

    /// <summary>网页源：启用该源、保存备注、排进桥接队列后关闭弹窗。</summary>
    private void OnSaveAndEnableClick(object sender, RoutedEventArgs e)
    {
        if (_saving || SelectedProvider is not AiQuotaProviderKind kind)
        {
            return;
        }

        AiQuotaSettings quota = _session.Settings.Island.AiQuota;
        quota.SetAccountLabel(kind, AliasBox.Text);
        quota.SetProviderEnabled(kind, true);

        string? error = _session.SaveAndApply();
        if (!string.IsNullOrEmpty(error))
        {
            ShowStatus(error);
            return;
        }

        _saving = true;

        // 网页源没有本地凭据可写：保存即「排进桥接队列」，脚本下一次轮询就会带上它。
        _session.Coordinator?.RequestBridgeRefresh(kind);

        AddedProvider = kind;
        DialogResult = true;
    }

    /// <summary>OpenCode Go：写入 Key（DPAPI）并启用来源。</summary>
    private void OnSaveKeyClick(object sender, RoutedEventArgs e)
    {
        if (_saving || SelectedProvider is not AiQuotaProviderKind kind)
        {
            return;
        }

        AiQuotaSettings quota = _session.Settings.Island.AiQuota;
        string key = ApiKeyBox.Password.Trim();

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

        _saving = true;
        AddedProvider = kind;
        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        ApiKeyBox.Clear();
        DialogResult = false;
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

    /// <summary>第 1 步里补的那句站点条件：只对有两个入口或令牌藏得深的来源补充说明。</summary>
    private static string SiteHintOf(AiQuotaProviderKind kind) => kind switch
    {
        AiQuotaProviderKind.AntigravityWeb => "（需至少访问过一次 antigravity.google.com 或 gemini.google.com）",
        AiQuotaProviderKind.DeepSeekWeb => "（需访问过一次 platform.deepseek.com）",
        _ => string.Empty,
    };

    /// <summary>「打开站点登录」的目标地址：统一的真实登录与用量页，主域一律用 .cn。</summary>
    private static string SiteUrlOf(AiQuotaProviderKind kind) => kind switch
    {
        AiQuotaProviderKind.GeminiWeb => "https://gemini.google.com/usage",
        AiQuotaProviderKind.AntigravityWeb => "https://antigravity.google.com/remote",
        AiQuotaProviderKind.WorkBuddy => "https://www.workbuddy.cn/profile/plans-usage#usage-detail",
        AiQuotaProviderKind.DeepSeekWeb => "https://platform.deepseek.com/usage",
        _ => "https://www.workbuddy.cn",
    };
}
