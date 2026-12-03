using System.Windows;
using System.Windows.Controls;
using Pawland.Core.AiQuota;
using Pawland.Core.Capsules;

namespace Pawland.App.SettingsUi;

/// <summary>
/// 设置窗口的第五个分组：模型用量（ADR-0006、ADR-0007）。
/// </summary>
/// <remarks>
/// <para>页面只负责总开关、已接入账号列表与添加入口：五个来源默认都没有接入，列表初始为空，
/// 后台错峰轮询也不会刷新任何来源，直到用户通过「添加账号」启用其中一个。</para>
/// <para>浏览器远程调试的引导、凭据输入与端口检测都收在 <see cref="AddAccountDialog"/> 里，
/// 页面上不再重复摆一份，避免同一件事有两个入口。</para>
/// <para>卡片的开关只管「是否参与更新」，关掉后卡片以过期样式留在列表里；
/// 只有「断开会话 / 清空 Key」才会清凭据并删掉账号。</para>
/// </remarks>
internal sealed partial class AiQuotaPage : UserControl, ISettingsPage
{
    private readonly SettingsSession _session;
    private readonly Dictionary<AiQuotaProviderKind, ProviderCard> _cards = [];

    private bool _loading = true;

    /// <param name="session">设置会话，提供浏览器定位器、凭据与单源刷新入口。</param>
    public AiQuotaPage(SettingsSession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        InitializeComponent();

        _session = session;
        _session.Updated += OnSessionUpdated;

        Refresh();
        _loading = false;
    }

    /// <inheritdoc />
    public void Refresh()
    {
        bool wasLoading = _loading;
        _loading = true;

        AiQuotaCapsuleSwitch.IsChecked = _session.Settings.Island.AiQuotaCapsuleEnabled;

        _loading = wasLoading;

        UpdateVisibility();
        RebuildCards();
    }

    /// <inheritdoc />
    public void Detach()
    {
        _session.Updated -= OnSessionUpdated;

        foreach (ProviderCard card in _cards.Values)
        {
            card.EnabledChanged -= OnCardEnabledChanged;
            card.AccountRemoved -= OnCardAccountRemoved;
            card.Detach();
        }
    }

    /// <summary>总开关关闭时整块配置隐藏，与天气服务页保持同一口径。</summary>
    private void UpdateVisibility()
    {
        UsageConfigGroup.Visibility = _session.Settings.Island.AiQuotaCapsuleEnabled
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    /// <summary>
    /// 按「账号是否还在」重建列表：凭据存在或配置仍标着启用就保留卡片，
    /// 开关只决定是否参与更新，不再决定卡片去留。
    /// </summary>
    private void RebuildCards()
    {
        ProviderPanel.Children.Clear();

        int added = 0;

        foreach (AiQuotaProviderKind kind in AiQuotaSettingsText.ProviderDisplayOrder)
        {
            if (!HasAccount(kind))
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
    /// 判断某个来源是否还算「已接入账号」：凭据还在（开关可能只是暂停更新），或配置上仍标着启用。
    /// 「断开会话」会同时清掉凭据与启用标记，卡片才会真正消失。
    /// </summary>
    private bool HasAccount(AiQuotaProviderKind kind)
    {
        if (_session.Settings.Island.AiQuota.IsProviderEnabled(kind))
        {
            return true;
        }

        return _session.Composition is { } composition
            && AiQuotaSessionMetadata.HasCredential(composition.Secrets, kind);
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
    /// 添加账号：弹窗里选来源、连浏览器或填 Key，确认后才启用该来源并立即刷一次。
    /// 自动刷新从这一刻开始，之前不会碰任何站点。
    /// </summary>
    private void OnAddAccountClick(object sender, RoutedEventArgs e)
    {
        var dialog = new AddAccountDialog(_session);
        Window? owner = Window.GetWindow(this);

        if (owner is not null)
        {
            dialog.Owner = owner;
        }

        if (dialog.ShowDialog() != true || dialog.AddedProvider is not AiQuotaProviderKind kind)
        {
            return;
        }

        Refresh();

        if (_cards.TryGetValue(kind, out ProviderCard? card))
        {
            _ = card.RefreshAsync();
        }
    }

    private void OnSessionUpdated(object? sender, EventArgs e)
    {
        if (_session.IsClosed)
        {
            return;
        }

        foreach (ProviderCard card in _cards.Values)
        {
            card.Refresh();
        }
    }
}
