using System.IO;
using System.Windows;
using Pawland.App.Shell;
using Pawland.Core.Capsules;
using Pawland.Core.Security;
using Pawland.Core.Settings;
using Pawland.Native.Windowing;

namespace Pawland.App.SettingsUi;

/// <summary>
/// 编辑直连 API 账号弹窗
/// </summary>
internal sealed partial class EditApiAccountDialog : Window
{
    private readonly SettingsSession _session;
    private readonly QuotaEntryKey _entryKey;

    private bool _saving;

    public EditApiAccountDialog(SettingsSession session, QuotaEntryKey entryKey)
    {
        ArgumentNullException.ThrowIfNull(session);

        InitializeComponent();

        _session = session;
        _entryKey = QuotaEntryKey.Create(entryKey.AccountId, entryKey.Provider);

        ServiceNameText.Text = AiQuotaSettingsText.ProviderName(_entryKey.Provider);
        QuotaAccountConfig? account = _session.Settings.Island.AiQuota.FindAccountForEntry(_entryKey);
        AliasBox.Text = account?.Label ?? string.Empty;
    }

    /// <summary>
    /// 本次保存是否更新了 API Key
    /// </summary>
    public bool KeyUpdated { get; private set; }

    protected override void OnClosed(EventArgs e)
    {
        ApiKeyBox.Clear();

        base.OnClosed(e);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        WindowMaterial.ApplyBackdrop(this, SystemBackdropType.MainWindow);
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (_saving)
        {
            return;
        }

        AiQuotaSettings quota = _session.Settings.Island.AiQuota;
        QuotaAccountConfig? account = quota.FindAccountForEntry(_entryKey);
        if (account is null)
        {
            ShowStatus("未找到该账号配置，可能已被移除。");
            return;
        }

        string previousLabel = account.Label;
        string secretSlot = SecretSlots.OpenCodeGoApiKeyFor(_entryKey.AccountId);
        string? previousKey = null;
        bool secretUpdated = false;
        ISecretStore? secrets = _session.Composition?.Secrets;

        string newKey = ApiKeyBox.Password.Trim();
        if (newKey.Length > 0)
        {
            if (secrets is null)
            {
                ShowStatus("当前无法访问安全存储，无法保存 API Key。");
                return;
            }

            try
            {
                previousKey = secrets.ReadString(secretSlot);
                secrets.WriteString(secretSlot, newKey);
                secretUpdated = true;
                KeyUpdated = true;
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

        List<QuotaProviderBinding> providers =
        [
            .. account.Providers
                .Where(item => item is not null)
                .Select(item => new QuotaProviderBinding { Provider = item.Provider, Enabled = item.Enabled }),
        ];

        quota.AddOrUpdateAccount(new QuotaAccountConfig
        {
            Id = account.Id,
            Family = account.Family,
            Label = AliasBox.Text,
            Providers = providers,
        });

        string? error = _session.SaveAndApply();
        if (!string.IsNullOrEmpty(error))
        {
            quota.AddOrUpdateAccount(new QuotaAccountConfig
            {
                Id = account.Id,
                Family = account.Family,
                Label = previousLabel,
                Providers = providers,
            });

            if (secretUpdated && secrets is not null)
            {
                try
                {
                    if (previousKey is null)
                    {
                        secrets.Delete(secretSlot);
                    }
                    else
                    {
                        secrets.WriteString(secretSlot, previousKey);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    // 回滚失败时不覆盖原保存配置错误。
                }

                KeyUpdated = false;
            }

            ShowStatus(error);
            return;
        }

        _saving = true;
        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        ApiKeyBox.Clear();
        DialogResult = false;
    }

    private void ShowStatus(string text)
    {
        StatusText.Text = text;
        StatusText.Visibility = Visibility.Visible;
    }
}
