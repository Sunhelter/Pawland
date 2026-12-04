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
/// <para>凭据区只给操作不给明文：OpenCode Go 只有「清空 Key」，网页源只有「移除账号」，
/// 点击后清空凭据、关掉开关并把该账号从列表里删掉；重新配置走「添加账号」弹窗。</para>
/// <para>网页源的数据由篡改猴脚本推送（ADR-0008）：「立即刷新」只把该来源排进手动更新队列，
/// 按钮随即置灰显示「已加入更新队列」，不发起任何 HTTP 请求；状态行的口径也是脚本同步。</para>
/// <para>标题行的开关只管是否参与更新：打开时正常同步与手动刷新，关闭时停止更新，
/// 卡片保留并整体按过期样式呈现，不冒充最新数据。</para>
/// </remarks>
internal sealed partial class ProviderCard : UserControl
{
    /// <summary>停止更新后旧数据的不透明度：明显变淡，但仍可读。</summary>
    private const double PausedOpacity = 0.45;

    /// <summary>已排进手动更新队列、等同步结果回来时的状态行。</summary>
    private const string QueuedHint = "已加入更新队列，篡改猴脚本下一次计划请求会带上它。";

    private readonly SettingsSession _session;
    private readonly AiQuotaProviderKind _kind;

    /// <summary>点击「立即刷新」时记下的同步版本；数据回来后版本变化，按钮与状态行随之恢复。</summary>
    private long? _pendingRevision;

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
        CredentialButton.Content = kind == AiQuotaProviderKind.OpenCodeGo ? "清空 Key" : "移除账号";
        CredentialButton.ToolTip = kind == AiQuotaProviderKind.OpenCodeGo
            ? "清空已保存的 API Key，并把该账号从「已接入账号」里删除"
            : "停止同步该账号、清空本地额度数据，并把它从「已接入账号」里删除";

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
        // 点过「立即刷新」还没拿到本轮结果时，状态行也按进行中写，免得刚点完就显示上一次的同步时刻。
        StatusText.Text = !enabled
            ? AiQuotaSettingsText.FormatPausedStatus(snapshot)
            : IsPending ? BuildPendingStatusText() : BuildStatusText(snapshot);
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

    /// <summary>刷新本来源，供「立即刷新」与添加账号后的首刷使用。</summary>
    /// <returns>刷新任务；网页源只是排队，立即完成。</returns>
    /// <remarks>
    /// OpenCode Go 直接请求接口；网页源只把该来源排进手动更新队列，由脚本下一次计划请求带走，
    /// 应用侧不发任何请求。失败原因只写在卡片状态行，不自动弹窗。
    /// </remarks>
    public async Task RefreshAsync()
    {
        if (_kind != AiQuotaProviderKind.OpenCodeGo)
        {
            QueueBridgeRefresh();
            return;
        }

        if (_refreshing)
        {
            return;
        }

        await RefreshCoreAsync();
    }

    /// <summary>把网页源排进手动更新队列，并把按钮切成「已加入更新队列」。</summary>
    private void QueueBridgeRefresh()
    {
        if (_session.Coordinator is not { } coordinator)
        {
            return;
        }

        // 桥接没跑起来时排队没有意义：脚本根本连不上，直接把原因写在卡片上。
        if (coordinator.BridgeServer is not { IsRunning: true })
        {
            StatusText.Text = "本地桥接服务未运行，暂时无法排队；请查看上方「浏览器同步脚本」里的失败原因。";
            StatusText.Visibility = Visibility.Visible;
            return;
        }

        _pendingRevision = coordinator.GetSyncRevision(_kind);
        coordinator.RequestBridgeRefresh(_kind);
        Refresh();
    }

    /// <summary>刷新 OpenCode Go 并把结果画到卡片上。</summary>
    private async Task RefreshCoreAsync()
    {
        if (_session.Coordinator is not { } coordinator)
        {
            return;
        }

        _refreshing = true;
        _pendingRevision = coordinator.GetSyncRevision(_kind);
        UpdateActionState();
        StatusText.Text = "正在用已保存的 Key 查询额度…";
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
            // 请求返回时结果已经合并进快照：这里直接收尾，不必等下一次界面刷新。
            _refreshing = false;
            _pendingRevision = null;

            if (!_session.IsClosed)
            {
                Refresh();
            }
        }
    }

    /// <summary>解绑并清空持有状态，窗口关闭时调用。</summary>
    public void Detach()
    {
        QuotaPanel.Children.Clear();
    }

    /// <summary>
    /// 点击「立即刷新」之后是否还没拿到本轮结果：同步版本没动就算「进行中」，
    /// 数据一回来（成功或失败）版本变化，按钮与状态行自动恢复。
    /// </summary>
    /// <remarks>
    /// 网页源再叠加一层桥接侧判断：脚本迟迟不回包时，租约到期后按钮会恢复可点，
    /// 不用关掉设置窗再重开才能重试。
    /// </remarks>
    private bool IsPending
    {
        get
        {
            if (_pendingRevision is not long baseline || _session.Coordinator is not { } coordinator)
            {
                return false;
            }

            if (coordinator.GetSyncRevision(_kind) != baseline)
            {
                return false;
            }

            return _kind == AiQuotaProviderKind.OpenCodeGo || coordinator.IsBridgeRefreshQueued(_kind);
        }
    }

    /// <summary>进行中的状态行：网页源讲排队，OpenCode Go 讲正在查询。</summary>
    private string BuildPendingStatusText()
        => _kind == AiQuotaProviderKind.OpenCodeGo ? "正在用已保存的 Key 查询额度…" : QueuedHint;

    /// <summary>
    /// 状态行的口径：网页源讲「篡改猴脚本同步」，OpenCode Go 仍讲采集结果（ADR-0008）。
    /// </summary>
    /// <param name="snapshot">来源快照，可以为 <see langword="null"/>。</param>
    private string BuildStatusText(AiQuotaSnapshot? snapshot)
        => _kind == AiQuotaProviderKind.OpenCodeGo
            ? AiQuotaSettingsText.FormatSnapshotStatus(snapshot)
            : AiQuotaSettingsText.FormatBridgeSnapshotStatus(snapshot);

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

        // 点过「立即刷新」后按钮保持置灰，直到该来源真的有一轮结果回来（同步版本变化）才恢复。
        bool pending = IsPending;

        RefreshButton.IsEnabled = enabled && !_refreshing && !pending && _session.Coordinator is not null;
        RefreshButton.Content = pending && _kind != AiQuotaProviderKind.OpenCodeGo
            ? "已加入更新队列"
            : _refreshing ? "刷新中…" : "立即刷新";
        CredentialButton.IsEnabled = !_refreshing && _session.Composition is not null;
    }

    /// <summary>
    /// 卡片上的开关：打开即恢复参与更新并立刻拉一次，关闭即停止更新并保留过期数据展示。
    /// 卡片本身不因为关掉开关而消失，账号只在「移除账号 / 清空 Key」时删除。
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
    /// 移除网页账号或清空 Key，并把该账号从本地删掉：凭据、备注别名与额度快照一并清除。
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
        // 删账号：不再参与更新、从已接入清单里摘掉、清掉备注别名，并丢弃这条来源的本地额度数据；
        // 网页源没有本地凭据可清。
        AiQuotaSettings quota = _session.Settings.Island.AiQuota;
        quota.SetProviderEnabled(_kind, false);
        quota.DetachProvider(_kind);
        quota.SetAccountLabel(_kind, null);
        _session.SaveAndApply();

        _session.Coordinator?.ForgetProvider(_kind);

        AccountRemoved?.Invoke(this, EventArgs.Empty);
    }
}
