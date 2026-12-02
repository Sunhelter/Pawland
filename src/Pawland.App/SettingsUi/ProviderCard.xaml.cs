using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Pawland.App.Capsules;
using Pawland.Core.AiQuota;
using Pawland.Core.Capsules;
using Pawland.Core.Security;
using Pawland.Core.Settings;

namespace Pawland.App.SettingsUi;

/// <summary>
/// 「AI 额度采集」页里的单个来源卡片（ADR-0006、ADR-0007）。
/// </summary>
/// <remarks>
/// <para>额度百分比类来源用原生横向进度条展示每个窗口的剩余比例与重置倒计时；
/// 余额 / 积分类来源直接展示账户余额与时段用量，不画进度条（灵动岛的双环才是额度主视图）。</para>
/// <para>凭据区只显示状态：OpenCode Go 显示「已配置 / 未配置」，四个网页源显示会话保存时刻，
/// 任何密钥与 Cookie 都不会回到界面。</para>
/// </remarks>
internal sealed partial class ProviderCard : UserControl
{
    private readonly SettingsSession _session;
    private readonly AiQuotaProviderKind _kind;

    private bool _loading = true;
    private bool _refreshing;

    /// <param name="kind">来源标识。</param>
    /// <param name="title">界面展示的官方名称。</param>
    /// <param name="session">设置会话，提供配置、凭据与单源刷新入口。</param>
    public ProviderCard(AiQuotaProviderKind kind, string title, SettingsSession session)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(session);

        InitializeComponent();

        _kind = kind;
        _session = session;

        NameText.Text = title;
        IconPath.Data = Geometry.Parse(ProviderIcons.Of(kind));
        ModeText.Text = CapsuleSummary.IsBalanceProvider(kind) ? "余额 / 积分模式" : "额度百分比模式";

        bool usesApiKey = kind == AiQuotaProviderKind.OpenCodeGo;
        ApiKeyPanel.Visibility = usesApiKey ? Visibility.Visible : Visibility.Collapsed;
        SessionPanel.Visibility = usesApiKey ? Visibility.Collapsed : Visibility.Visible;

        ActionButton.Content = usesApiKey ? "立即刷新" : "从浏览器连接";
        ActionHintText.Text = usesApiKey
            ? "用已保存的 API Key 查询额度，不需要浏览器。"
            : "首次接入需要浏览器开着远程调试并登录额度页；之后后台只用已保存的会话。";

        Refresh();
        _loading = false;
    }

    /// <summary>按当前配置与最新快照重绘卡片。</summary>
    public void Refresh()
    {
        bool wasLoading = _loading;
        _loading = true;

        AiQuotaSettings quota = _session.Settings.Island.AiQuota;
        bool enabled = quota.IsProviderEnabled(_kind);
        EnableCheck.IsChecked = enabled;

        AiQuotaSnapshot? snapshot = FindSnapshot();

        UpdatedText.Text = AiQuotaSettingsText.FormatSnapshotTime(snapshot);
        StatusText.Text = enabled
            ? AiQuotaSettingsText.FormatSnapshotStatus(snapshot)
            : "已停用：不参与后台轮询，也不会出现在收起态轮播里。";

        BuildQuotaRows(snapshot);
        UpdateCredentialState();
        UpdateActionState();

        _loading = wasLoading;
    }

    /// <summary>解绑并清空密码框，窗口关闭时调用。</summary>
    public void Detach()
    {
        ApiKeyBox.Clear();
        QuotaPanel.Children.Clear();
    }

    private AiQuotaSnapshot? FindSnapshot()
    {
        if (_session.Coordinator is not { } coordinator)
        {
            return null;
        }

        foreach (AiQuotaSnapshot snapshot in coordinator.CurrentSnapshots)
        {
            if (snapshot.Provider == _kind)
            {
                return snapshot;
            }
        }

        return null;
    }

    private void BuildQuotaRows(AiQuotaSnapshot? snapshot)
    {
        QuotaPanel.Children.Clear();

        if (snapshot is null || snapshot.Windows.Count == 0)
        {
            return;
        }

        foreach (QuotaWindow window in snapshot.Windows)
        {
            if (window is null)
            {
                continue;
            }

            if (AiQuotaSettingsText.IsProgressWindow(window))
            {
                QuotaPanel.Children.Add(BuildProgressRow(window));
                continue;
            }

            if (window.RemainingAmount is double)
            {
                QuotaPanel.Children.Add(BuildValueRow(window));
            }
        }
    }

    /// <summary>百分比窗口：标签（含分组）+ 横向进度条 + 数值与倒计时。</summary>
    /// <param name="window">额度窗口。</param>
    private static Grid BuildProgressRow(QuotaWindow window)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var label = new TextBlock
        {
            Text = BuildWindowLabel(window),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        Grid.SetColumn(label, 0);

        var bar = new ProgressBar
        {
            Value = AiQuotaSettingsText.ProgressValue(window),
            Minimum = 0,
            Maximum = 100,
            Height = 6,
            Margin = new Thickness(8, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        bar.SetResourceReference(ProgressBar.ForegroundProperty, "AccentFillColorDefaultBrush");
        bar.SetResourceReference(ProgressBar.BackgroundProperty, "ControlFillColorDefaultBrush");
        Grid.SetColumn(bar, 1);

        var detail = new TextBlock
        {
            Text = AiQuotaSettingsText.FormatWindowDetail(window, DateTimeOffset.Now),
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Typography = { NumeralAlignment = FontNumeralAlignment.Tabular },
        };
        detail.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        Grid.SetColumn(detail, 2);

        grid.Children.Add(label);
        grid.Children.Add(bar);
        grid.Children.Add(detail);
        return grid;
    }

    /// <summary>数值窗口：标签 + 余额 / 积分，用于余额类来源的时段用量。</summary>
    /// <param name="window">额度窗口。</param>
    private static Grid BuildValueRow(QuotaWindow window)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var label = new TextBlock
        {
            Text = BuildWindowLabel(window),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        Grid.SetColumn(label, 0);

        var value = new TextBlock
        {
            Text = AiQuotaSettingsText.FormatWindowDetail(window, DateTimeOffset.Now),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Typography = { NumeralAlignment = FontNumeralAlignment.Tabular },
        };
        value.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        Grid.SetColumn(value, 1);

        grid.Children.Add(label);
        grid.Children.Add(value);
        return grid;
    }

    /// <summary>窗口标签带上分组名，避免同一来源下多个模型组的窗口互相混淆。</summary>
    /// <param name="window">额度窗口。</param>
    private static string BuildWindowLabel(QuotaWindow window)
    {
        string label = string.IsNullOrWhiteSpace(window.Label) ? "额度" : window.Label;

        return string.IsNullOrWhiteSpace(window.Group)
            ? label
            : string.Concat(window.Group, " · ", label);
    }

    private void UpdateCredentialState()
    {
        if (_session.Composition is not { } composition)
        {
            KeyStateText.Text = "本次会话未装载凭据存储。";
            SessionStateText.Text = "本次会话未装载凭据存储。";
            DisconnectButton.IsEnabled = false;
            return;
        }

        if (_kind == AiQuotaProviderKind.OpenCodeGo)
        {
            KeyStateText.Text = AiQuotaSettingsText.FormatApiKeyState(HasSavedKey(composition.Secrets));
            return;
        }

        AiQuotaSessionState state = AiQuotaSessionMetadata.ReadState(composition.Secrets, _kind);
        SessionStateText.Text = AiQuotaSettingsText.FormatSessionState(state);
        DisconnectButton.IsEnabled = state.HasSession && !_refreshing;
    }

    private void UpdateActionState()
    {
        bool enabled = _session.Settings.Island.AiQuota.IsProviderEnabled(_kind);

        ActionButton.IsEnabled = enabled && !_refreshing && _session.Coordinator is not null;
        ActionButton.Content = _refreshing
            ? "刷新中…"
            : _kind == AiQuotaProviderKind.OpenCodeGo ? "立即刷新" : "从浏览器连接";
    }

    private static bool HasSavedKey(ISecretStore store)
    {
        try
        {
            return !string.IsNullOrWhiteSpace(store.ReadString(SecretSlots.OpenCodeGoApiKey));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return false;
        }
    }

    private void OnEnableChanged(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        _session.Settings.Island.AiQuota.SetProviderEnabled(_kind, EnableCheck.IsChecked == true);
        ShowSaveError(_session.SaveAndApply());
        Refresh();
    }

    private void OnSaveKeyClick(object sender, RoutedEventArgs e)
    {
        if (_session.Composition is not { } composition)
        {
            return;
        }

        string key = ApiKeyBox.Password.Trim();
        if (key.Length == 0)
        {
            StatusText.Text = "请先输入个人 API Key。";
            return;
        }

        try
        {
            composition.Secrets.WriteString(SecretSlots.OpenCodeGoApiKey, key);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            StatusText.Text = $"保存失败：{ex.Message}";
            return;
        }
        finally
        {
            ApiKeyBox.Clear();
        }

        UpdateCredentialState();
        StatusText.Text = "API Key 已加密保存，可点「立即刷新」验证。";
    }

    private void OnClearKeyClick(object sender, RoutedEventArgs e)
    {
        if (_session.Composition is not { } composition)
        {
            return;
        }

        try
        {
            composition.Secrets.Delete(SecretSlots.OpenCodeGoApiKey);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            StatusText.Text = $"清除失败：{ex.Message}";
            return;
        }

        ApiKeyBox.Clear();
        UpdateCredentialState();
        StatusText.Text = "已清除 OpenCode Go 的 API Key。";
    }

    private void OnDisconnectClick(object sender, RoutedEventArgs e)
    {
        if (_session.Composition is not { } composition)
        {
            return;
        }

        bool cleared = AiQuotaSessionMetadata.ClearSession(composition.Secrets, _kind);
        UpdateCredentialState();
        StatusText.Text = cleared
            ? "已断开浏览器会话：下次需要重新连一次浏览器。"
            : "没有可清除的会话，当前已是未连接状态。";
    }

    private async void OnActionClick(object sender, RoutedEventArgs e)
    {
        if (_session.Coordinator is not { } coordinator || _refreshing)
        {
            return;
        }

        _refreshing = true;
        UpdateActionState();
        StatusText.Text = _kind == AiQuotaProviderKind.OpenCodeGo
            ? "正在用已保存的 Key 查询额度…"
            : "正在连接浏览器并采集，首次可能需要在浏览器里确认授权…";

        try
        {
            await coordinator.RefreshProviderAsync(_kind, _session.Token);
        }
        catch (OperationCanceledException)
        {
            // 窗口关闭时的正常取消。
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!_session.IsClosed)
            {
                StatusText.Text = $"刷新失败：{ex.Message}";
            }
        }
        finally
        {
            _refreshing = false;

            if (!_session.IsClosed)
            {
                Refresh();
            }
        }
    }

    private void ShowSaveError(string? error)
    {
        if (!string.IsNullOrEmpty(error))
        {
            StatusText.Text = error;
        }
    }
}
