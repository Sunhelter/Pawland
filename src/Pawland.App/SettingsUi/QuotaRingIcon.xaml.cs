using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Pawland.App.Capsules;
using Pawland.App.Shell;
using Pawland.Core.AiQuota.Providers;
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
    /// 按当前来源快照、展示风格与头像信息刷新图标状态
    /// </summary>
    public void Update(
        AiQuotaProviderKind provider,
        AiQuotaSnapshot? snapshot,
        AiQuotaDisplayStyle displayStyle,
        string? avatarUrl,
        string? avatarTooltip,
        AvatarCacheService? avatarCache,
        DateTimeOffset now)
    {
        ApplyProviderIcon(provider);

        bool showDualRing = false;
        string? ringTooltip = null;

        if (displayStyle == AiQuotaDisplayStyle.DualRing && snapshot is not null)
        {
            if (provider == AiQuotaProviderKind.WorkBuddy)
            {
                showDualRing = TryApplyCreditBucketRing(
                    snapshot,
                    WorkBuddyQuotaProvider.ExpiringSoonLabel,
                    WorkBuddyQuotaProvider.RemainingCreditsLabel,
                    "积分",
                    out ringTooltip);
            }
            else if (provider == AiQuotaProviderKind.AiStudioBillingWeb)
            {
                showDualRing = TryApplyCreditBucketRing(
                    snapshot,
                    AiStudioBillingWebQuotaProvider.ExpiringSoonLabel,
                    AiStudioBillingWebQuotaProvider.AvailableBalanceLabel,
                    "余额",
                    out ringTooltip);
            }
            else if (!CapsuleSummary.IsBalanceProvider(provider))
            {
                showDualRing = TryApplyPercentageRing(provider, snapshot, now, out ringTooltip);
            }
        }

        RingHost.Visibility = showDualRing ? Visibility.Visible : Visibility.Collapsed;
        CircleHost.Visibility = showDualRing ? Visibility.Collapsed : Visibility.Visible;
        RingHost.ToolTip = showDualRing && !string.IsNullOrEmpty(ringTooltip) ? ringTooltip : null;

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

        string brushKey = ResolveBrandBrushKey(provider);
        RingBrandIcon.SetResourceReference(Shape.FillProperty, brushKey);
        CircleBrandIcon.SetResourceReference(Shape.FillProperty, brushKey);
    }

    private static string ResolveBrandBrushKey(AiQuotaProviderKind provider) => provider switch
    {
        AiQuotaProviderKind.GeminiWeb
            or AiQuotaProviderKind.DeepSeekWeb
            or AiQuotaProviderKind.GoogleFlowWeb
            or AiQuotaProviderKind.AiStudioBillingWeb => "AccentTextFillColorPrimaryBrush",
        AiQuotaProviderKind.WorkBuddy => QuotaTonePalette.InfoFillBrushKey,
        _ => "TextFillColorPrimaryBrush",
    };

    private bool TryApplyCreditBucketRing(
        AiQuotaSnapshot snapshot,
        string expiringLabel,
        string remainingLabel,
        string remainingSubject,
        out string? tooltip)
    {
        QuotaWindow? expiringWindow = null;
        QuotaWindow? remainingWindow = null;

        foreach (QuotaWindow window in snapshot.VisibleWindows())
        {
            if (window is null)
            {
                continue;
            }

            if (string.Equals(window.Label, expiringLabel, StringComparison.Ordinal))
            {
                expiringWindow ??= window;
            }
            else if (string.Equals(window.Label, remainingLabel, StringComparison.Ordinal))
            {
                remainingWindow ??= window;
            }
        }

        double? expiringUsed = UsedPercentOrNull(expiringWindow);
        double? remainingUsed = UsedPercentOrNull(remainingWindow);

        if (!expiringUsed.HasValue && !remainingUsed.HasValue)
        {
            tooltip = null;
            return false;
        }

        RingGauge.OuterPacePercent = null;
        RingGauge.InnerPacePercent = null;

        if (expiringUsed.HasValue && remainingUsed.HasValue)
        {
            RingGauge.HasOuter = true;
            RingGauge.OuterPercent = expiringUsed.Value;
            RingGauge.SetResourceReference(DualRingGauge.OuterBrushOverrideProperty, "QuotaToneCautionBrush");

            RingGauge.HasInner = true;
            RingGauge.InnerPercent = remainingUsed.Value;
            RingGauge.SetResourceReference(DualRingGauge.InnerBrushOverrideProperty, QuotaTonePalette.InfoFillBrushKey);

            tooltip = string.Create(
                CultureInfo.InvariantCulture,
                $"外环 7 天内过期已用 {(int)Math.Round(expiringUsed.Value, MidpointRounding.AwayFromZero)}% · 内环 {remainingSubject}已用 {(int)Math.Round(remainingUsed.Value, MidpointRounding.AwayFromZero)}%");
            return true;
        }

        if (remainingUsed.HasValue)
        {
            RingGauge.HasOuter = true;
            RingGauge.OuterPercent = remainingUsed.Value;
            RingGauge.SetResourceReference(DualRingGauge.OuterBrushOverrideProperty, QuotaTonePalette.InfoFillBrushKey);

            RingGauge.HasInner = false;
            RingGauge.InnerPercent = 0.0;
            RingGauge.ClearValue(DualRingGauge.InnerBrushOverrideProperty);

            tooltip = string.Create(
                CultureInfo.InvariantCulture,
                $"外环 {remainingSubject}已用 {(int)Math.Round(remainingUsed.Value, MidpointRounding.AwayFromZero)}%");
            return true;
        }

        RingGauge.HasOuter = true;
        RingGauge.OuterPercent = expiringUsed!.Value;
        RingGauge.SetResourceReference(DualRingGauge.OuterBrushOverrideProperty, "QuotaToneCautionBrush");

        RingGauge.HasInner = false;
        RingGauge.InnerPercent = 0.0;
        RingGauge.ClearValue(DualRingGauge.InnerBrushOverrideProperty);

        tooltip = string.Create(
            CultureInfo.InvariantCulture,
            $"外环 7 天内过期已用 {(int)Math.Round(expiringUsed.Value, MidpointRounding.AwayFromZero)}%");
        return true;
    }

    private bool TryApplyPercentageRing(
        AiQuotaProviderKind provider,
        AiQuotaSnapshot snapshot,
        DateTimeOffset now,
        out string? tooltip)
    {
        IReadOnlyList<QuotaWindow> scope = QuotaWindowClassifier.SelectTightestGroup(snapshot.VisibleWindows());
        RingWindows rings = QuotaWindowClassifier.SelectRingWindows(scope);

        double? outerUsed = UsedPercentOrNull(rings.Rolling);
        double? innerUsed = provider == AiQuotaProviderKind.StitchWeb ? null : UsedPercentOrNull(rings.Weekly);

        if (!outerUsed.HasValue && !innerUsed.HasValue)
        {
            tooltip = null;
            return false;
        }

        double? outerPace = outerUsed.HasValue ? QuotaCyclePace.ElapsedPercent(rings.Rolling, now) : null;
        double? innerPace = innerUsed.HasValue ? QuotaCyclePace.ElapsedPercent(rings.Weekly, now) : null;

        RingGauge.ClearValue(DualRingGauge.OuterBrushOverrideProperty);
        RingGauge.ClearValue(DualRingGauge.InnerBrushOverrideProperty);

        RingGauge.HasOuter = outerUsed.HasValue;
        RingGauge.OuterPercent = outerUsed ?? 0.0;
        RingGauge.OuterPacePercent = outerPace;

        RingGauge.HasInner = innerUsed.HasValue;
        RingGauge.InnerPercent = innerUsed ?? 0.0;
        RingGauge.InnerPacePercent = innerPace;

        var builder = new StringBuilder();
        if (outerUsed.HasValue && rings.Rolling is not null)
        {
            AppendRingTooltipPart(builder, "外环", rings.Rolling, outerUsed.Value, outerPace);
        }

        if (innerUsed.HasValue && rings.Weekly is not null)
        {
            if (builder.Length > 0)
            {
                builder.Append(" · ");
            }

            AppendRingTooltipPart(builder, "内环", rings.Weekly, innerUsed.Value, innerPace);
        }

        tooltip = builder.Length > 0 ? builder.ToString() : null;
        return true;
    }

    private static void AppendRingTooltipPart(
        StringBuilder builder,
        string ringName,
        QuotaWindow window,
        double usedPercent,
        double? pacePercent)
    {
        int usedInt = (int)Math.Round(usedPercent, MidpointRounding.AwayFromZero);
        builder.Append(CultureInfo.InvariantCulture, $"{ringName} {CapsuleSummary.CompactLabel(window)} {usedInt}%");

        if (pacePercent is double pace && double.IsFinite(pace))
        {
            int paceInt = (int)Math.Round(Math.Clamp(pace, 0.0, 100.0), MidpointRounding.AwayFromZero);
            builder.Append(CultureInfo.InvariantCulture, $"（时间 {paceInt}%）");
        }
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

    private static double? UsedPercentOrNull(QuotaWindow? window)
        => window?.RemainingPercent is double percent && double.IsFinite(percent)
            ? Math.Clamp(QuotaUsage.UsedPercent(percent) ?? 0.0, 0.0, 100.0)
            : null;
}
