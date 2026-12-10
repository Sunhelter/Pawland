using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Pawland.App.Capsules;
using Pawland.App.Shell;
using Pawland.Core.Capsules;
using Pawland.Core.Security;
using Pawland.Core.Settings;
using Pawland.Native.Windowing;

namespace Pawland.App.SettingsUi;

/// <summary>
/// 添加与管理模型用量账号弹窗
/// </summary>
internal sealed partial class AddAccountDialog : Window
{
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

    public AddAccountDialog(SettingsSession session)
        : this(session, googleScopeMode: false)
    {
    }

    public AddAccountDialog(SettingsSession session, bool googleScopeMode)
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
        }

        SelectService(AccountService.Google);

        UpdateServiceState();
        _loading = false;

        _session.Updated += OnSessionUpdated;

        UpdatePairState();
    }

    /// <summary>
    /// 本次保存新接入的来源列表
    /// </summary>
    public IReadOnlyList<AiQuotaProviderKind> AddedProviders { get; private set; } = [];

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _session.Updated -= OnSessionUpdated;
        ApiKeyBox.Clear();

        base.OnClosed(e);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        WindowMaterial.ApplyBackdrop(this, SystemBackdropType.MainWindow);
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);

        if (!_closed)
        {
            UpdatePairState();
        }
    }

    private enum AccountService
    {
        Google,
        OpenCodeGo,
        WorkBuddy,
        DeepSeekWeb,
    }

    private AccountService? SelectedService
        => SettingsWindow.TryParseTag(ServiceBox.SelectedItem, out AccountService service)
            ? service
            : null;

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

    private void OnScopeChanged(object sender, RoutedEventArgs e)
    {
        if (!_loading && IsAnyScopeChecked())
        {
            ClearStatus();
        }
    }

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

    private void OnSessionUpdated(object? sender, EventArgs e)
    {
        if (!_closed)
        {
            UpdatePairState();
        }
    }

    private void OnInstallScriptClick(object sender, RoutedEventArgs e)
    {
        ShowStatus(SettingsSession.TryOpenUrl(QuotaDetailRows.ScriptInstallUrl)
            ? "已用默认浏览器打开脚本安装页，安装后返回此处点击「一键配对」。"
            : $"无法自动打开浏览器，请手动访问 {QuotaDetailRows.ScriptInstallUrl}");
    }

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

        CommitSingleProvider(ToKind(service));
    }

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

                // 仅本次新接入或重新启用的子产品需要触发首刷。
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

        foreach (AiQuotaProviderKind kind in forgotten)
        {
            _session.Coordinator?.ForgetProvider(kind);
        }

        AddedProviders = added;
        _saving = true;
        DialogResult = true;
    }

    private void OnSaveKeyClick(object sender, RoutedEventArgs e)
    {
        if (_saving || SelectedService is not AccountService service)
        {
            return;
        }

        AiQuotaProviderKind kind = ToKind(service);
        string key = ApiKeyBox.Password.Trim();

        if (key.Length == 0 && !_session.HasSavedSecret(SecretSlots.OpenCodeGoApiKey))
        {
            ShowStatus("请先输入 OpenCode Go 的个人 API Key。");
            return;
        }

        if (key.Length > 0)
        {
            if (_session.Composition is not { } composition)
            {
                ShowStatus("当前无法访问安全存储，无法保存 API Key。");
                return;
            }

            try
            {
                composition.Secrets.WriteString(SecretSlots.OpenCodeGoApiKey, key);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                ShowStatus($"保存 API Key 失败：{ex.Message}");
                return;
            }
            finally
            {
                ApiKeyBox.Clear();
            }
        }

        CommitSingleProvider(kind);
    }

    private void CommitSingleProvider(AiQuotaProviderKind kind)
    {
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

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        ApiKeyBox.Clear();
        DialogResult = false;
    }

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

    private void SelectService(AccountService service)
    {
        if (!SettingsWindow.SelectComboItemByTag(ServiceBox, service) && ServiceBox.Items.Count > 0)
        {
            ServiceBox.SelectedIndex = 0;
        }
    }

    private void LoadScopeState()
    {
        AiQuotaSettings quota = _session.Settings.Island.AiQuota;
        bool wasLoading = _loading;

        _loading = true;

        bool anyAttached = quota.HasAnyAttachedGoogleProvider();

        foreach (AiQuotaProviderKind kind in AiQuotaSettingsText.GoogleProviders)
        {
            // 未接入过任何 Google 子服务时默认勾选 Gemini，确保弹窗可直接保存。
            ScopeCheckBoxOf(kind).IsChecked = anyAttached
                ? quota.IsProviderAttached(kind)
                : kind == AiQuotaProviderKind.GeminiWeb;
        }

        _loading = wasLoading;
    }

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

    private static AiQuotaProviderKind ToKind(AccountService service) => service switch
    {
        AccountService.WorkBuddy => AiQuotaProviderKind.WorkBuddy,
        AccountService.DeepSeekWeb => AiQuotaProviderKind.DeepSeekWeb,
        _ => AiQuotaProviderKind.OpenCodeGo,
    };

    private static string ServiceNameOf(AccountService service) => service switch
    {
        AccountService.Google => "Google 账号",
        AccountService.OpenCodeGo => "OpenCode Go",
        AccountService.WorkBuddy => "WorkBuddy",
        _ => "DeepSeek",
    };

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
        AccountService.OpenCodeGo => "使用个人 API Key 读取滚动、每周与每月额度，无需浏览器",
        AccountService.WorkBuddy => "读取 WorkBuddy 网页的积分余额与赠分状态",
        _ => "读取 DeepSeek 网页的账户余额与时段用量",
    };

    private static string SiteHintOf(AccountService service) => service switch
    {
        AccountService.DeepSeekWeb => "（需访问过一次 platform.deepseek.com）",
        _ => string.Empty,
    };

    private static string SiteUrlOf(AccountService service) => service switch
    {
        AccountService.Google => GoogleSignInUrl,
        AccountService.WorkBuddy => "https://www.workbuddy.cn/profile/plans-usage#usage-detail",
        _ => "https://platform.deepseek.com/usage",
    };
}
