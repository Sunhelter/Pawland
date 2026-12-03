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

namespace Pawland.App.SettingsUi;

/// <summary>
/// 「模型用量」页里的单个已接入来源卡片（ADR-0006、ADR-0007）。
/// </summary>
/// <remarks>
/// <para>额度百分比类来源用原生横向进度条展示每个窗口的已用比例、重置时间与倒计时；
/// 余额 / 积分类来源直接展示账户余额与时段用量，不画进度条（灵动岛的双环才是额度主视图）。</para>
/// <para>凭据区只给操作不给明文：OpenCode Go 只有「清空 Key」，四个网页源只有「断开会话」，
/// 点击后清空凭据并把该账号从列表里删掉；重新配置走「添加账号」弹窗。</para>
/// <para>标题行的开关只管是否参与更新：打开时正常轮询与手动刷新，关闭时停止请求，
/// 卡片保留并整体按过期样式呈现，不冒充最新数据。</para>
/// </remarks>
internal sealed partial class ProviderCard : UserControl
{
    /// <summary>停止更新后旧数据的不透明度：明显变淡，但仍可读。</summary>
    private const double PausedOpacity = 0.45;

    private readonly SettingsSession _session;
    private readonly AiQuotaProviderKind _kind;

    private bool _loading = true;
    private bool _refreshing;
    private bool _expanded;

    /// <param name="kind">来源类型。</param>
    /// <param name="title">界面展示的官方名称。</param>
    /// <param name="session">设置会话，提供配置、凭据与单源刷新入口。</param>
    public ProviderCard(AiQuotaProviderKind kind, string title, SettingsSession session)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(session);

        InitializeComponent();

        _kind = kind;
        _session = session;

        NameText.Text = BuildTitle(title);
        IconPath.Data = Geometry.Parse(ProviderIcons.Of(kind));
        CredentialButton.Content = kind == AiQuotaProviderKind.OpenCodeGo ? "清空 Key" : "断开会话";
        CredentialButton.ToolTip = kind == AiQuotaProviderKind.OpenCodeGo
            ? "清空已保存的 API Key，并把该账号从「已接入账号」里删除"
            : "清空已保存的浏览器会话，并把该账号从「已接入账号」里删除";

        ApplyExpanded();

        Refresh();
        _loading = false;
    }

    /// <summary>卡片上的开关被切换：打开即恢复参与更新，关闭即停止更新。</summary>
    internal event EventHandler? EnabledChanged;

    /// <summary>账号已被删除（凭据清空 + 从列表移除），页面据此移除卡片。</summary>
    internal event EventHandler? AccountRemoved;

    /// <summary>卡片对应的来源，供页面在移除时定位。</summary>
    internal AiQuotaProviderKind Kind => _kind;

    /// <summary>额度数值用的等宽字体：取应用资源，取不到时退回 Consolas。</summary>
    private static FontFamily MonoFont =>
        Application.Current?.TryFindResource("AppMonoFontFamily") as FontFamily ?? new FontFamily("Consolas");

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
        SubtitleText.Text = BuildSubtitle(snapshot);

        // 开关关掉表示停止更新：上次数据留在卡片上，但整块按过期样式变淡，
        // 状态行明确写「已暂停更新」，不让旧数值看起来像刚刷新过。
        StatusText.Text = enabled
            ? AiQuotaSettingsText.FormatSnapshotStatus(snapshot)
            : AiQuotaSettingsText.FormatPausedStatus(snapshot);
        StatusText.Visibility = StatusText.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

        double staleOpacity = enabled ? 1.0 : PausedOpacity;
        QuotaPanel.Opacity = staleOpacity;
        SubtitleText.Opacity = staleOpacity;
        UpdatedText.Opacity = staleOpacity;
        IconPath.Opacity = staleOpacity;

        BuildQuotaRows(snapshot);
        UpdateActionState();

        _loading = wasLoading;
    }

    /// <summary>用已保存的凭据或会话刷新本来源，供「立即刷新」与添加账号后的首刷使用。</summary>
    /// <returns>刷新任务；没有调度器或正在刷新时立即完成。</returns>
    /// <remarks>
    /// 刷新本身是纯 HTTP。网页来源的会话失效时，这里会弹出「编辑账号」让用户重新连一次浏览器；
    /// 连上后立刻再拉一次，失败原因留在卡片上，用户也可以直接关掉弹窗。
    /// </remarks>
    public async Task RefreshAsync()
    {
        if (_refreshing)
        {
            return;
        }

        await RefreshCoreAsync(promptReconnect: true);
    }

    /// <summary>刷新本来源，按需在失败后引导重新连接。</summary>
    /// <param name="promptReconnect">刷新失败且像是凭据问题时是否弹「编辑账号」重新连接。</param>
    private async Task RefreshCoreAsync(bool promptReconnect)
    {
        if (_session.Coordinator is not { } coordinator)
        {
            return;
        }

        _refreshing = true;
        UpdateActionState();
        StatusText.Text = _kind == AiQuotaProviderKind.OpenCodeGo
            ? "正在用已保存的 Key 查询额度…"
            : "正在用已保存的会话刷新…";
        StatusText.Visibility = Visibility.Visible;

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

        if (promptReconnect
            && !_session.IsClosed
            && _session.Settings.Island.AiQuota.IsProviderEnabled(_kind)
            && NeedsReconnect())
        {
            await PromptReconnectAsync();
        }
    }

    /// <summary>判断失败是不是「没有可用的网页会话」这类需要重新连浏览器的情形。</summary>
    private bool NeedsReconnect()
    {
        if (_kind == AiQuotaProviderKind.OpenCodeGo)
        {
            return false;
        }

        AiQuotaSnapshot? snapshot = FindSnapshot();
        if (snapshot is null || snapshot.Succeeded)
        {
            return false;
        }

        string message = snapshot.ErrorMessage ?? string.Empty;

        return message.Contains("会话", StringComparison.Ordinal)
            || message.Contains("登录", StringComparison.Ordinal)
            || message.Contains("Cookie", StringComparison.Ordinal)
            || message.Contains("凭据", StringComparison.Ordinal)
            || message.Contains("未连接", StringComparison.Ordinal)
            || message.Contains("重新连接", StringComparison.Ordinal);
    }

    /// <summary>弹出「编辑账号」重新连一次浏览器（服务锁定，只改备注与凭据）。</summary>
    private async Task PromptReconnectAsync()
    {
        var dialog = new AddAccountDialog(_session, _kind);
        Window? owner = Window.GetWindow(this);

        if (owner is not null)
        {
            dialog.Owner = owner;
        }

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        // 新会话已保存：再拉一次纯 HTTP，卡片就能拿到额度。
        await RefreshCoreAsync(promptReconnect: false);
    }

    /// <summary>解绑并清空持有状态，窗口关闭时调用。</summary>
    public void Detach()
    {
        QuotaPanel.Children.Clear();
    }

    /// <summary>标题后接用户填的备注别名，用间隔号分隔，用于区分同名账号。</summary>
    private string BuildTitle(string title)
    {
        string label = _session.Settings.Island.AiQuota.GetAccountLabel(_kind);

        return label.Length == 0 ? title : string.Concat(title, " · ", label);
    }

    /// <summary>标题下的一行摘要：各窗口已用比例；没有数据时退回来源类型。</summary>
    private string BuildSubtitle(AiQuotaSnapshot? snapshot)
    {
        string summary = AiQuotaSettingsText.FormatWindowSummary(snapshot);

        if (summary.Length == 0)
        {
            return CapsuleSummary.IsBalanceProvider(_kind) ? "余额 / 积分" : "额度百分比";
        }

        return _kind == AiQuotaProviderKind.OpenCodeGo
            ? string.Concat("DPAPI Key · ", summary)
            : summary;
    }

    /// <summary>展开 / 收起明细：标题行始终可见，明细默认收起。</summary>
    private void OnExpandClick(object sender, RoutedEventArgs e)
    {
        _expanded = !_expanded;
        ApplyExpanded();
    }

    /// <summary>
    /// 点卡片任意空白处也能展开或收起；点开关、按钮与输入框时交给控件自己处理。
    /// </summary>
    private void OnCardClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (IsInteractive(e.OriginalSource as DependencyObject))
        {
            return;
        }

        _expanded = !_expanded;
        ApplyExpanded();
    }

    /// <summary>沿可视树判断事件源是不是可交互控件（开关、按钮、输入框）。</summary>
    private static bool IsInteractive(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is System.Windows.Controls.Primitives.ButtonBase or PasswordBox or TextBox)
            {
                return true;
            }

            source = VisualTreeHelper.GetParent(source);
        }

        return false;
    }

    private void ApplyExpanded()
    {
        DetailPanel.Visibility = _expanded ? Visibility.Visible : Visibility.Collapsed;
        ExpandGlyph.Data = Geometry.Parse(_expanded ? "M1,5 L5,1 L9,5" : "M1,1 L5,5 L9,1");
        ExpandButton.ToolTip = _expanded ? "收起明细" : "展开明细";
    }

    /// <summary>
    /// 取本来源的快照：不按开关过滤，关闭开关后仍能拿到上次数据，用于过期样式展示。
    /// </summary>
    private AiQuotaSnapshot? FindSnapshot() => _session.Coordinator?.FindSnapshot(_kind);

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

    /// <summary>百分比窗口：上行是「标签 · 重置时刻」与右侧已用比例，下行是整宽的横向进度条。</summary>
    private static Grid BuildProgressRow(QuotaWindow window)
    {
        // 填充与数值共用同一档位：已用 < 80% 绿、80%–99% 黄、≥ 100% 红，不受系统强调色影响。
        QuotaUsageTone tone = QuotaUsage.FromRemaining(window.RemainingPercent);

        var grid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var caption = new TextBlock
        {
            Text = AiQuotaSettingsText.FormatWindowCaption(window, DateTimeOffset.Now),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        caption.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");

        var value = new TextBlock
        {
            Text = AiQuotaSettingsText.FormatWindowValue(window),
            Margin = new Thickness(12, 0, 0, 0),
            FontFamily = MonoFont,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Typography = { NumeralAlignment = FontNumeralAlignment.Tabular },
        };
        value.SetResourceReference(TextBlock.ForegroundProperty, QuotaTonePalette.TextBrushKey(tone));
        Grid.SetColumn(value, 1);

        var bar = new ProgressBar
        {
            Value = AiQuotaSettingsText.ProgressValue(window),
            Height = 8,
            Margin = new Thickness(0, 6, 0, 0),
        };
        bar.SetResourceReference(FrameworkElement.StyleProperty, "SettingsProgressStyle");
        bar.SetResourceReference(ProgressBar.ForegroundProperty, QuotaTonePalette.FillBrushKey(tone));
        bar.SetResourceReference(ProgressBar.BackgroundProperty, "ControlFillColorDefaultBrush");
        Grid.SetRow(bar, 1);
        Grid.SetColumnSpan(bar, 2);

        grid.Children.Add(caption);
        grid.Children.Add(value);
        grid.Children.Add(bar);
        return grid;
    }

    /// <summary>数值窗口：标签 + 余额 / 积分，用于余额类来源的时段用量。</summary>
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
    private static string BuildWindowLabel(QuotaWindow window)
    {
        string label = string.IsNullOrWhiteSpace(window.Label) ? "额度" : window.Label;

        return string.IsNullOrWhiteSpace(window.Group)
            ? label
            : string.Concat(window.Group, " · ", label);
    }

    private void UpdateActionState()
    {
        bool enabled = _session.Settings.Island.AiQuota.IsProviderEnabled(_kind);

        RefreshButton.IsEnabled = enabled && !_refreshing && _session.Coordinator is not null;
        RefreshButton.Content = _refreshing ? "刷新中…" : "立即刷新";
        CredentialButton.IsEnabled = !_refreshing && _session.Composition is not null;
    }

    /// <summary>
    /// 卡片上的开关：打开即恢复参与更新并立刻拉一次，关闭即停止更新并保留过期数据展示。
    /// 卡片本身不因为关掉开关而消失，账号只在「断开会话」时删除。
    /// </summary>
    private void OnEnableChanged(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        bool enabled = EnableCheck.IsChecked == true;

        if (!_session.Settings.Island.AiQuota.SetProviderEnabled(_kind, enabled))
        {
            return;
        }

        _session.SaveAndApply();
        Refresh();
        EnabledChanged?.Invoke(this, EventArgs.Empty);

        if (enabled)
        {
            _ = RefreshAsync();
        }
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = RefreshAsync();

    /// <summary>
    /// 断开网页会话或清空 Key，并把该账号从本地删掉：凭据、备注别名与额度快照一并清除。
    /// </summary>
    private void OnCredentialClick(object sender, RoutedEventArgs e)
    {
        if (_session.Composition is not { } composition)
        {
            return;
        }

        if (_kind == AiQuotaProviderKind.OpenCodeGo)
        {
            try
            {
                composition.Secrets.Delete(SecretSlots.OpenCodeGoApiKey);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                StatusText.Text = $"清空失败：{ex.Message}";
                StatusText.Visibility = Visibility.Visible;
                return;
            }
        }
        else
        {
            AiQuotaSessionMetadata.ClearSession(composition.Secrets, _kind);
        }

        // 删账号：不再参与更新、清掉备注别名，并丢弃这条来源的本地额度数据。
        AiQuotaSettings quota = _session.Settings.Island.AiQuota;
        quota.SetProviderEnabled(_kind, false);
        quota.SetAccountLabel(_kind, null);
        _session.SaveAndApply();

        _session.Coordinator?.ForgetProvider(_kind);

        AccountRemoved?.Invoke(this, EventArgs.Empty);
    }
}
