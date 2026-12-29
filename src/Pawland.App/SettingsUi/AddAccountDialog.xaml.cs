using System.IO;
using System.Windows;
using System.Windows.Controls;
using Pawland.App.Diagnostics;
using Pawland.App.Shell;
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
    private static readonly IReadOnlyList<AccountService> ServiceOrder =
    [
        AccountService.OpenCodeGo,
        AccountService.Google,
        AccountService.WorkBuddy,
        AccountService.DeepSeekWeb,
    ];

    private readonly SettingsSession _session;

    private bool _loading = true;
    private bool _saving;
    private bool _closed;

    public AddAccountDialog(SettingsSession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        InitializeComponent();

        _session = session;

        FillServiceBox();
        SelectService(AccountService.OpenCodeGo);

        UpdateServiceState();
        _loading = false;

        _session.Updated += OnSessionUpdated;
    }

    /// <summary>
    /// 本次保存新接入的条目列表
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
        OpenCodeGo,
        Google,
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

        bool isApiService = service == AccountService.OpenCodeGo;

        AliasBox.Text = string.Empty;
        ApiKeyBox.Clear();
        ClearStatus();

        ApiPanel.Visibility = isApiService ? Visibility.Visible : Visibility.Collapsed;
        KeyActions.Visibility = isApiService ? Visibility.Visible : Visibility.Collapsed;
        WebPanel.Visibility = isApiService ? Visibility.Collapsed : Visibility.Visible;
        WebActions.Visibility = isApiService ? Visibility.Collapsed : Visibility.Visible;

        if (!isApiService)
        {
            UpdatePairState();
        }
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

        UpdateServiceState();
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
            ShowStatus("本地桥接服务未运行，无法生成配对页；请检查端口是否被占用后重试。");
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

    private void OnOpenWebSettingsClick(object sender, RoutedEventArgs e)
    {
        if (_saving)
        {
            return;
        }

        Uri? uri = _session.Coordinator?.BridgeSettingsUri;

        if (uri is null)
        {
            ShowStatus("本地桥接服务未运行，无法打开浏览器配置页；请检查端口是否被占用后重试。");
            return;
        }

        if (!SettingsSession.TryOpenUrl(uri.AbsoluteUri))
        {
            ShowStatus($"无法自动打开浏览器，请手动访问 {uri.AbsoluteUri}。");
            return;
        }

        AddedEntries = [];
        _saving = true;
        DialogResult = true;
    }

    private void OnSaveKeyClick(object sender, RoutedEventArgs e)
    {
        if (_saving || SelectedService != AccountService.OpenCodeGo)
        {
            return;
        }

        string key = ApiKeyBox.Password.Trim();
        if (key.Length == 0)
        {
            ShowStatus("请输入 OpenCode Go 的个人 API Key。");
            return;
        }

        if (_session.Composition is not { } composition)
        {
            ShowStatus("当前无法访问安全存储，无法保存 API Key。");
            return;
        }

        AiQuotaSettings quota = _session.Settings.Island.AiQuota;
        string accountId = quota.CreateAccountId();
        string secretSlot = SecretSlots.OpenCodeGoApiKeyFor(accountId);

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

        var account = new QuotaAccountConfig
        {
            Id = accountId,
            Family = QuotaAccountFamily.OpenCodeGo,
            Label = AliasBox.Text,
            Providers = [new QuotaProviderBinding { Provider = AiQuotaProviderKind.OpenCodeGo, Enabled = true }],
        };
        quota.AddOrUpdateAccount(account);

        string? error = _session.SaveAndApply();
        if (!string.IsNullOrEmpty(error))
        {
            quota.RemoveAccount(QuotaAccountFamily.OpenCodeGo, accountId);
            try
            {
                composition.Secrets.Delete(secretSlot);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                // 回滚失败时不覆盖原配置保存错误。
            }

            ShowStatus(error);
            return;
        }

        AddedEntries = [QuotaEntryKey.Create(accountId, AiQuotaProviderKind.OpenCodeGo)];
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

    private static string ServiceNameOf(AccountService service) => service switch
    {
        AccountService.OpenCodeGo => "OpenCode Go",
        AccountService.Google => "Google 账号",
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
}
