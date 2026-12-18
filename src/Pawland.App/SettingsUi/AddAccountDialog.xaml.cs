using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Pawland.App.Capsules;
using Pawland.App.Diagnostics;
using Pawland.App.Shell;
using Pawland.Core.AiQuota.Bridge;
using Pawland.Core.Capsules;
using Pawland.Core.Security;
using Pawland.Core.Settings;
using Pawland.Native.Windowing;

namespace Pawland.App.SettingsUi;

/// <summary>
/// 添加模型用量账号弹窗
/// </summary>
internal sealed partial class AddAccountDialog : Window
{
    private const string GoogleSignInUrl = "https://accounts.google.com";
    private const string ManualBindingTag = "manual";
    private const int MinLoginOrder = 1;
    private const int MaxLoginOrder = 20;

    private static readonly IReadOnlyList<AccountService> ServiceOrder =
    [
        AccountService.Google,
        AccountService.OpenCodeGo,
        AccountService.WorkBuddy,
        AccountService.DeepSeekWeb,
    ];

    private readonly SettingsSession _session;

    private string _discoveredSignature = string.Empty;
    private bool _loading = true;
    private bool _saving;
    private bool _closed;

    public AddAccountDialog(SettingsSession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        InitializeComponent();

        _session = session;
        GoogleLoginOrderBox.Minimum = MinLoginOrder;
        GoogleLoginOrderBox.Maximum = MaxLoginOrder;

        LoadScopeIcons();
        FillServiceBox();
        SelectService(AccountService.Google);

        UpdateServiceState();
        _loading = false;

        _session.Updated += OnSessionUpdated;
        UpdatePairState();
    }

    /// <summary>
    /// 本次保存新接入或重新启用的条目列表
    /// </summary>
    public IReadOnlyList<QuotaEntryKey> AddedEntries { get; private set; } = [];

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

    private sealed record DiscoveredBindingTag(int AuthUserIndex, string Email, string? AvatarUrl);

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
            ? "浏览器同步客户端已配对，保存后将按勾选范围自动同步"
            : "浏览器同步客户端已配对，保存后将自动加入同步队列";

        if (isGoogle)
        {
            AliasBox.Text = string.Empty;
            LoadGoogleBindingState();
            LoadScopeState();
        }
        else if (usesKey)
        {
            AliasBox.Text = string.Empty;
        }
        else
        {
            AliasBox.Text = quota.GetAccountLabel(ToKind(service));
        }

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

        if (SelectedService is AccountService service)
        {
            UiInteractionLogger.LogInput("AddAccountDialog", "ServiceBox", $"service={service}");
        }

        ClearStatus();
        UpdateServiceState();
    }

    private void OnGoogleBindingChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        string detail = GoogleBindingBox.SelectedItem switch
        {
            ComboBoxItem { Tag: DiscoveredBindingTag discovered } => string.Create(
                CultureInfo.InvariantCulture,
                $"index={GoogleBindingBox.SelectedIndex} order={discovered.AuthUserIndex + 1}"),
            ComboBoxItem { Tag: string tag } when string.Equals(tag, ManualBindingTag, StringComparison.Ordinal) => string.Create(
                CultureInfo.InvariantCulture,
                $"index={GoogleBindingBox.SelectedIndex} mode=custom"),
            _ => string.Create(CultureInfo.InvariantCulture, $"index={GoogleBindingBox.SelectedIndex}"),
        };
        UiInteractionLogger.LogInput("AddAccountDialog", "GoogleBindingBox", detail);

        SyncManualBindingVisibility();
    }

    private void OnGoogleLoginOrderCommitted(object? sender, EventArgs e)
    {
        if (_loading)
        {
            return;
        }

        int order = ReadLoginOrder();
        GoogleLoginOrderBox.Text = order.ToString(CultureInfo.InvariantCulture);
        UiInteractionLogger.LogInput(
            "AddAccountDialog",
            "GoogleLoginOrderBox",
            string.Create(CultureInfo.InvariantCulture, $"order={order}"));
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
        if (_closed)
        {
            return;
        }

        UpdatePairState();

        if (SelectedService == AccountService.Google
            && !GoogleEmailBox.IsKeyboardFocusWithin
            && !GoogleLoginOrderBox.IsKeyboardFocusWithin)
        {
            IReadOnlyList<QuotaBridgeDiscoveredGoogleAccount> discovered = _session.Coordinator?.DiscoveredGoogleAccounts ?? [];
            string signature = BuildDiscoveredSignature(discovered);

            if (!string.Equals(signature, _discoveredSignature, StringComparison.Ordinal))
            {
                LoadGoogleBindingState();
            }
        }
    }

    private void OnGetExtensionClick(object sender, RoutedEventArgs e)
    {
        ShowStatus(SettingsSession.TryOpenUrl(QuotaDetailRows.ExtensionGuideUrl)
            ? "已用默认浏览器打开浏览器同步扩展说明页，安装后返回此处点击「一键配对」。"
            : $"无法自动打开浏览器，请手动访问 {QuotaDetailRows.ExtensionGuideUrl}。");
    }

    private void OnInstallScriptClick(object sender, RoutedEventArgs e)
    {
        ShowStatus(SettingsSession.TryOpenUrl(QuotaDetailRows.ScriptInstallUrl)
            ? "已用默认浏览器打开脚本安装页，安装后返回此处点击「一键配对」。"
            : $"无法自动打开浏览器，请手动访问 {QuotaDetailRows.ScriptInstallUrl}。");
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

        ShowStatus("已打开配对页，浏览器同步扩展或篡改猴脚本会自动读取配对码完成配对。");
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
            : $"无法自动打开浏览器，请手动访问 {url}。");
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
            : $"无法自动打开浏览器，请手动访问 {url}。");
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

        AiQuotaProviderKind kind = ToKind(service);
        CommitSingleAccount(AiQuotaSettings.FamilyOf(kind), QuotaEntryKey.DefaultAccountId, kind);
    }

    private void SaveGoogleScopes()
    {
        if (!IsAnyScopeChecked())
        {
            ShowStatus("请至少勾选一项已开通的 Google 服务。");
            return;
        }

        AiQuotaSettings quota = _session.Settings.Island.AiQuota;
        (string? googleEmail, int? googleAuthUser, string? googleAvatarUrl) = ResolveGoogleBinding();

        // 若所选邮箱已接入，合并新增子服务到同一账号下，避免重复账号记录。
        QuotaAccountConfig? existing = FindExistingGoogleAccountByEmail(quota, googleEmail);
        string targetId = existing is not null
            ? QuotaEntryKey.NormalizeAccountId(existing.Id)
            : quota.GetAccounts(QuotaAccountFamily.Google).Count == 0
                ? QuotaEntryKey.DefaultAccountId
                : quota.CreateAccountId();

        var bindings = new List<QuotaProviderBinding>(AiQuotaSettingsText.GoogleProviders.Count);
        var added = new List<QuotaEntryKey>(AiQuotaSettingsText.GoogleProviders.Count);

        foreach (AiQuotaProviderKind kind in AiQuotaSettingsText.GoogleProviders)
        {
            QuotaEntryKey key = QuotaEntryKey.Create(targetId, kind);
            bool wanted = IsScopeChecked(kind);
            QuotaProviderBinding? existingBinding = existing?.Providers.Find(item => item is not null && item.Provider == kind);

            if (wanted)
            {
                bindings.Add(new QuotaProviderBinding { Provider = kind, Enabled = true });

                if (existingBinding is null || !existingBinding.Enabled)
                {
                    added.Add(key);
                }

                continue;
            }

            if (existingBinding is not null)
            {
                bindings.Add(new QuotaProviderBinding { Provider = kind, Enabled = existingBinding.Enabled });
            }
        }

        string label = !string.IsNullOrWhiteSpace(AliasBox.Text)
            ? AliasBox.Text
            : existing?.Label ?? string.Empty;

        var account = new QuotaAccountConfig
        {
            Id = targetId,
            Family = QuotaAccountFamily.Google,
            Label = label,
            GoogleEmail = googleEmail ?? existing?.GoogleEmail,
            GoogleAuthUser = googleAuthUser ?? existing?.GoogleAuthUser,
            AvatarUrl = googleAvatarUrl ?? existing?.AvatarUrl,
            Providers = bindings,
        };
        quota.AddOrUpdateAccount(account);

        string? error = _session.SaveAndApply();
        if (!string.IsNullOrEmpty(error))
        {
            ShowStatus(error);
            return;
        }

        AddedEntries = added;
        _saving = true;
        DialogResult = true;
    }

    private void OnSaveKeyClick(object sender, RoutedEventArgs e)
    {
        if (_saving || SelectedService is not AccountService service)
        {
            return;
        }

        AiQuotaSettings quota = _session.Settings.Island.AiQuota;
        string accountId = quota.GetAccounts(QuotaAccountFamily.OpenCodeGo).Count == 0
            ? QuotaEntryKey.DefaultAccountId
            : quota.CreateAccountId();
        string secretSlot = SecretSlots.OpenCodeGoApiKeyFor(accountId);
        string key = ApiKeyBox.Password.Trim();

        if (key.Length == 0 && !_session.HasSavedSecret(secretSlot))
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
                composition.Secrets.WriteString(secretSlot, key);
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

        CommitSingleAccount(QuotaAccountFamily.OpenCodeGo, accountId, ToKind(service));
    }

    private void CommitSingleAccount(QuotaAccountFamily family, string accountId, AiQuotaProviderKind kind)
    {
        AiQuotaSettings quota = _session.Settings.Island.AiQuota;
        var account = new QuotaAccountConfig
        {
            Id = accountId,
            Family = family,
            Label = AliasBox.Text,
            Providers = [new QuotaProviderBinding { Provider = kind, Enabled = true }],
        };
        quota.AddOrUpdateAccount(account);

        string? error = _session.SaveAndApply();
        if (!string.IsNullOrEmpty(error))
        {
            ShowStatus(error);
            return;
        }

        AddedEntries = [QuotaEntryKey.Create(accountId, kind)];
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

    private void LoadGoogleBindingState()
    {
        bool wasLoading = _loading;
        _loading = true;

        AiQuotaSettings quota = _session.Settings.Island.AiQuota;
        IReadOnlyList<QuotaAccountConfig> existingGoogleAccounts = quota.GetAccounts(QuotaAccountFamily.Google);
        IReadOnlyList<QuotaBridgeDiscoveredGoogleAccount> discovered = _session.Coordinator?.DiscoveredGoogleAccounts ?? [];
        _discoveredSignature = BuildDiscoveredSignature(discovered);

        var boundEmails = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (QuotaAccountConfig existing in existingGoogleAccounts)
        {
            if (!string.IsNullOrWhiteSpace(existing.GoogleEmail))
            {
                boundEmails.Add(existing.GoogleEmail.Trim());
            }
        }

        GoogleBindingBox.Items.Clear();
        int nextOrder = FindNextUnusedLoginOrder(existingGoogleAccounts);

        if (discovered.Count > 0)
        {
            GoogleBindingBox.Visibility = Visibility.Visible;
            GoogleBindingHintText.Text = "已检测到浏览器登录账号，可直接点选绑定";

            ComboBoxItem? firstUnboundItem = null;

            foreach (QuotaBridgeDiscoveredGoogleAccount candidate in discovered)
            {
                bool alreadyBound = !string.IsNullOrWhiteSpace(candidate.Email)
                    && boundEmails.Contains(candidate.Email.Trim());
                string content = FormatDiscoveredOption(candidate, alreadyBound);
                var item = new ComboBoxItem
                {
                    Content = content,
                    Tag = new DiscoveredBindingTag(
                        candidate.AuthUserIndex,
                        candidate.Email,
                        QuotaAccountConfig.NormalizeAvatarUrl(candidate.AvatarUrl)),
                };
                GoogleBindingBox.Items.Add(item);

                if (firstUnboundItem is null && !alreadyBound)
                {
                    firstUnboundItem = item;
                }
            }

            var manualItem = new ComboBoxItem
            {
                Content = "手动指定登录顺序与邮箱",
                Tag = ManualBindingTag,
            };
            GoogleBindingBox.Items.Add(manualItem);

            GoogleBindingBox.SelectedItem = firstUnboundItem ?? GoogleBindingBox.Items[0];
        }
        else
        {
            GoogleBindingBox.Visibility = Visibility.Collapsed;
            GoogleBindingHintText.Text = "未检测到浏览器账号列表，可手动指定登录顺序与邮箱";
        }

        GoogleLoginOrderBox.Text = nextOrder.ToString(CultureInfo.InvariantCulture);
        GoogleEmailBox.Text = string.Empty;

        SyncManualBindingVisibility();
        _loading = wasLoading;
    }

    private void SyncManualBindingVisibility()
    {
        bool showManual = GoogleBindingBox.Visibility != Visibility.Visible
            || GoogleBindingBox.SelectedItem is ComboBoxItem { Tag: string tag }
                && string.Equals(tag, ManualBindingTag, StringComparison.Ordinal);

        ManualGoogleBindingPanel.Visibility = showManual ? Visibility.Visible : Visibility.Collapsed;
    }

    private (string? Email, int? AuthUser, string? AvatarUrl) ResolveGoogleBinding()
    {
        if (GoogleBindingBox.Visibility == Visibility.Visible
            && GoogleBindingBox.SelectedItem is ComboBoxItem { Tag: DiscoveredBindingTag discovered })
        {
            string? discoveredEmail = string.IsNullOrWhiteSpace(discovered.Email)
                ? null
                : discovered.Email.Trim();
            return (discoveredEmail, discovered.AuthUserIndex, discovered.AvatarUrl);
        }

        string? email = string.IsNullOrWhiteSpace(GoogleEmailBox.Text) ? null : GoogleEmailBox.Text.Trim();
        int authUser = ReadLoginOrder() - 1;
        string? matchedAvatar = FindDiscoveredAvatarByEmail(email);

        return (email, authUser, matchedAvatar);
    }

    private int ReadLoginOrder()
    {
        if (int.TryParse(GoogleLoginOrderBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int parsed))
        {
            return Math.Clamp(parsed, MinLoginOrder, MaxLoginOrder);
        }

        return MinLoginOrder;
    }

    private string? FindDiscoveredAvatarByEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return null;
        }

        IReadOnlyList<QuotaBridgeDiscoveredGoogleAccount> discovered = _session.Coordinator?.DiscoveredGoogleAccounts ?? [];
        foreach (QuotaBridgeDiscoveredGoogleAccount candidate in discovered)
        {
            if (!string.IsNullOrWhiteSpace(candidate.Email)
                && string.Equals(candidate.Email.Trim(), email.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return QuotaAccountConfig.NormalizeAvatarUrl(candidate.AvatarUrl);
            }
        }

        return null;
    }

    private static QuotaAccountConfig? FindExistingGoogleAccountByEmail(AiQuotaSettings quota, string? email)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return null;
        }

        string target = email.Trim();
        foreach (QuotaAccountConfig account in quota.GetAccounts(QuotaAccountFamily.Google))
        {
            if (!string.IsNullOrWhiteSpace(account.GoogleEmail)
                && string.Equals(account.GoogleEmail.Trim(), target, StringComparison.OrdinalIgnoreCase))
            {
                return account;
            }
        }

        return null;
    }

    private static int FindNextUnusedLoginOrder(IReadOnlyList<QuotaAccountConfig> existingGoogleAccounts)
    {
        var usedOrders = new HashSet<int>();
        foreach (QuotaAccountConfig account in existingGoogleAccounts)
        {
            usedOrders.Add((account.GoogleAuthUser ?? 0) + 1);
        }

        for (int order = MinLoginOrder; order <= MaxLoginOrder; order++)
        {
            if (!usedOrders.Contains(order))
            {
                return order;
            }
        }

        return MinLoginOrder;
    }

    private static string FormatDiscoveredOption(QuotaBridgeDiscoveredGoogleAccount candidate, bool alreadyBound)
    {
        string email = candidate.Email?.Trim() ?? string.Empty;
        string displayName = candidate.DisplayName?.Trim() ?? string.Empty;

        string baseText;
        if (email.Length > 0 && displayName.Length > 0 && !string.Equals(email, displayName, StringComparison.OrdinalIgnoreCase))
        {
            baseText = string.Concat(email, "（", displayName, "）");
        }
        else if (email.Length > 0)
        {
            baseText = email;
        }
        else if (displayName.Length > 0)
        {
            baseText = displayName;
        }
        else
        {
            baseText = string.Create(CultureInfo.InvariantCulture, $"登录顺序 {candidate.AuthUserIndex + 1}");
        }

        return alreadyBound ? string.Concat(baseText, "（已接入）") : baseText;
    }

    private static string BuildDiscoveredSignature(IReadOnlyList<QuotaBridgeDiscoveredGoogleAccount> accounts)
    {
        if (accounts.Count == 0)
        {
            return string.Empty;
        }

        var builder = new StringBuilder(accounts.Count * 32);
        foreach (QuotaBridgeDiscoveredGoogleAccount account in accounts)
        {
            builder.Append(account.AuthUserIndex)
                .Append(':')
                .Append(account.Email)
                .Append(':')
                .Append(account.DisplayName)
                .Append(':')
                .Append(account.AvatarUrl ?? string.Empty)
                .Append('|');
        }

        return builder.ToString();
    }

    private void LoadScopeState()
    {
        bool wasLoading = _loading;
        _loading = true;

        foreach (AiQuotaProviderKind kind in AiQuotaSettingsText.GoogleProviders)
        {
            ScopeCheckBoxOf(kind).IsChecked = kind == AiQuotaProviderKind.GeminiWeb;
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
        AccountService.Google => "支持添加多个 Google 账号，统一读取各自已勾选服务的额度",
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
