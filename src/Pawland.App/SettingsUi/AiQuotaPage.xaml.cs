using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Pawland.Core.AiQuota;
using Pawland.Core.AiQuota.Bridge;
using Pawland.Core.Capsules;
using Pawland.Core.Security;
using Pawland.Core.Settings;

namespace Pawland.App.SettingsUi;

/// <summary>
/// 设置窗口的第五个分组：模型用量（ADR-0006、ADR-0007、ADR-0008）。
/// </summary>
/// <remarks>
/// <para>页面负责总开关、浏览器同步脚本卡片、已接入账号列表与添加入口：各来源默认都没有接入，
/// 列表初始为空，直到用户通过「添加账号」启用其中一个。</para>
/// <para>网页源的数据由篡改猴脚本经本机回环桥接推送，页面只展示配对状态、端口与最近同步时刻；
/// 安装脚本、一键配对与重置配对都在这一页完成，不再有任何远程调试入口。</para>
/// <para>卡片的开关只管「是否参与更新」，关掉后卡片以过期样式留在列表里；
/// 只有「移除账号 / 清空 Key」才会清凭据并删掉账号。</para>
/// </remarks>
internal sealed partial class AiQuotaPage : UserControl, ISettingsPage
{
    /// <summary>篡改猴脚本在 GreasyFork 上的正式地址。</summary>
    private const string ScriptInstallUrl = "https://greasyfork.org/zh-CN/scripts/608986";

    private readonly SettingsSession _session;
    private readonly Dictionary<AiQuotaProviderKind, ProviderCard> _cards = [];

    /// <summary>「更新间隔」滑块的合并写盘计时器：拖动时只在停下后落盘一次。</summary>
    private readonly DispatcherTimer _updateIntervalTimer;

    private GoogleAccountCard? _googleCard;

    private bool _loading = true;

    /// <param name="session">设置会话，提供配置、桥接状态与单源刷新入口。</param>
    public AiQuotaPage(SettingsSession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        InitializeComponent();

        _session = session;
        _session.Updated += OnSessionUpdated;

        // 端口区间与配置层同源：避开需要管理员权限的低端口，也不越过 ushort 上限。
        BridgePortBox.Minimum = AiQuotaSettings.MinBridgePort;
        BridgePortBox.Maximum = AiQuotaSettings.MaxBridgePort;

        // 更新间隔也按配置层的区间来，滑块的上下限不各写一份。
        UpdateIntervalSlider.Minimum = AiQuotaSettings.MinStaggeredPollIntervalMinutes;
        UpdateIntervalSlider.Maximum = AiQuotaSettings.MaxStaggeredPollIntervalMinutes;

        _updateIntervalTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(240),
        };
        _updateIntervalTimer.Tick += OnUpdateIntervalTick;

        Refresh();
        _loading = false;
    }

    /// <inheritdoc />
    public void Refresh()
    {
        bool wasLoading = _loading;
        _loading = true;

        AiQuotaCapsuleSwitch.IsChecked = _session.Settings.Island.AiQuotaCapsuleEnabled;

        // 脚本同步会频繁触发页面重绘，用户正在改端口时不能把输入框里的值冲掉。
        if (!BridgePortBox.IsKeyboardFocusWithin)
        {
            BridgePortBox.Text = _session.Settings.Island.AiQuota.BridgePort.ToString(CultureInfo.InvariantCulture);
        }

        if (!UpdateIntervalSlider.IsMouseCaptureWithin)
        {
            UpdateIntervalSlider.Value = Math.Clamp(
                _session.Settings.Island.AiQuota.StaggeredPollIntervalMinutes,
                AiQuotaSettings.MinStaggeredPollIntervalMinutes,
                AiQuotaSettings.MaxStaggeredPollIntervalMinutes);
        }

        UpdateUpdateIntervalText();

        _loading = wasLoading;

        UpdateVisibility();
        UpdateBridgeStatus();
        RebuildCards();
    }

    /// <inheritdoc />
    public void Detach()
    {
        _session.Updated -= OnSessionUpdated;

        _updateIntervalTimer.Stop();
        _updateIntervalTimer.Tick -= OnUpdateIntervalTick;

        foreach (ProviderCard card in _cards.Values)
        {
            card.EnabledChanged -= OnCardEnabledChanged;
            card.AccountRemoved -= OnCardAccountRemoved;
            card.Detach();
        }

        if (_googleCard is { } google)
        {
            google.EnabledChanged -= OnCardEnabledChanged;
            google.AccountRemoved -= OnGoogleAccountRemoved;
            google.ScopesChanged -= OnGoogleScopesChanged;
            google.Detach();
            _googleCard = null;
        }
    }

    /// <summary>用默认浏览器打开链接；失败返回 <see langword="false"/>，由调用方给一句轻量提示。</summary>
    /// <param name="url">要打开的地址。</param>
    private static bool TryOpenUrl(string url) => SettingsSession.TryOpenUrl(url);

    /// <summary>总开关关闭时整块配置隐藏，与天气服务页保持同一口径。</summary>
    private void UpdateVisibility()
    {
        UsageConfigGroup.Visibility = _session.Settings.Island.AiQuotaCapsuleEnabled
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    /// <summary>
    /// 刷新「篡改猴同步脚本」的状态行：启动失败优先报原因，其余按配对 + 最近同步展示（ADR-0008）。
    /// </summary>
    /// <remarks>
    /// 状态来自桥接服务的运行态，脚本每推一次快照都会经 <see cref="CapsuleCoordinator.Updated"/>
    /// 走到本页的 <see cref="OnSessionUpdated"/>，因此这里不需要额外轮询。
    /// </remarks>
    private void UpdateBridgeStatus()
    {
        // 状态刷新即代表上一句一次性提示已经过时（配对完成、同步回来、端口换好）。
        ShowBridgeAction(null);

        QuotaBridgeAuth? auth = _session.Coordinator?.BridgeAuth;
        QuotaBridgeServer? bridge = _session.Coordinator?.BridgeServer;

        bool paired = auth?.IsPaired ?? false;
        int port = bridge is { IsRunning: true } ? bridge.BoundPort : 0;
        string? failure = bridge?.FailureReason;
        QuotaBridgeRuntimeState state = bridge?.SyncState ?? QuotaBridgeRuntimeState.Empty;

        BridgeStatusText.Text = AiQuotaSettingsText.FormatBridgeStatus(
            paired,
            port,
            failure,
            state.LastSyncAt,
            state.LastSyncedProvider,
            state.LastScriptVersion,
            state.ScriptPollIntervalSeconds);

        // 用资源引用而不是一次性取画刷：换深浅色时语义色字典会整体替换，圆点要跟着走。
        BridgeStatusDot.SetResourceReference(
            System.Windows.Shapes.Shape.FillProperty,
            AiQuotaSettingsText.IsBridgeAlarm(failure)
                ? "QuotaToneCautionBrush"
                : paired ? "QuotaToneSuccessBrush" : "TextFillColorTertiaryBrush");

        // 同一个位置只露当前能做的动作：未配对是「一键配对」，已配对是「取消配对」。
        // 桥接未启动时配对页根本打不开，配对按钮直接置灰，避免点了没反应。
        PairingActionButton.Content = paired ? "取消配对" : "一键配对";
        PairingActionButton.IsEnabled = auth is not null
            && (paired || bridge is { IsRunning: true });

        // 设置页地址只有桥接真正在监听时才成立，没跑起来就点不动。
        ScriptSettingsButton.IsEnabled = _session.Coordinator?.BridgeSettingsUri is not null;
    }

    /// <summary>显示一句一次性提示（配对失败、已重置配对等），下一次刷新状态时清掉。</summary>
    /// <param name="text">中文提示；为空时隐藏。</param>
    private void ShowBridgeAction(string? text)
    {
        BridgeActionText.Text = text ?? string.Empty;
        BridgeActionText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>
    /// 安装脚本：直接打开 GreasyFork 上的正式发布页，交给篡改猴扩展接管安装。
    /// </summary>
    private void OnInstallScriptClick(object sender, RoutedEventArgs e)
    {
        ShowBridgeAction(TryOpenUrl(ScriptInstallUrl)
            ? "已用默认浏览器打开脚本安装页。"
            : $"无法自动打开浏览器，请手动访问 {ScriptInstallUrl}");
    }

    /// <summary>
    /// 打开脚本设置页：轮询间隔、端口、配对与缓存、账号主动同步与同步日志都在那一页
    /// （本机 <c>/settings</c> 壳页由篡改猴脚本接管渲染，ADR-0008 演进）。
    /// </summary>
    private void OnScriptSettingsClick(object sender, RoutedEventArgs e)
    {
        Uri? uri = _session.Coordinator?.BridgeSettingsUri;

        if (uri is null)
        {
            ShowBridgeAction("本地桥接服务未运行，暂时打不开脚本设置页。请检查端口是否被占用后重试。");
            return;
        }

        ShowBridgeAction(TryOpenUrl(uri.AbsoluteUri)
            ? "已用默认浏览器打开脚本设置页。"
            : $"无法自动打开浏览器，请手动访问 {uri.AbsoluteUri}");
    }

    /// <summary>
    /// 更新间隔滑块：标签即时跟随拇指，写盘合并到停下后的一次，避免拖动时反复重建桥接门控。
    /// </summary>
    private void OnUpdateIntervalChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        // XAML 载入期间也会触发一次：此时右侧文本与提示还没建出来，直接忽略，稍后由 Refresh 填齐文案。
        if (_loading)
        {
            return;
        }

        UpdateUpdateIntervalText();

        _session.Settings.Island.AiQuota.StaggeredPollIntervalMinutes =
            (int)Math.Round(e.NewValue);

        _updateIntervalTimer.Stop();
        _updateIntervalTimer.Start();
    }

    /// <summary>滑块停下后落盘并让宿主生效：新的更新间隔立刻参与桥接的常规任务门控。</summary>
    private void OnUpdateIntervalTick(object? sender, EventArgs e)
    {
        _updateIntervalTimer.Stop();

        string? error = _session.SaveAndApply();
        UpdateIntervalHint.Text = string.IsNullOrEmpty(error) ? BuildUpdateIntervalHint() : error;
    }

    /// <summary>把滑块值写成「N 分钟」，与默认值与区间一起给一句说明。</summary>
    private void UpdateUpdateIntervalText()
    {
        UpdateIntervalText.Text = string.Create(
            CultureInfo.InvariantCulture,
            $"{(int)Math.Round(UpdateIntervalSlider.Value)} 分钟");

        UpdateIntervalHint.Text = BuildUpdateIntervalHint();
    }

    /// <summary>更新间隔的区间说明：上下限与默认值都取自配置层，不在这里另抄一份。</summary>
    private static string BuildUpdateIntervalHint() => string.Create(
        CultureInfo.InvariantCulture,
        $"可调范围 {AiQuotaSettings.MinStaggeredPollIntervalMinutes}–{AiQuotaSettings.MaxStaggeredPollIntervalMinutes} 分钟，默认 {AiQuotaSettings.DefaultStaggeredPollIntervalMinutes} 分钟；改动立即生效，篡改猴脚本按这个节奏逐个领取来源。");

    /// <summary>
    /// 配对动作：未配对时签发配对码并打开配对页，已配对时吊销令牌。
    /// </summary>
    /// <remarks>按钮文案由 <see cref="UpdateBridgeStatus"/> 按状态切换，这里再按状态兜一次底。</remarks>
    private void OnPairingActionClick(object sender, RoutedEventArgs e)
    {
        if (_session.Coordinator?.BridgeAuth is { IsPaired: true })
        {
            OnResetPairing();
            return;
        }

        OnPairScript();
    }

    /// <summary>
    /// 一键配对：签发一次性配对码并打开本地配对页，脚本读到 <c>code</c> 后自动完成配对。
    /// </summary>
    private void OnPairScript()
    {
        Uri? uri = _session.Coordinator?.IssueBridgePairingUri();

        if (uri is null)
        {
            ShowBridgeAction("本地桥接服务未运行，无法生成配对页。请检查端口是否被占用后重试。");
            return;
        }

        ShowBridgeAction(TryOpenUrl(uri.AbsoluteUri)
            ? "已打开配对页，篡改猴脚本会自动读取配对码完成配对。"
            : "无法自动打开浏览器，请检查默认浏览器设置后重试。");
    }

    /// <summary>取消配对：吊销本地令牌，脚本下次请求会被拒并自行清掉本地令牌。</summary>
    private void OnResetPairing()
    {
        if (_session.Coordinator?.BridgeAuth is not { } auth)
        {
            ShowBridgeAction("本次会话未装载桥接状态机，无法取消配对。");
            return;
        }

        auth.ResetToken();

        // 重置后脚本连不上，排队中的手动任务也不会再执行：一并清掉并立即重绘卡片，按钮才不会继续灰着。
        _session.Coordinator?.ClearBridgeRefreshQueue();
        UpdateBridgeStatus();

        foreach (ProviderCard card in _cards.Values)
        {
            card.Refresh();
        }

        // 聚合卡片的「已加入更新队列」也靠租约/版本恢复：清队列后必须立刻重绘，按钮才不会继续灰着。
        _googleCard?.Refresh();

        // 服务端已吊销令牌，脚本下一轮请求会收到 401 并自己清掉本地配对，不必让用户去脚本菜单手动操作。
        ShowBridgeAction("已取消配对，脚本下次请求会提示重新配对；在这里点「一键配对」即可再次接入。");
    }

    /// <summary>
    /// 端口提交：夹到 [1024, 65535] 后写盘并让宿主重建监听；非法输入回填当前有效值。
    /// </summary>
    private void OnBridgePortCommitted(object? sender, EventArgs e)
    {
        if (_loading)
        {
            return;
        }

        AiQuotaSettings quota = _session.Settings.Island.AiQuota;

        if (!int.TryParse(BridgePortBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int port)
            || port is < AiQuotaSettings.MinBridgePort or > AiQuotaSettings.MaxBridgePort)
        {
            BridgePortBox.Text = quota.BridgePort.ToString(CultureInfo.InvariantCulture);
            ShowBridgeAction(
                $"端口需要是 {AiQuotaSettings.MinBridgePort} 到 {AiQuotaSettings.MaxBridgePort} 之间的整数。");
            return;
        }

        if (port == quota.BridgePort)
        {
            BridgePortBox.Text = port.ToString(CultureInfo.InvariantCulture);
            return;
        }

        quota.BridgePort = port;
        string? error = _session.SaveAndApply();

        if (!string.IsNullOrEmpty(error))
        {
            ShowBridgeAction(error);
            return;
        }

        // 重建监听是同步完成的（旧监听先停再绑新端口），这里立刻就能读到结果。
        BridgePortBox.Text = port.ToString(CultureInfo.InvariantCulture);
        UpdateBridgeStatus();

        // 新端口没绑上时状态行已经在报原因，别再说「已改用端口」，两句话会互相打脸。
        ShowBridgeAction(_session.Coordinator?.BridgeServer is { IsRunning: true }
            ? $"已改用端口 {port.ToString(CultureInfo.InvariantCulture)}，记得在脚本菜单里同步端口。"
            : "新端口未能启动监听，请检查是否被其他程序占用。");
    }

    /// <summary>
    /// 按「账号是否还在」重建列表：Google 系合成一张聚合卡片放在最前，
    /// 其余来源各自一张卡片；开关只决定是否参与更新，不再决定卡片去留。
    /// </summary>
    /// <remarks>
    /// 升级前只单独接入了 Gemini 或 Antigravity 的配置同样落在聚合卡片里：
    /// 去留只看 <c>AttachedProviders</c>，所以旧备注与启用状态都不会丢。
    /// </remarks>
    private void RebuildCards()
    {
        ProviderPanel.Children.Clear();
        PruneGoogleCards();

        int added = 0;

        if (_session.Settings.Island.AiQuota.HasAnyAttachedGoogleProvider())
        {
            GoogleAccountCard google = GetOrCreateGoogleCard();
            google.Refresh();
            ProviderPanel.Children.Add(google);
            added++;
        }

        foreach (AiQuotaProviderKind kind in AiQuotaSettingsText.ProviderDisplayOrder)
        {
            if (AiQuotaSettingsText.IsGoogleProvider(kind) || !HasAccount(kind))
            {
                continue;
            }

            ProviderCard card = GetOrCreateCard(kind);
            card.Refresh();
            ProviderPanel.Children.Add(card);
            added++;
        }

        EmptyStateCard.Visibility = added == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// 判断某个来源是否还算「已接入账号」：记在已接入清单里、配置上仍标着启用，或 OpenCode Go 的 Key 仍在。
    /// </summary>
    /// <remarks>
    /// 网页源没有本地凭据可判断，靠 <c>AttachedProviders</c> 这份持久清单：关掉卡片开关只是暂停更新，
    /// 卡片仍按过期样式留在列表里；只有「移除账号 / 清空 Key」才会把它从清单和列表里一起摘掉。
    /// </remarks>
    private bool HasAccount(AiQuotaProviderKind kind)
    {
        AiQuotaSettings quota = _session.Settings.Island.AiQuota;

        if (quota.IsProviderAttached(kind) || quota.IsProviderEnabled(kind))
        {
            return true;
        }

        return kind == AiQuotaProviderKind.OpenCodeGo && HasSavedApiKey();
    }

    /// <summary>OpenCode Go 的 Key 是否还在；读取失败按「没有」处理，只影响卡片去留。</summary>
    private bool HasSavedApiKey()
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

    /// <summary>
    /// 丢弃早年按单来源建出来的 Google 卡片：聚合后它们不再进列表，
    /// 留着只会在每次快照推送时白跑一遍重绘。
    /// </summary>
    private void PruneGoogleCards()
    {
        foreach (AiQuotaProviderKind kind in AiQuotaSettingsText.GoogleProviders)
        {
            if (!_cards.Remove(kind, out ProviderCard? stale))
            {
                continue;
            }

            stale.EnabledChanged -= OnCardEnabledChanged;
            stale.AccountRemoved -= OnCardAccountRemoved;
            stale.Detach();
        }
    }

    /// <summary>取或建 Google 聚合卡片，事件只在第一次创建时挂一次。</summary>
    private GoogleAccountCard GetOrCreateGoogleCard()
    {
        if (_googleCard is { } existing)
        {
            return existing;
        }

        var card = new GoogleAccountCard(_session);
        card.EnabledChanged += OnCardEnabledChanged;
        card.AccountRemoved += OnGoogleAccountRemoved;
        card.ScopesChanged += OnGoogleScopesChanged;
        _googleCard = card;
        return card;
    }

    private ProviderCard GetOrCreateCard(AiQuotaProviderKind kind)
    {
        if (_cards.TryGetValue(kind, out ProviderCard? existing))
        {
            return existing;
        }

        var card = new ProviderCard(kind, AiQuotaSettingsText.ProviderName(kind), _session);
        card.EnabledChanged += OnCardEnabledChanged;
        card.AccountRemoved += OnCardAccountRemoved;
        _cards.Add(kind, card);
        return card;
    }

    /// <summary>卡片开关切换：只影响是否参与更新，卡片仍留在列表里，这里同步各卡片的展示。</summary>
    private void OnCardEnabledChanged(object? sender, EventArgs e)
    {
        if (_session.IsClosed)
        {
            return;
        }

        foreach (ProviderCard card in _cards.Values)
        {
            card.Refresh();
        }

        _googleCard?.Refresh();
    }

    /// <summary>聚合卡片被移除：解绑、丢弃引用后重建列表，一张子产品都不剩时退回空状态。</summary>
    private void OnGoogleAccountRemoved(object? sender, EventArgs e)
    {
        if (_session.IsClosed)
        {
            return;
        }

        if (_googleCard is { } google)
        {
            google.EnabledChanged -= OnCardEnabledChanged;
            google.AccountRemoved -= OnGoogleAccountRemoved;
            google.ScopesChanged -= OnGoogleScopesChanged;
            google.Detach();
            _googleCard = null;
        }

        RebuildCards();
    }

    /// <summary>
    /// 「管理服务」保存成功：勾选范围可能增减子产品，先按最新配置重建列表，
    /// 再把本次新接入的子产品排进桥接队列做首刷。
    /// </summary>
    private void OnGoogleScopesChanged(object? sender, GoogleScopesChangedEventArgs e)
    {
        if (_session.IsClosed)
        {
            return;
        }

        RebuildCards();

        if (e.AddedProviders.Count > 0)
        {
            _googleCard?.QueueFirstRefresh(e.AddedProviders);
        }
    }

    /// <summary>账号被删除：把卡片从列表与缓存里摘掉，只剩一个空状态时显示空状态。</summary>
    private void OnCardAccountRemoved(object? sender, EventArgs e)
    {
        if (_session.IsClosed)
        {
            return;
        }

        if (sender is ProviderCard card)
        {
            card.EnabledChanged -= OnCardEnabledChanged;
            card.AccountRemoved -= OnCardAccountRemoved;
            card.Detach();
            _cards.Remove(card.Kind);
        }

        RebuildCards();
    }

    /// <summary>收起态额度槽位的总开关：关闭后不再轮播，也不再调度后台轮询。</summary>
    private void OnCapsuleEnabledChanged(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        _session.Settings.Island.AiQuotaCapsuleEnabled = AiQuotaCapsuleSwitch.IsChecked == true;
        _session.SaveAndApply();
        UpdateVisibility();
    }

    /// <summary>
    /// 添加账号：弹窗里选来源、按引导在浏览器登录或填 Key，确认后才启用该来源并排入同步队列。
    /// </summary>
    private void OnAddAccountClick(object sender, RoutedEventArgs e)
    {
        var dialog = new AddAccountDialog(_session);
        Window? owner = Window.GetWindow(this);

        if (owner is not null)
        {
            dialog.Owner = owner;
        }

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        // 关窗就重绘：只改共享备注、或只摘掉某个子服务时 AddedProviders 是空的，但卡片内容已经变了。
        Refresh();

        var googleAdded = new List<AiQuotaProviderKind>();

        // 网页源只是排队，OpenCode Go 才真的发请求：两条路径交给各自的卡片处理。
        foreach (AiQuotaProviderKind kind in dialog.AddedProviders)
        {
            if (AiQuotaSettingsText.IsGoogleProvider(kind))
            {
                googleAdded.Add(kind);
                continue;
            }

            if (_cards.TryGetValue(kind, out ProviderCard? card))
            {
                _ = card.RefreshAsync();
            }
        }

        // 一次把 Google 子产品全部排队，不必每项都触发一遍卡片重建。
        if (googleAdded.Count > 0)
        {
            _googleCard?.QueueFirstRefresh(googleAdded);
        }
    }

    private void OnSessionUpdated(object? sender, EventArgs e)
    {
        if (_session.IsClosed)
        {
            return;
        }

        // 脚本每推一次快照都会走到这里：状态行与各卡片一起按最新数据重绘。
        UpdateBridgeStatus();

        foreach (ProviderCard card in _cards.Values)
        {
            card.Refresh();
        }

        _googleCard?.Refresh();
    }
}
