using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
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
/// <para>凭据区仅提供操作入口而不回显明文：OpenCode Go 提供「清除 API Key」，网页源提供「移除账号」，
/// 点击后清除凭据、停用并移除该账号；重新接入通过「添加账号」弹窗完成。</para>
/// <para>网页源的数据由篡改猴脚本推送（ADR-0008）：「立即刷新」只把该来源加入手动更新队列，
/// 按钮随即禁用并显示排队倒计时，不发起任何 HTTP 请求。</para>
/// <para>标题行的开关只控制是否参与更新：打开时正常同步与手动刷新，关闭时停止更新，
/// 卡片保留并整体按过期样式呈现，不冒充最新数据。</para>
/// </remarks>
internal sealed partial class ProviderCard : UserControl
{
    /// <summary>停止更新后旧数据的不透明度：明显变淡，但仍可读。</summary>
    private const double PausedOpacity = 0.45;

    private readonly SettingsSession _session;
    private readonly AiQuotaProviderKind _kind;

    /// <summary>点击「立即刷新」时记下的同步版本；数据返回后版本变化，按钮随之恢复。</summary>
    private long? _pendingRevision;

    /// <summary>排队期间在「立即刷新」按钮上按秒倒计时。</summary>
    private DispatcherTimer? _countdownTimer;

    /// <summary>上一次推送过的提示文本，用于避免同一句话在每轮重绘时反复弹出。</summary>
    private string? _lastNotice;

    private bool _loading = true;
    private bool _refreshing;
    private bool _expanded;

    /// <summary>初始化单个模型用量来源卡片。</summary>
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
        CredentialButton.Content = kind == AiQuotaProviderKind.OpenCodeGo ? "清除 API Key" : "移除账号";
        CredentialButton.ToolTip = kind == AiQuotaProviderKind.OpenCodeGo
            ? "清除已保存的 API Key，并从「已接入账号」中移除该账号"
            : "停止同步该账号、清除本地额度数据，并从「已接入账号」中移除";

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

    /// <summary>按当前配置与最新快照重绘卡片。</summary>
    public void Refresh()
    {
        bool wasLoading = _loading;
        _loading = true;

        AiQuotaSettings quota = _session.Settings.Island.AiQuota;
        bool enabled = quota.IsProviderEnabled(_kind);

        EnableCheck.IsChecked = enabled;

        AiQuotaSnapshot? snapshot = FindSnapshot();

        // 同步方式与更新时间合并成一句：标题下那行摘要只留额度数值，卡片不再出现两处时间。
        UpdatedText.Text = AiQuotaSettingsText.FormatSyncFooter(_kind, snapshot);
        SubtitleText.Text = BuildSubtitle(snapshot);

        // 开关关闭表示停止更新：上次数据留在卡片上，但整块按过期样式变淡。
        // 卡片内不再写状态行：暂停由开关与样式表达，排队由按钮倒计时表达，其余提示走窗口浮层。
        PublishNotice(enabled ? BuildNotice(snapshot) : string.Empty);

        double staleOpacity = enabled ? 1.0 : PausedOpacity;
        QuotaPanel.Opacity = staleOpacity;
        SubtitleText.Opacity = staleOpacity;
        UpdatedText.Opacity = staleOpacity;
        IconPath.Opacity = staleOpacity;

        BuildQuotaRows(snapshot);
        UpdateActionState();
        UpdateQueueButtonCountdown();

        _loading = wasLoading;
    }

    /// <summary>刷新本来源，供「立即刷新」与添加账号后的首刷使用。</summary>
    /// <returns>刷新任务；网页源只是排队，立即完成。</returns>
    /// <remarks>
    /// OpenCode Go 直接请求接口；网页源只把该来源排进手动更新队列，由脚本下一次计划请求带走，
    /// 应用侧不发任何请求。失败原因统一送往窗口顶部浮层，不弹窗打断操作。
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

        // 桥接未启动时排队无效：脚本无法连接，直接将原因显示在窗口顶部浮层。
        if (coordinator.BridgeServer is not { IsRunning: true })
        {
            PublishNotice(
                "本地桥接服务未运行，暂时无法加入更新队列；请查看上方「浏览器同步脚本」中的错误说明",
                force: true);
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
        PublishNotice("正在使用已保存的 API Key 查询额度…", force: true);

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
                PublishNotice($"刷新失败：{ex.Message}", force: true);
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
        StopQueueButtonCountdown();

        if (_countdownTimer is not null)
        {
            _countdownTimer.Tick -= OnCountdownTick;
            _countdownTimer = null;
        }

        QuotaPanel.Children.Clear();
    }

    /// <summary>
    /// 点击「立即刷新」之后是否还没拿到本轮结果：同步版本没动就算「进行中」，
    /// 数据一回来（成功或失败）版本变化，按钮自动恢复。
    /// </summary>
    /// <remarks>
    /// 网页源再叠加一层桥接侧判断：脚本迟迟未回传结果时，租约到期后按钮会自动恢复可用，
    /// 无需关闭并重新打开设置窗口。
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

    /// <summary>把一句提示送到窗口浮层；与上一次相同时跳过，避免每轮重绘反复弹。</summary>
    /// <param name="notice">提示文本；为空表示本轮没有异常。</param>
    /// <param name="force">用户主动操作触发的提示，绕过与上一次的比对。</param>
    private void PublishNotice(string notice, bool force = false)
    {
        if (!force && string.Equals(notice, _lastNotice, StringComparison.Ordinal))
        {
            return;
        }

        if (notice.Length == 0)
        {
            _lastNotice = string.Empty;
            return;
        }

        // 卡片被摘下可视树时（重建列表、构造期）取不到窗口，此时不记账，等挂回去再弹。
        if (Window.GetWindow(this) is not SettingsWindow window)
        {
            return;
        }

        window.ShowHint(notice);
        _lastNotice = notice;
    }

    /// <summary>
    /// 只把真正的异常送进浮层：同步失败，或过期但仍带失败原因。
    /// 启动时从缓存恢复的「过期但无错误」不算异常，否则会误报成脚本没在跑。
    /// </summary>
    /// <param name="snapshot">来源快照，可以为 <see langword="null"/>。</param>
    private string BuildNotice(AiQuotaSnapshot? snapshot)
        => snapshot is not null
            && (!snapshot.Succeeded || (snapshot.IsStale && !string.IsNullOrWhiteSpace(snapshot.ErrorMessage)))
            ? AiQuotaSettingsText.FormatSyncStatus(_kind, snapshot)
            : string.Empty;

    /// <summary>标题后接用户填的备注别名，用间隔号分隔，用于区分同名账号。</summary>
    private string BuildTitle(string title)
    {
        string label = _session.Settings.Island.AiQuota.GetAccountLabel(_kind);

        return label.Length == 0 ? title : string.Concat(title, " · ", label);
    }

    /// <summary>标题下的一行摘要：各窗口已用比例；没有数据时退回来源类型。</summary>
    /// <remarks>同步方式统一写在底部的时间行里，这里不再重复「API Key」。</remarks>
    private string BuildSubtitle(AiQuotaSnapshot? snapshot)
    {
        string summary = AiQuotaSettingsText.FormatWindowSummary(snapshot);

        return summary.Length > 0
            ? summary
            : CapsuleSummary.IsBalanceProvider(_kind) ? "余额 / 积分" : "额度百分比";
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

    private void BuildQuotaRows(AiQuotaSnapshot? snapshot) => QuotaDetailRows.Fill(QuotaPanel, snapshot);

    private void UpdateActionState()
    {
        bool enabled = _session.Settings.Island.AiQuota.IsProviderEnabled(_kind);

        // 点过「立即刷新」后按钮保持置灰，直到该来源真的有一轮结果回来（同步版本变化）才恢复。
        bool pending = IsPending;

        RefreshButton.IsEnabled = enabled && !_refreshing && !pending && _session.Coordinator is not null;
        RefreshButton.Content = pending && _kind != AiQuotaProviderKind.OpenCodeGo
            ? BuildQueueButtonText()
            : _refreshing ? "刷新中…" : "立即刷新";
        CredentialButton.IsEnabled = !_refreshing && _session.Composition is not null;
    }

    /// <summary>排队期间按秒刷新按钮上的倒计时；不再排队时停表。</summary>
    private void UpdateQueueButtonCountdown()
    {
        if (!IsPending || _kind == AiQuotaProviderKind.OpenCodeGo)
        {
            StopQueueButtonCountdown();
            return;
        }

        if (_countdownTimer is null)
        {
            _countdownTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromSeconds(1),
            };
            _countdownTimer.Tick += OnCountdownTick;
        }

        if (!_countdownTimer.IsEnabled)
        {
            _countdownTimer.Start();
        }
    }

    private void OnCountdownTick(object? sender, EventArgs e)
    {
        if (_session.IsClosed)
        {
            StopQueueButtonCountdown();
            return;
        }

        // 租约到期或结果已回来：恢复按钮文案并停表。
        if (!IsPending)
        {
            StopQueueButtonCountdown();
            UpdateActionState();
            return;
        }

        RefreshButton.Content = BuildQueueButtonText();
    }

    private void StopQueueButtonCountdown() => _countdownTimer?.Stop();

    private string BuildQueueButtonText()
    {
        if (_session.Coordinator?.IsBridgeRefreshAwaitingPlan(_kind) != true)
        {
            return AiQuotaSettingsText.QueueButtonDispatched;
        }

        return AiQuotaSettingsText.FormatBridgeQueueButton(
            _session.Coordinator?.BridgeServer?.LastPlanCheckAt,
            _session.Coordinator?.BridgeServer?.ScriptPollIntervalSeconds,
            DateTimeOffset.Now);
    }

    /// <summary>
    /// 卡片上的开关：打开即恢复参与更新并立刻拉取一次，关闭即停止更新并保留过期数据展示。
    /// 卡片本身不因为关闭开关而消失，账号只在「移除账号 / 清除 API Key」时移除。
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
    /// 移除网页账号或清除 API Key，并从本地移除该账号：凭据、备注别名与额度快照一并清除。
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
                PublishNotice($"清除失败：{ex.Message.TrimEnd('。')}", force: true);
                return;
            }
        }
        // 移除账号：停用更新、从已接入清单中移除、清除备注别名，并丢弃该来源的本地额度数据；
        // 网页源无本地凭据需要清除。
        AiQuotaSettings quota = _session.Settings.Island.AiQuota;
        quota.SetProviderEnabled(_kind, false);
        quota.DetachProvider(_kind);
        quota.SetAccountLabel(_kind, null);
        _session.SaveAndApply();

        _session.Coordinator?.ForgetProvider(_kind);

        AccountRemoved?.Invoke(this, EventArgs.Empty);
    }
}
