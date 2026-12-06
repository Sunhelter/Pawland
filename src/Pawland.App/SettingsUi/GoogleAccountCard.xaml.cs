using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Pawland.App.Capsules;
using Pawland.Core.AiQuota;
using Pawland.Core.Capsules;
using Pawland.Core.Settings;

namespace Pawland.App.SettingsUi;

/// <summary>
/// 「模型用量」页里的 Google 账号聚合卡片（ADR-0008）。
/// </summary>
/// <remarks>
/// <para>Gemini / Antigravity / Stitch 共享 <c>.google.com</c> 登录态，设置页因此只留一个账号入口与一张卡片：
/// 标题行是 Google 四色图标、共享备注、已接入子服务的额度摘要、Google 总开关与展开箭头；
/// 展开后按 <see cref="AiQuotaSettingsText.GoogleProviders"/> 顺序列出当前已接入的子产品分块，
/// 每块各自带开关与额度进度条，可以单独暂停某一个子产品。</para>
/// <para>总开关关闭只是暂停同步：卡片以过期样式（0.45 透明度）留在列表里，数据不清空；
/// 「移除账号」才会停用并移除全部子产品、丢弃各自的本地额度数据。</para>
/// <para>网页源的数据由篡改猴脚本推送，「立即刷新」只把已启用的子产品排进手动更新队列，
/// 按钮随即置灰并显示排队倒计时，等结果返回或租约到期后自动恢复。</para>
/// </remarks>
internal sealed partial class GoogleAccountCard : UserControl
{
    /// <summary>停止更新后旧数据的不透明度：明显变淡，但仍可读。</summary>
    private const double PausedOpacity = 0.45;

    /// <summary>桥接服务未运行时的统一提示。</summary>
    private const string BridgeDownNotice = "本地桥接服务未运行，暂时无法加入更新队列；请查看上方「浏览器同步脚本」中的错误说明";

    private readonly SettingsSession _session;

    /// <summary>点击「立即刷新」时各子产品记下的同步版本；数据回来（成功或失败）版本变化即恢复按钮。</summary>
    private readonly Dictionary<AiQuotaProviderKind, long> _pendingRevisions = [];

    /// <summary>排队期间在「立即刷新」按钮上按秒倒计时。</summary>
    private DispatcherTimer? _countdownTimer;

    /// <summary>上一次推送过的提示文本，用来避免同一句话在每轮重绘时反复弹出。</summary>
    private string? _lastNotice;

    private bool _loading = true;
    private bool _expanded;
    private bool _bridgeDown;

    /// <summary>初始化 Google 账号聚合卡片。</summary>
    /// <param name="session">设置会话，提供配置、桥接状态与单源刷新入口。</param>
    public GoogleAccountCard(SettingsSession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        InitializeComponent();

        _session = session;

        BuildGoogleIcon();
        ApplyExpanded();
        Refresh();

        _loading = false;
    }

    /// <summary>总开关或某个子产品开关被切换：页面据此同步其他卡片与灵动岛。</summary>
    internal event EventHandler? EnabledChanged;

    /// <summary>整张卡片被移除（全部子产品停用并摘除），页面据此移除卡片。</summary>
    internal event EventHandler? AccountRemoved;

    /// <summary>「管理服务」弹窗保存成功：带上本次新接入、需要首刷的子产品。</summary>
    internal event EventHandler<GoogleScopesChangedEventArgs>? ScopesChanged;

    /// <summary>按当前配置与各子产品的最新快照重绘整张卡片。</summary>
    public void Refresh()
    {
        bool wasLoading = _loading;
        _loading = true;

        AiQuotaSettings quota = _session.Settings.Island.AiQuota;
        IReadOnlyList<AiQuotaProviderKind> attached = AttachedProviders(quota);
        Dictionary<AiQuotaProviderKind, AiQuotaSnapshot> snapshots = SnapshotsOf(attached);

        bool enabled = quota.HasAnyEnabledGoogleProvider();

        EnableCheck.IsChecked = enabled;
        NameText.Text = AiQuotaSettingsText.FormatGoogleTitle(quota.GetGoogleAccountLabel());
        SubtitleText.Text = AiQuotaSettingsText.FormatGoogleSubtitle(attached, snapshots);
        UpdatedText.Text = AiQuotaSettingsText.FormatGoogleFooter(attached, snapshots);

        BuildProviderBlocks(attached, snapshots);

        double staleOpacity = enabled ? 1.0 : PausedOpacity;
        SubtitleText.Opacity = staleOpacity;
        GoogleIconCanvas.Opacity = staleOpacity;
        UpdatedText.Opacity = staleOpacity;
        EnableCheck.ToolTip = enabled
            ? "关闭后暂停同步整个 Google 账号，卡片保留上次数据"
            : "打开后按子产品开关恢复同步";

        if (_bridgeDown && _session.Coordinator?.BridgeServer is { IsRunning: true })
        {
            _bridgeDown = false;
        }

        UpdateActionState(attached, enabled);
        UpdateQueueButtonCountdown();
        PublishNotice(_bridgeDown ? BridgeDownNotice : BuildNotice(attached, snapshots));

        _loading = wasLoading;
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

        ProviderPanel.Children.Clear();
        _pendingRevisions.Clear();
    }

    /// <summary>把指定子产品作为首刷排进更新队列，供添加账号 / 管理服务保存后调用。</summary>
    /// <param name="kinds">本次需要首次同步的子产品。</param>
    public void QueueFirstRefresh(IEnumerable<AiQuotaProviderKind> kinds)
    {
        ArgumentNullException.ThrowIfNull(kinds);

        _bridgeDown = !QueueRefresh(kinds);

        if (_bridgeDown)
        {
            ReportBridgeDown();
        }

        Refresh();
    }

    /// <summary>把 Google 四色图标的四条路径画进 24×24 画布，缩放交给外层 Viewbox。</summary>
    private void BuildGoogleIcon()
    {
        GoogleIconCanvas.Children.Clear();

        foreach (ProviderIconLayer layer in ProviderIcons.GoogleBrand)
        {
            GoogleIconCanvas.Children.Add(new Path
            {
                Data = Geometry.Parse(layer.Data),
                Fill = layer.Fill,
                Stretch = Stretch.None,
            });
        }
    }

    /// <summary>取当前已接入的 Google 子产品，顺序与聚合卡片内的分块一致。</summary>
    private static IReadOnlyList<AiQuotaProviderKind> AttachedProviders(AiQuotaSettings quota)
        => [.. AiQuotaSettingsText.GoogleProviders.Where(quota.IsProviderAttached)];

    /// <summary>取各子产品的最新快照，缺项不塞进字典，文本辅助会按「没有数据」处理。</summary>
    private Dictionary<AiQuotaProviderKind, AiQuotaSnapshot> SnapshotsOf(IReadOnlyList<AiQuotaProviderKind> attached)
    {
        var snapshots = new Dictionary<AiQuotaProviderKind, AiQuotaSnapshot>(attached.Count);

        foreach (AiQuotaProviderKind kind in attached)
        {
            if (_session.Coordinator?.FindSnapshot(kind) is AiQuotaSnapshot snapshot)
            {
                snapshots[kind] = snapshot;
            }
        }

        return snapshots;
    }

    /// <summary>
    /// 按已接入范围重建子产品分块：每块是「图标 + 名称 + 独立开关」，下面接额度明细。
    /// </summary>
    private void BuildProviderBlocks(
        IReadOnlyList<AiQuotaProviderKind> attached,
        Dictionary<AiQuotaProviderKind, AiQuotaSnapshot> snapshots)
    {
        ProviderPanel.Children.Clear();

        AiQuotaSettings quota = _session.Settings.Island.AiQuota;

        for (int index = 0; index < attached.Count; index++)
        {
            AiQuotaProviderKind kind = attached[index];
            bool enabled = quota.IsProviderEnabled(kind);

            if (index > 0)
            {
                ProviderPanel.Children.Add(BuildDivider());
            }

            var block = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };

            block.Children.Add(BuildProviderHeader(kind, enabled));

            var quotaPanel = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            snapshots.TryGetValue(kind, out AiQuotaSnapshot? snapshot);
            QuotaDetailRows.Fill(quotaPanel, snapshot);

            if (!enabled)
            {
                // 暂停的子产品保留上次数据，但整块变淡并明说已暂停，不冒充最新结果。
                block.Opacity = PausedOpacity;
            }

            block.Children.Add(quotaPanel);

            ProviderPanel.Children.Add(block);
        }
    }

    /// <summary>子产品分块之间的分隔线。</summary>
    private static Border BuildDivider()
    {
        var divider = new Border { Margin = new Thickness(0, 0, 0, 12) };
        divider.SetResourceReference(FrameworkElement.StyleProperty, "SettingsDividerStyle");
        return divider;
    }

    /// <summary>子产品头：单色图标、名称与独立开关。</summary>
    private Grid BuildProviderHeader(AiQuotaProviderKind kind, bool enabled)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = new Path
        {
            Data = Geometry.Parse(ProviderIcons.Of(kind)),
            Width = 14,
            Height = 14,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center,
        };
        icon.SetResourceReference(Shape.FillProperty, "TextFillColorPrimaryBrush");

        var name = new TextBlock
        {
            Text = AiQuotaSettingsText.ProviderName(kind),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        name.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        Grid.SetColumn(name, 1);

        var toggle = new ToggleButton
        {
            IsChecked = enabled,
            ToolTip = enabled ? "关闭后暂停同步该子服务，保留上次数据" : "打开后恢复同步该子服务",
        };
        toggle.SetResourceReference(FrameworkElement.StyleProperty, "SettingsSwitchStyle");
        toggle.Checked += (_, _) => OnProviderEnabledChanged(kind, true);
        toggle.Unchecked += (_, _) => OnProviderEnabledChanged(kind, false);
        Grid.SetColumn(toggle, 2);

        grid.Children.Add(icon);
        grid.Children.Add(name);
        grid.Children.Add(toggle);
        return grid;
    }

    /// <summary>
    /// 点击「立即刷新」之后是否还没拿到本轮结果：任一子产品的同步版本没动且桥接仍认为在排队/在途。
    /// </summary>
    /// <remarks>脚本迟迟未回传结果时，桥接侧的派发租约到期后按钮会自动恢复可用，无需重开设置窗口。</remarks>
    private bool IsPending => _pendingRevisions.Keys.Any(IsProviderPending);

    /// <summary>某个子产品是否还在本轮排队/在途：同步版本没动且桥接仍认为在队列里。</summary>
    /// <param name="kind">Google 子产品。</param>
    /// <remarks>
    /// 已暂停或已移除的子产品不再等待回传结果，也不纳入等待计数：
    /// 避免整张卡片的「立即刷新」一直处于「已加入更新队列」状态直至租约到期。
    /// </remarks>
    private bool IsProviderPending(AiQuotaProviderKind kind)
    {
        if (!_pendingRevisions.TryGetValue(kind, out long baseline)
            || _session.Coordinator is not { } coordinator)
        {
            return false;
        }

        AiQuotaSettings quota = _session.Settings.Island.AiQuota;

        return quota.IsProviderAttached(kind)
            && quota.IsProviderEnabled(kind)
            && coordinator.GetSyncRevision(kind) == baseline
            && coordinator.IsBridgeRefreshQueued(kind);
    }

    /// <summary>清除已暂停、已移除子产品的待返回记账。</summary>
    private void PrunePendingRevisions()
    {
        if (_pendingRevisions.Count == 0)
        {
            return;
        }

        AiQuotaSettings quota = _session.Settings.Island.AiQuota;
        AiQuotaProviderKind[] stale =
        [
            .. _pendingRevisions.Keys.Where(kind => !quota.IsProviderAttached(kind) || !quota.IsProviderEnabled(kind)),
        ];

        foreach (AiQuotaProviderKind kind in stale)
        {
            _pendingRevisions.Remove(kind);
        }
    }

    private void UpdateActionState(IReadOnlyList<AiQuotaProviderKind> attached, bool enabled)
    {
        // 记账仅对仍在接入清单且处于启用状态的子产品有效；已停用或已移除的子产品先清除再判断。
        PrunePendingRevisions();

        bool pending = IsPending;

        if (!pending)
        {
            _pendingRevisions.Clear();
        }

        RefreshButton.IsEnabled = enabled && !pending && _session.Coordinator is not null;
        RefreshButton.Content = pending ? BuildQueueButtonText() : "立即刷新";
        RemoveButton.IsEnabled = attached.Count > 0;
    }

    /// <summary>取第一条需要提示的子产品问题；正常同步、首次等待都不打扰。</summary>
    private string BuildNotice(
        IReadOnlyList<AiQuotaProviderKind> attached,
        Dictionary<AiQuotaProviderKind, AiQuotaSnapshot> snapshots)
    {
        AiQuotaSettings quota = _session.Settings.Island.AiQuota;

        foreach (AiQuotaProviderKind kind in attached)
        {
            if (!quota.IsProviderEnabled(kind)
                || IsProviderPending(kind)
                || !snapshots.TryGetValue(kind, out AiQuotaSnapshot? snapshot)
                || (snapshot.Succeeded && (!snapshot.IsStale || string.IsNullOrWhiteSpace(snapshot.ErrorMessage))))
            {
                continue;
            }

            string text = AiQuotaSettingsText.FormatBridgeSnapshotStatus(snapshot);

            if (text.Length > 0)
            {
                return text;
            }
        }

        return string.Empty;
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

    /// <summary>桥接未运行时的统一提示，用户主动点击时强制弹出。</summary>
    private void ReportBridgeDown() => PublishNotice(BridgeDownNotice, force: true);

    /// <summary>排队期间按秒刷新按钮上的倒计时；不再排队时停表。</summary>
    private void UpdateQueueButtonCountdown()
    {
        if (!IsPending)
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

        if (!IsPending)
        {
            StopQueueButtonCountdown();
            Refresh();
            return;
        }

        RefreshButton.Content = BuildQueueButtonText();
    }

    private void StopQueueButtonCountdown() => _countdownTimer?.Stop();

    private string BuildQueueButtonText()
    {
        bool awaitingPlan = _pendingRevisions.Keys.Any(
            kind => IsProviderPending(kind)
                && (_session.Coordinator?.IsBridgeRefreshAwaitingPlan(kind) ?? false));

        if (!awaitingPlan)
        {
            return AiQuotaSettingsText.QueueButtonDispatched;
        }

        return AiQuotaSettingsText.FormatBridgeQueueButton(
            _session.Coordinator?.BridgeServer?.LastPlanCheckAt,
            _session.Coordinator?.BridgeServer?.ScriptPollIntervalSeconds,
            DateTimeOffset.Now);
    }

    /// <summary>展开 / 收起明细：标题行始终可见，明细默认收起。</summary>
    private void OnExpandClick(object sender, RoutedEventArgs e)
    {
        _expanded = !_expanded;
        ApplyExpanded();
    }

    /// <summary>点卡片任意空白处也能展开或收起；点开关、按钮与输入框时交给控件自己处理。</summary>
    private void OnCardClick(object sender, MouseButtonEventArgs e)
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
            if (source is ButtonBase or TextBox)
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

    /// <summary>Google 总开关：批量启停已接入的子产品；重新启用时把参与同步的子产品排进队列。</summary>
    private void OnEnableChanged(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        AiQuotaSettings quota = _session.Settings.Island.AiQuota;
        bool enabled = EnableCheck.IsChecked == true;

        if (!quota.SetGoogleProvidersEnabled(enabled))
        {
            return;
        }

        _pendingRevisions.Clear();
        _session.SaveAndApply();

        _bridgeDown = enabled
            && !QueueRefresh(AiQuotaSettingsText.GoogleProviders.Where(quota.IsProviderEnabled));

        if (_bridgeDown)
        {
            ReportBridgeDown();
        }

        Refresh();
        EnabledChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>子产品开关：只影响该子产品是否参与更新，卡片与其余子产品照旧。</summary>
    private void OnProviderEnabledChanged(AiQuotaProviderKind kind, bool enabled)
    {
        if (_loading)
        {
            return;
        }

        AiQuotaSettings quota = _session.Settings.Island.AiQuota;

        if (!quota.SetProviderEnabled(kind, enabled))
        {
            return;
        }

        if (!enabled)
        {
            // 停用的子产品不再等待回传结果，同步清除等待计数，避免按钮保持禁用状态。
            _pendingRevisions.Remove(kind);
        }

        _session.SaveAndApply();

        _bridgeDown = enabled && !QueueRefresh([kind]);

        if (_bridgeDown)
        {
            ReportBridgeDown();
        }

        // 子开关会改变总开关的呈现（全部暂停时总开关也同步关闭），因此整卡重绘一次。
        Refresh();
        EnabledChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>管理服务：打开 Google 模式的添加账号弹窗，随时增减勾选范围或改共享备注。</summary>
    private void OnManageClick(object sender, RoutedEventArgs e)
    {
        var dialog = new AddAccountDialog(_session, googleScopeMode: true);

        if (Window.GetWindow(this) is Window owner)
        {
            dialog.Owner = owner;
        }

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        Refresh();
        ScopesChanged?.Invoke(this, new GoogleScopesChangedEventArgs(dialog.AddedProviders));
    }

    /// <summary>立即刷新：把当前已启用的子产品全部排进手动更新队列，并记下各自的同步版本。</summary>
    private void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        AiQuotaSettings quota = _session.Settings.Island.AiQuota;
        IReadOnlyList<AiQuotaProviderKind> enabled = [.. AiQuotaSettingsText.GoogleProviders.Where(
            kind => quota.IsProviderEnabled(kind) && quota.IsProviderAttached(kind))];

        if (enabled.Count == 0)
        {
            return;
        }

        _bridgeDown = !QueueRefresh(enabled);

        if (_bridgeDown)
        {
            ReportBridgeDown();
        }

        Refresh();
    }

    /// <summary>
    /// 把指定子产品排进桥接的手动更新队列并记下同步版本。
    /// </summary>
    /// <returns>桥接正在运行时为 <see langword="true"/>；未运行时不排队，由窗口顶部浮层提示原因。</returns>
    private bool QueueRefresh(IEnumerable<AiQuotaProviderKind> kinds)
    {
        if (_session.Coordinator is not { BridgeServer: { IsRunning: true } } coordinator)
        {
            return false;
        }

        foreach (AiQuotaProviderKind kind in kinds)
        {
            _pendingRevisions[kind] = coordinator.GetSyncRevision(kind);
            coordinator.RequestBridgeRefresh(kind);
        }

        return true;
    }

    /// <summary>移除账号：停用并移除全部 Google 子产品，丢弃各自额度数据后由页面移除卡片。</summary>
    private void OnRemoveClick(object sender, RoutedEventArgs e)
    {
        AiQuotaSettings quota = _session.Settings.Island.AiQuota;

        if (!quota.DetachAllGoogleProviders())
        {
            return;
        }

        _session.SaveAndApply();

        foreach (AiQuotaProviderKind kind in AiQuotaSettingsText.GoogleProviders)
        {
            _session.Coordinator?.ForgetProvider(kind);
        }

        _pendingRevisions.Clear();
        AccountRemoved?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>「管理服务」保存成功后的回调参数。</summary>
/// <param name="added">本次新接入、需要设置页触发首刷的 Google 子产品。</param>
internal sealed class GoogleScopesChangedEventArgs(IReadOnlyList<AiQuotaProviderKind> added) : EventArgs
{
    /// <summary>本次新接入、需要首刷的子产品；只改了备注或摘除子产品时为空。</summary>
    public IReadOnlyList<AiQuotaProviderKind> AddedProviders { get; } = added;
}
