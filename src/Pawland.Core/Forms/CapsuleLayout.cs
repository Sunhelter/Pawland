using Pawland.Core.Capsules;

namespace Pawland.Core.Forms;

/// <summary>
/// 灵动岛槽位顺序
/// </summary>
public enum CapsuleSlot
{
    Logo = 0,
    Weather = 1,
    AiQuota = 2,
}

/// <summary>
/// 灵动岛预设尺寸档位
/// </summary>
public static class CapsuleLayout
{
    public const double FloatingIslandHeight = 36.0;

    // 多出 4 DIP 用于刘海附着态的反向圆角过渡。
    public const double NotchAttachedHeight = 40.0;

    // 内容层左右内边距，与设计稿的 14 px 对齐。
    public const double ContentPadding = 14.0;

    public const double LogoSize = 20.0;

    public const double SlotGap = 10.0;

    public const double DividerWidth = 1.0;

    // 分隔线左侧间距 + 线宽 + 右侧间距合计 22 px，确保档位宽度保持偶数。
    public const double DividerLead = 11.0;

    public const double DividerTrail = 10.0;

    // 14 px 图标 + 等宽温度（含负两位数） + 6 px 过期圆点的固定占位。
    public const double WeatherSlotWidth = 72.0;

    // 单源轮播内容：14 px 图标 + 「5h 100% · 周 100%」两档最宽文本。
    public const double AiCarouselContentWidth = 118.0;

    // 过期缓存圆点连同左间距固定占位，降级时不产生内容位移。
    public const double AiStaleDotWidth = 12.0;

    public const double AiCarouselSlotWidth = AiCarouselContentWidth + AiStaleDotWidth;

    // 双环风格下的单源轮播：与余额单卡等宽并预留圆点占位，在双环与余额来源间切换不跳宽。
    public const double AiCarouselDualRingSlotWidth = AiSpreadBalanceWidth + AiStaleDotWidth;

    // 全部铺开：24 px 迷你双环与余额数字按启用来源数量并排。
    public const double AiSpreadRingWidth = 24.0;

    public const double AiSpreadRingGap = 6.0;

    public const double AiSpreadBalanceWidth = 72.0;

    public const double AiSpreadBalanceGap = 8.0;

    public const double AiSpreadGroupGap = 10.0;

    // 无启用来源时的紧凑占位宽度。
    public const double AiSpreadPlaceholderWidth = 56.0;

    // 刘海附着态两侧反向圆角各占的水平内边距。
    public const double NotchHorizontalFlareDip = 8.0;

    public static double HeightFor(IslandAppearance appearance)
        => appearance == IslandAppearance.NotchAttached ? NotchAttachedHeight : FloatingIslandHeight;

    public static IReadOnlyList<CapsuleSlot> SlotsFor(bool weatherEnabled, bool quotaEnabled)
    {
        var slots = new List<CapsuleSlot>(3) { CapsuleSlot.Logo };

        if (weatherEnabled)
        {
            slots.Add(CapsuleSlot.Weather);
        }

        if (quotaEnabled)
        {
            slots.Add(CapsuleSlot.AiQuota);
        }

        return slots;
    }

    public static bool HasSlot(bool weatherEnabled, bool quotaEnabled, CapsuleSlot slot) => slot switch
    {
        CapsuleSlot.Logo => true,
        CapsuleSlot.Weather => weatherEnabled,
        CapsuleSlot.AiQuota => quotaEnabled,
        _ => false,
    };

    /// <summary>
    /// 按展示模式计算模型用量槽位宽度
    /// </summary>
    public static double AiSlotWidthFor(
        AiQuotaCapsuleDisplayMode displayMode,
        int ringCount,
        int balanceCount,
        AiQuotaDisplayStyle displayStyle = AiQuotaDisplayStyle.Numeric)
    {
        if (displayMode != AiQuotaCapsuleDisplayMode.AllSpread)
        {
            return displayStyle == AiQuotaDisplayStyle.DualRing
                ? AiCarouselDualRingSlotWidth
                : AiCarouselSlotWidth;
        }

        int rings = Math.Max(ringCount, 0);
        int balances = Math.Max(balanceCount, 0);

        if (rings == 0 && balances == 0)
        {
            return AiSpreadPlaceholderWidth + AiStaleDotWidth;
        }

        double width = (rings * AiSpreadRingWidth) + (Math.Max(rings - 1, 0) * AiSpreadRingGap);
        width += (balances * AiSpreadBalanceWidth) + (Math.Max(balances - 1, 0) * AiSpreadBalanceGap);

        // 双环组与余额组之间单独留一次间距。
        if (rings > 0 && balances > 0)
        {
            width += AiSpreadGroupGap;
        }

        return width + AiStaleDotWidth;
    }

    /// <summary>
    /// 按展示模式与自定义条目顺序计算模型用量槽位宽度
    /// </summary>
    public static double AiSlotWidthFor(
        AiQuotaCapsuleDisplayMode displayMode,
        IReadOnlyList<bool> isBalanceItems,
        AiQuotaDisplayStyle displayStyle = AiQuotaDisplayStyle.Numeric)
    {
        ArgumentNullException.ThrowIfNull(isBalanceItems);

        if (displayMode != AiQuotaCapsuleDisplayMode.AllSpread)
        {
            return displayStyle == AiQuotaDisplayStyle.DualRing
                ? AiCarouselDualRingSlotWidth
                : AiCarouselSlotWidth;
        }

        if (isBalanceItems.Count == 0)
        {
            return AiSpreadPlaceholderWidth + AiStaleDotWidth;
        }

        double width = 0.0;

        for (int index = 0; index < isBalanceItems.Count; index++)
        {
            bool isBalance = isBalanceItems[index];
            width += isBalance ? AiSpreadBalanceWidth : AiSpreadRingWidth;

            if (index > 0)
            {
                bool previousIsBalance = isBalanceItems[index - 1];
                width += previousIsBalance == isBalance
                    ? (isBalance ? AiSpreadBalanceGap : AiSpreadRingGap)
                    : AiSpreadGroupGap;
            }
        }

        return width + AiStaleDotWidth;
    }

    /// <summary>
    /// 按外观与展示模式计算胶囊宽度
    /// </summary>
    public static double WidthFor(
        IslandAppearance appearance,
        bool weatherEnabled,
        bool quotaEnabled,
        AiQuotaCapsuleDisplayMode displayMode,
        int ringCount,
        int balanceCount,
        AiQuotaDisplayStyle displayStyle = AiQuotaDisplayStyle.Numeric)
        => ComposeWidth(
            appearance,
            weatherEnabled,
            quotaEnabled,
            AiSlotWidthFor(displayMode, ringCount, balanceCount, displayStyle));

    /// <summary>
    /// 按外观、展示模式与自定义条目顺序计算胶囊宽度
    /// </summary>
    public static double WidthFor(
        IslandAppearance appearance,
        bool weatherEnabled,
        bool quotaEnabled,
        AiQuotaCapsuleDisplayMode displayMode,
        IReadOnlyList<bool> isBalanceItems,
        AiQuotaDisplayStyle displayStyle = AiQuotaDisplayStyle.Numeric)
        => ComposeWidth(
            appearance,
            weatherEnabled,
            quotaEnabled,
            AiSlotWidthFor(displayMode, isBalanceItems, displayStyle));

    private static double ComposeWidth(
        IslandAppearance appearance,
        bool weatherEnabled,
        bool quotaEnabled,
        double aiSlotWidth)
    {
        double width = (ContentPadding * 2.0) + LogoSize;

        if (weatherEnabled)
        {
            width += SlotGap + WeatherSlotWidth;
        }

        if (quotaEnabled)
        {
            // 天气与用量同时出现时才画分隔线。
            width += weatherEnabled ? DividerLead + DividerWidth + DividerTrail : SlotGap;
            width += aiSlotWidth;
        }

        // 各分量均为偶数，叠加两侧各 8 px 反向圆角余量后仍是偶数。
        return appearance == IslandAppearance.NotchAttached
            ? width + (NotchHorizontalFlareDip * 2.0)
            : width;
    }

    // 刘海附着态同样保留间距，避免卡片顶边与岛体圆角贴成一片。
    public static double FlyoutGapDipFor(IslandAppearance appearance)
        => IslandPlacement.DefaultFlyoutGapDip;

    /// <summary>
    /// 按胶囊内水平逻辑坐标判定命中的槽位
    /// </summary>
    public static CapsuleSlot SlotAt(
        double localXDip,
        IslandAppearance appearance,
        bool weatherEnabled,
        bool quotaEnabled)
    {
        if (!double.IsFinite(localXDip))
        {
            return CapsuleSlot.Logo;
        }

        double inset = appearance == IslandAppearance.NotchAttached
            ? ContentPadding + NotchHorizontalFlareDip
            : ContentPadding;
        double afterLogo = inset + LogoSize;

        // 图标与首槽位之间的间距按中点划分，避免靠近边缘时误落回图标区。
        double firstSlotBoundary = afterLogo + (SlotGap / 2.0);
        if (localXDip < firstSlotBoundary)
        {
            return CapsuleSlot.Logo;
        }

        if (weatherEnabled && quotaEnabled)
        {
            double dividerCenter = afterLogo + SlotGap + WeatherSlotWidth + DividerLead + (DividerWidth / 2.0);
            return localXDip < dividerCenter ? CapsuleSlot.Weather : CapsuleSlot.AiQuota;
        }

        if (weatherEnabled)
        {
            return CapsuleSlot.Weather;
        }

        if (quotaEnabled)
        {
            return CapsuleSlot.AiQuota;
        }

        return CapsuleSlot.Logo;
    }
}

/// <summary>
/// 悬停迟滞状态机
/// </summary>
public sealed class HoverLatch
{
    public static readonly TimeSpan DefaultGracePeriod = TimeSpan.FromMilliseconds(180);
    public static readonly TimeSpan DefaultInteractionGracePeriod = TimeSpan.FromMilliseconds(600);

    private readonly TimeSpan _gracePeriod;
    private TimeSpan _activeGracePeriod;
    private TimeSpan? _leaveTimestamp;

    public HoverLatch(TimeSpan? gracePeriod = null)
    {
        TimeSpan value = gracePeriod ?? DefaultGracePeriod;
        ArgumentOutOfRangeException.ThrowIfLessThan(value, TimeSpan.Zero, nameof(gracePeriod));
        _gracePeriod = value;
        _activeGracePeriod = value;
    }

    public TimeSpan GracePeriod => _gracePeriod;
    public TimeSpan EffectiveGracePeriod => _activeGracePeriod;
    public bool IsPointerInside { get; private set; }
    public bool IsAwaitingDismiss => !IsPointerInside && _leaveTimestamp is not null;

    public void NotifyPointerInside()
    {
        // 仅在指针从外部重新进入时恢复默认宽限，避免交互后卡片收缩前的轮询提前清零延寿。
        if (!IsPointerInside)
        {
            _activeGracePeriod = _gracePeriod;
        }

        Mark(true, timestamp: null);
    }

    public void NotifyPointerOutside(TimeSpan timestamp)
    {
        if (!IsPointerInside && _leaveTimestamp is not null)
        {
            // 已处于宽限期时保留最早离开时刻，防止轮询重复重置计时导致无法收起。
            return;
        }

        Mark(false, timestamp);
    }

    /// <summary>
    /// 交互触发后延长本次离开宽限期
    /// </summary>
    public void NotifyInteraction(TimeSpan timestamp, TimeSpan? extendedGrace = null)
    {
        TimeSpan requested = extendedGrace ?? DefaultInteractionGracePeriod;
        ArgumentOutOfRangeException.ThrowIfLessThan(requested, TimeSpan.Zero, nameof(extendedGrace));

        TimeSpan effective = requested > _gracePeriod ? requested : _gracePeriod;
        if (effective > _activeGracePeriod)
        {
            _activeGracePeriod = effective;
        }

        if (!IsPointerInside && _leaveTimestamp is TimeSpan leave && timestamp > leave)
        {
            _leaveTimestamp = timestamp;
        }
    }

    public void Reset()
    {
        _activeGracePeriod = _gracePeriod;
        Mark(false, timestamp: null);
    }

    public bool ShouldDismiss(TimeSpan timestamp)
    {
        if (IsPointerInside || _leaveTimestamp is not TimeSpan leave)
        {
            return false;
        }

        // _activeGracePeriod 已保证非负，时间戳回退产生负差值时直接返回 false。
        return timestamp - leave >= _activeGracePeriod;
    }

    private void Mark(bool inside, TimeSpan? timestamp)
    {
        IsPointerInside = inside;
        _leaveTimestamp = inside ? null : timestamp;
    }
}
