using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Pawland.App.Capsules;
using Pawland.App.Shell;
using Pawland.Core.AiQuota;
using Pawland.Core.Capsules;
using Pawland.Core.Security;
using Pawland.Core.Settings;
using Pawland.Native.Windowing;

namespace Pawland.App.SettingsUi;

/// <summary>
/// 「添加账号」弹窗（ADR-0007、ADR-0008）：选服务、按需填备注，
/// 网页来源走篡改猴脚本同步引导，OpenCode Go 走 API Key。
/// </summary>
/// <remarks>
/// <para>网页源的数据由篡改猴脚本在浏览器内采集后经本机桥接推来，弹窗只做引导：安装脚本、一键配对、
/// 打开站点登录，不再有任何浏览器远程调试与端口检测。</para>
/// <para>Google 系三个子产品共享 <c>.google.com</c> 登录态，因此只留一个「Google 账号」入口：
/// 弹窗里勾选该账号已开通的子服务，保存时按勾选结果批量接入 / 摘除，备注写在共享键上。</para>
/// <para>弹窗只在用户点保存时改配置与凭据：取消不写任何东西，也不触发任何请求。
/// 网页源保存后由设置页把需要首刷的来源排进桥接队列，OpenCode Go 由设置页卡片触发一次 HTTP 拉取。</para>
/// </remarks>
internal sealed partial class AddAccountDialog : Window
{
    /// <summary>篡改猴脚本在 GreasyFork 上的正式地址。</summary>
    private const string ScriptInstallUrl = "https://greasyfork.org/zh-CN/scripts/608986";

    /// <summary>Google 账号的统一登录入口：三个子产品共用一个 Google 登录态。</summary>
    private const string GoogleSignInUrl = "https://accounts.google.com";

    private static readonly IReadOnlyList<AccountService> ServiceOrder =
    [
        AccountService.Google,
        AccountService.OpenCodeGo,
        AccountService.WorkBuddy,
        AccountService.DeepSeekWeb,
    ];

    private readonly SettingsSession _session;

    private bool _loading = true;
    private bool _saving;
    private bool _closed;

    /// <param name="session">设置会话，提供配置、凭据与桥接状态。</param>
    public AddAccountDialog(SettingsSession session)
        : this(session, null, googleScopeMode: false)
    {
    }

    /// <summary>打开并锁定为 Google 账号，供聚合卡片的「管理服务」调整勾选范围与共享备注。</summary>
    /// <param name="session">设置会话，提供配置、凭据与桥接状态。</param>
    public AddAccountDialog(SettingsSession session, bool googleScopeMode)
        : this(session, null, googleScopeMode)
    {
    }

    /// <summary>编辑已有账号：服务锁定为该来源，只允许改备注。</summary>
    /// <param name="session">设置会话，提供配置、凭据与桥接状态。</param>
    /// <param name="editKind">要编辑的单一来源。</param>
    public AddAccountDialog(SettingsSession session, AiQuotaProviderKind editKind)
        : this(session, ToService(editKind), false)
    {
    }

    private AddAccountDialog(SettingsSession session, AccountService? editService, bool googleScopeMode)
    {
        ArgumentNullException.ThrowIfNull(session);

        InitializeComponent();

        _session = session;

        LoadScopeIcons();
        FillServiceBox();

        if (googleScopeMode)
        {
            Title = "管理服务";
            HeaderText.Text = "管理服务";
            ServiceBox.IsEnabled = false;
            SelectService(AccountService.Google);
        }
        else if (editService is AccountService locked)
        {
            Title = "编辑账号";
            HeaderText.Text = "编辑账号";
            ServiceBox.IsEnabled = false;
            SelectService(locked);
        }
        else
        {
            SelectService(AccountService.Google);
        }

        UpdateServiceState();
        _loading = false;

        // 配对由脚本在浏览器里完成，桥接服务在配对成功后推一次界面更新；这里跟着它刷新状态条即可。
        _session.Updated += OnSessionUpdated;

        UpdatePairState();
    }

    /// <summary>本次保存需要首刷的来源；取消或未保存时为空。</summary>
    public IReadOnlyList<AiQuotaProviderKind> AddedProviders { get; private set; } = [];

    /// <inheritdoc />
    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _session.Updated -= OnSessionUpdated;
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

    /// <summary>弹窗里的服务选项：Google 系合为一项，其余来源各自一项。</summary>
    private enum AccountService
    {
        /// <summary>Google 账号（Gemini / Antigravity / Stitch 共享登录态）。</summary>
        Google,

        /// <summary>OpenCode Go（个人 API Key）。</summary>
        OpenCodeGo,

        /// <summary>WorkBuddy 网页。</summary>
        WorkBuddy,

        /// <summary>DeepSeek 网页。</summary>
        DeepSeekWeb,
    }

    private AccountService? SelectedService
        => ServiceBox.SelectedItem is ComboBoxItem { Tag: string tag }
            && Enum.TryParse(tag, out AccountService service)
                ? service
                : null;

    /// <summary>按服务切换 Key 区、网页引导区与 Google 勾选区，并更新说明、站点提示与按钮。</summary>
    private void UpdateServiceState()
    {
        if (SelectedService is not AccountService service)
        {
            return;
        }

        bool usesKey = service == AccountService.OpenCodeGo;
        bool isGoogle = service == AccountService.Google;
        AiQuotaSettings quota = _session.Settings.Island.AiQuota;

        WebPanel.Visibility = usesKey ? Visibility.Collapsed : Visibility.Visible;
        WebActions.Visibility = usesKey ? Visibility.Collapsed : Visibility.Visible;
        KeyPanel.Visibility = usesKey ? Visibility.Visible : Visibility.Collapsed;
        KeyActions.Visibility = usesKey ? Visibility.Visible : Visibility.Collapsed;

        GoogleScopePanel.Visibility = isGoogle ? Visibility.Visible : Visibility.Collapsed;
        SingleWebGuide.Visibility = isGoogle || usesKey ? Visibility.Collapsed : Visibility.Visible;

        ServiceDescriptionText.Text = DescriptionOf(service);
        SiteHintRun.Text = SiteHintOf(service);
        OpenSiteButton.Content = isGoogle ? "打开 Google 登录" : "打开站点登录";
        PairReadyText.Text = isGoogle
            ? "篡改猴脚本已配对，保存后将按勾选范围自动同步"
            : "篡改猴脚本已配对，保存后将自动加入同步队列";

        AliasBox.Text = isGoogle ? quota.GetGoogleAccountLabel() : quota.GetAccountLabel(ToKind(service));
        ApiKeyBox.Clear();

        if (isGoogle)
        {
            LoadScopeState();
        }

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

        ClearStatus();
        UpdateServiceState();
    }

    /// <summary>勾选范围变化：用户至少选了一项就把「全未选」的提示收起来。</summary>
    private void OnScopeChanged(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        if (IsAnyScopeChecked())
        {
            ClearStatus();
        }
    }

    /// <summary>按桥接配对状态切换两条状态条：已配对给确认，未配对给安装与一键配对入口。</summary>
    private void UpdatePairState()
    {
        if (_closed || SelectedService is not AccountService service || service == AccountService.OpenCodeGo)
        {
            return;
        }

        bool paired = _session.Coordinator?.BridgeAuth?.IsPaired ?? false;

        PairReadyBar.Visibility = paired ? Visibility.Visible : Visibility.Collapsed;
        PairMissingBar.Visibility = paired ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>配对完成或脚本上报了新状态：刷新配对状态条。</summary>
    private void OnSessionUpdated(object? sender, EventArgs e)
    {
        if (!_closed)
        {
            UpdatePairState();
        }
    }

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

    /// <summary>「去开通」：打开对应子服务的用量或设置页，帮用户完成首次访问与协议确认。</summary>
    private void OnOpenScopeSiteClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string url } || url.Length == 0)
        {
            return;
        }

        ShowStatus(SettingsSession.TryOpenUrl(url)
            ? $"已用默认浏览器打开 {url}，完成首次访问后回到这里勾选该项。"
            : $"无法自动打开浏览器，请手动访问 {url}");
    }

    /// <summary>打开该服务统一的登录入口，让用户先把浏览器登录态准备好。</summary>
    private void OnOpenSiteLoginClick(object sender, RoutedEventArgs e)
    {
        if (SelectedService is not AccountService service)
        {
            return;
        }

        string url = SiteUrlOf(service);

        ShowStatus(SettingsSession.TryOpenUrl(url)
            ? $"已用默认浏览器打开 {url}，登录后在浏览器里保持该站点可用即可。"
            : $"无法自动打开浏览器，请手动访问 {url}");
    }

    /// <summary>
    /// 网页来源：Google 按勾选范围批量接入 / 摘除子产品，其余来源直接启用该源；
    /// 成功保存后关闭弹窗，并把需要首刷的来源交给设置页。
    /// </summary>
    private void OnSaveAndEnableClick(object sender, RoutedEventArgs e)
    {
        if (_saving || SelectedService is not AccountService service)
        {
            return;
        }

        if (service == AccountService.Google)
        {
            SaveGoogleScopes();
            return;
        }

        AiQuotaProviderKind kind = ToKind(service);
        AiQuotaSettings quota = _session.Settings.Island.AiQuota;
        quota.SetAccountLabel(kind, AliasBox.Text);
        quota.SetProviderEnabled(kind, true);
        quota.AttachProvider(kind);

        string? error = _session.SaveAndApply();
        if (!string.IsNullOrEmpty(error))
        {
            ShowStatus(error);
            return;
        }

        AddedProviders = [kind];
        _saving = true;
        DialogResult = true;
    }

    /// <summary>
    /// Google 账号：按勾选结果批量接入或摘除子产品，备注写到共享键上，成功后把新接入的子产品交给设置页首刷。
    /// </summary>
    private void SaveGoogleScopes()
    {
        if (!IsAnyScopeChecked())
        {
            ShowStatus("请至少勾选一项已开通的 Google 服务");
            return;
        }

        AiQuotaSettings quota = _session.Settings.Island.AiQuota;
        var added = new List<AiQuotaProviderKind>(AiQuotaSettingsText.GoogleProviders.Count);
        var forgotten = new List<AiQuotaProviderKind>();

        foreach (AiQuotaProviderKind kind in AiQuotaSettingsText.GoogleProviders)
        {
            bool wanted = IsScopeChecked(kind);
            bool attached = quota.IsProviderAttached(kind);
            bool enabled = quota.IsProviderEnabled(kind);

            if (wanted)
            {
                quota.AttachProvider(kind);
                quota.SetProviderEnabled(kind, true);

                // 只有「这次才开始同步」的子产品需要首刷：已接入且本来就启用的不必重排。
                if (!attached || !enabled)
                {
                    added.Add(kind);
                }

                continue;
            }

            if (!attached)
            {
                continue;
            }

            quota.SetProviderEnabled(kind, false);
            quota.DetachProvider(kind);
            forgotten.Add(kind);
        }

        quota.SetGoogleAccountLabel(AliasBox.Text);

        string? error = _session.SaveAndApply();
        if (!string.IsNullOrEmpty(error))
        {
            ShowStatus(error);
            return;
        }

        // 摘掉的子产品连本地额度数据一起丢弃，聚合卡片下一次重建就不会再列出它。
        foreach (AiQuotaProviderKind kind in forgotten)
        {
            _session.Coordinator?.ForgetProvider(kind);
        }

        AddedProviders = added;
        _saving = true;
        DialogResult = true;
    }

    /// <summary>OpenCode Go：写入 Key（Windows 本地加密）并启用来源。</summary>
    private void OnSaveKeyClick(object sender, RoutedEventArgs e)
    {
        if (_saving || SelectedService is not AccountService service)
        {
            return;
        }

        AiQuotaProviderKind kind = ToKind(service);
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
        quota.AttachProvider(kind);

        string? error = _session.SaveAndApply();
        if (!string.IsNullOrEmpty(error))
        {
            ShowStatus(error);
            return;
        }

        AddedProviders = [kind];
        _saving = true;
        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        ApiKeyBox.Clear();
        DialogResult = false;
    }

    /// <summary>填服务下拉框：Google 系合并为一项，顺序固定为 Google / OpenCode Go / WorkBuddy / DeepSeek。</summary>
    private void FillServiceBox()
    {
        ServiceBox.Items.Clear();

        foreach (AccountService service in ServiceOrder)
        {
            ServiceBox.Items.Add(new ComboBoxItem
            {
                Content = ServiceNameOf(service),
                Tag = service.ToString(),
            });
        }
    }

    /// <summary>选中指定服务；找不到时退回第一项。</summary>
    private void SelectService(AccountService service)
    {
        foreach (object item in ServiceBox.Items)
        {
            if (item is ComboBoxItem combo
                && combo.Tag is string tag
                && Enum.TryParse(tag, out AccountService candidate)
                && candidate == service)
            {
                ServiceBox.SelectedItem = combo;
                return;
            }
        }

        ServiceBox.SelectedIndex = 0;
    }

    /// <summary>
    /// 按当前配置预填 Google 勾选范围：已接入的子产品照原样勾上；
    /// 一个都没接入时默认勾 Gemini，让用户有个能直接保存的起点。
    /// </summary>
    private void LoadScopeState()
    {
        AiQuotaSettings quota = _session.Settings.Island.AiQuota;
        bool wasLoading = _loading;

        _loading = true;

        bool anyAttached = quota.HasAnyAttachedGoogleProvider();

        foreach (AiQuotaProviderKind kind in AiQuotaSettingsText.GoogleProviders)
        {
            ScopeCheckBoxOf(kind).IsChecked = anyAttached
                ? quota.IsProviderAttached(kind)
                : kind == AiQuotaProviderKind.GeminiWeb;
        }

        _loading = wasLoading;
    }

    /// <summary>把三个子服务图标的路径数据填进弹窗行内的小图标。</summary>
    private void LoadScopeIcons()
    {
        GeminiScopeIcon.Data = Geometry.Parse(ProviderIcons.Gemini);
        AntigravityScopeIcon.Data = Geometry.Parse(ProviderIcons.Antigravity);
        StitchScopeIcon.Data = Geometry.Parse(ProviderIcons.Stitch);
    }

    private bool IsAnyScopeChecked() => AiQuotaSettingsText.GoogleProviders.Any(IsScopeChecked);

    private bool IsScopeChecked(AiQuotaProviderKind kind) => ScopeCheckBoxOf(kind).IsChecked == true;

    private CheckBox ScopeCheckBoxOf(AiQuotaProviderKind kind) => kind switch
    {
        AiQuotaProviderKind.GeminiWeb => GeminiScopeCheck,
        AiQuotaProviderKind.AntigravityWeb => AntigravityScopeCheck,
        AiQuotaProviderKind.StitchWeb => StitchScopeCheck,
        _ => GeminiScopeCheck,
    };

    private static AccountService ToService(AiQuotaProviderKind kind) => kind switch
    {
        AiQuotaProviderKind.GeminiWeb or AiQuotaProviderKind.AntigravityWeb or AiQuotaProviderKind.StitchWeb
            => AccountService.Google,
        AiQuotaProviderKind.WorkBuddy => AccountService.WorkBuddy,
        AiQuotaProviderKind.DeepSeekWeb => AccountService.DeepSeekWeb,
        _ => AccountService.OpenCodeGo,
    };

    /// <summary>把非 Google 服务换回来源枚举；Google 不是单一来源，调用方需先分流。</summary>
    private static AiQuotaProviderKind ToKind(AccountService service) => service switch
    {
        AccountService.WorkBuddy => AiQuotaProviderKind.WorkBuddy,
        AccountService.DeepSeekWeb => AiQuotaProviderKind.DeepSeekWeb,
        _ => AiQuotaProviderKind.OpenCodeGo,
    };

    /// <summary>下拉框里的服务名。Google 系三个子服务由下方「勾选接入范围」逐条列出，这里只写账号本身。</summary>
    private static string ServiceNameOf(AccountService service) => service switch
    {
        AccountService.Google => "Google 账号",
        AccountService.OpenCodeGo => "OpenCode Go",
        AccountService.WorkBuddy => "WorkBuddy",
        _ => "DeepSeek",
    };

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

    private static string DescriptionOf(AccountService service) => service switch
    {
        AccountService.Google => "统一读取该 Google 账号下已勾选服务的额度",
        AccountService.OpenCodeGo => "用个人 API Key 读取滚动、每周与每月额度，不需要浏览器。",
        AccountService.WorkBuddy => "读取 WorkBuddy 网页的积分余额与赠分状态。",
        _ => "读取 DeepSeek 网页的账户余额与时段用量。",
    };

    /// <summary>第 1 步里补的那句站点条件：只对有两个入口或令牌藏得深的来源补充说明。</summary>
    private static string SiteHintOf(AccountService service) => service switch
    {
        AccountService.DeepSeekWeb => "（需访问过一次 platform.deepseek.com）",
        _ => string.Empty,
    };

    /// <summary>「打开站点登录」的目标地址：Google 走统一登录页，其余用真实登录与用量页（主域一律用 .cn）。</summary>
    private static string SiteUrlOf(AccountService service) => service switch
    {
        AccountService.Google => GoogleSignInUrl,
        AccountService.WorkBuddy => "https://www.workbuddy.cn/profile/plans-usage#usage-detail",
        _ => "https://platform.deepseek.com/usage",
    };
}
