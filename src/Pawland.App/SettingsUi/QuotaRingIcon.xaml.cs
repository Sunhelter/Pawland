using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Pawland.App.Capsules;
using Pawland.Core.Capsules;
using Pawland.Core.Settings;

namespace Pawland.App.SettingsUi;

/// <summary>
/// 共享额度双环与头像角标控件
/// </summary>
internal sealed partial class QuotaRingIcon : UserControl
{
    private AiQuotaProviderKind? _boundProvider;
    private string? _requestedAvatarUrl;
    private int _avatarRequestVersion;
    private bool _detached;

    public QuotaRingIcon()
    {
        InitializeComponent();
    }

    /// <summary>
    /// 按当前来源快照与头像信息刷新图标状态
    /// </summary>
    public void Update(
        AiQuotaProviderKind provider,
        AiQuotaSnapshot? snapshot,
        string? avatarUrl,
        string? avatarTooltip,
        AvatarCacheService? avatarCache,
        DateTimeOffset now)
    {
        ApplyProviderIcon(provider);

        QuotaRingState ring = CapsuleSummary.ResolveRingState(provider, snapshot, now);
        bool showDualRing = ring.HasAny;

        if (showDualRing)
        {
            RingGauge.HasOuter = ring.HasOuter;
            RingGauge.OuterPercent = ring.OuterPercent ?? 0.0;
            RingGauge.OuterPacePercent = ring.OuterPacePercent;
            RingGauge.OuterColorRole = ring.OuterColor;

            RingGauge.HasInner = ring.HasInner;
            RingGauge.InnerPercent = ring.InnerPercent ?? 0.0;
            RingGauge.InnerPacePercent = ring.InnerPacePercent;
            RingGauge.InnerColorRole = ring.InnerColor;
        }

        RingHost.Visibility = showDualRing ? Visibility.Visible : Visibility.Collapsed;
        CircleHost.Visibility = showDualRing ? Visibility.Collapsed : Visibility.Visible;
        RingHost.ToolTip = showDualRing && !string.IsNullOrEmpty(ring.DetailTooltip) ? ring.DetailTooltip : null;

        UpdateAvatar(provider, avatarUrl, avatarTooltip, avatarCache);
    }

    /// <summary>
    /// 释放异步回调关联并清理头像引用
    /// </summary>
    public void Detach()
    {
        _detached = true;
        _avatarRequestVersion++;
        _requestedAvatarUrl = null;
        AvatarBadge.Fill = null;
        AvatarBadge.Visibility = Visibility.Collapsed;
    }

    private void ApplyProviderIcon(AiQuotaProviderKind provider)
    {
        if (_boundProvider == provider)
        {
            return;
        }

        _boundProvider = provider;
        Geometry geometry = Geometry.Parse(ProviderIcons.Of(provider));
        RingBrandIcon.Data = geometry;
        CircleBrandIcon.Data = geometry;
    }

    private void UpdateAvatar(
        AiQuotaProviderKind provider,
        string? avatarUrl,
        string? avatarTooltip,
        AvatarCacheService? avatarCache)
    {
        string? normalized = AiQuotaSettingsText.IsGoogleProvider(provider)
            ? QuotaAccountConfig.NormalizeAvatarUrl(avatarUrl)
            : null;

        if (normalized is null || avatarCache is null)
        {
            _avatarRequestVersion++;
            _requestedAvatarUrl = null;
            AvatarBadge.Fill = null;
            AvatarBadge.ToolTip = null;
            AvatarBadge.Visibility = Visibility.Collapsed;
            return;
        }

        AvatarBadge.ToolTip = string.IsNullOrWhiteSpace(avatarTooltip) ? null : avatarTooltip.Trim();

        if (string.Equals(_requestedAvatarUrl, normalized, StringComparison.Ordinal)
            && AvatarBadge.Visibility == Visibility.Visible
            && AvatarBadge.Fill is ImageBrush)
        {
            return;
        }

        if (avatarCache.TryGetCached(normalized) is BitmapSource cached)
        {
            _avatarRequestVersion++;
            _requestedAvatarUrl = normalized;
            ApplyAvatarImage(cached);
            return;
        }

        int version = ++_avatarRequestVersion;
        _requestedAvatarUrl = normalized;
        AvatarBadge.Fill = null;
        AvatarBadge.Visibility = Visibility.Collapsed;
        _ = LoadAvatarAsync(avatarCache, normalized, version);
    }

    private async Task LoadAvatarAsync(AvatarCacheService avatarCache, string normalizedUrl, int version)
    {
        BitmapSource? image = await avatarCache.LoadAsync(normalizedUrl);
        if (_detached
            || Dispatcher.HasShutdownStarted
            || image is null
            || version != _avatarRequestVersion
            || !string.Equals(_requestedAvatarUrl, normalizedUrl, StringComparison.Ordinal))
        {
            return;
        }

        ApplyAvatarImage(image);
    }

    private void ApplyAvatarImage(BitmapSource image)
    {
        AvatarBadge.Fill = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
        AvatarBadge.Visibility = Visibility.Visible;
    }
}
