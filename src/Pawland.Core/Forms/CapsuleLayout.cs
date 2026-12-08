namespace Pawland.Core.Forms;

/// <summary>收起态灵动岛上按从左到右排列的槽位（ADR-0006）。</summary>
public enum CapsuleSlot
{
    Logo = 0,
    Weather = 1,
    AiQuota = 2,
}

/// <summary>
/// 收起态灵动岛的预设固定尺寸与槽位宽度档位（ADR-0006、ADR-0007）。
/// 窗口仅在槽位开关变化时切换档位，避免每帧变更系统窗口尺寸引发 DWM 闪烁。
/// </summary>
public static class CapsuleLayout
{
    public const double FloatingCapsuleHeight = 36.0;

    /// <summary>物理刘海附着态固定高度（DIP），多出 4 DIP 用于反向圆角过渡。</summary>
    public const double NotchAttachedHeight = 40.0;

    public const double LogoOnlyWidth = 66.0;
    public const double WeatherWidth = 132.0;
    public const double AiWidth = 172.0;
    public const double FullWidth = 238.0;

    /// <summary>AI 槽位固定最小宽度（DIP），防止百分比、积分与余额文本长度变化引发跳动。</summary>
    public const double AiSlotMinWidth = 78.0;

    public static double HeightFor(IslandAppearance appearance)
        => appearance == IslandAppearance.NotchAttached ? NotchAttachedHeight : FloatingCapsuleHeight;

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

    public static double WidthFor(bool weatherEnabled, bool quotaEnabled) => (weatherEnabled, quotaEnabled) switch
    {
        (true, true) => FullWidth,
        (true, false) => WeatherWidth,
        (false, true) => AiWidth,
        _ => LogoOnlyWidth,
    };

    public static double FlyoutGapDipFor(IslandAppearance appearance)
        => appearance == IslandAppearance.NotchAttached ? 0.0 : IslandPlacement.DefaultFlyoutGapDip;
}

/// <summary>
/// 悬停迟滞状态机（ADR-0006）：指针离开胶囊后保留宽限期，
/// 避免经过胶囊与展开卡片之间空隙时卡片立即收起。
/// </summary>
public sealed class HoverLatch
{
    public static readonly TimeSpan DefaultGracePeriod = TimeSpan.FromMilliseconds(180);

    private readonly TimeSpan _gracePeriod;
    private TimeSpan? _leaveTimestamp;

    public HoverLatch(TimeSpan? gracePeriod = null)
    {
        TimeSpan value = gracePeriod ?? DefaultGracePeriod;
        ArgumentOutOfRangeException.ThrowIfLessThan(value, TimeSpan.Zero, nameof(gracePeriod));
        _gracePeriod = value;
    }

    public TimeSpan GracePeriod => _gracePeriod;
    public bool IsPointerInside { get; private set; }
    public bool IsAwaitingDismiss => !IsPointerInside && _leaveTimestamp is not null;

    public void NotifyPointerInside() => Mark(true, timestamp: null);

    public void NotifyPointerOutside(TimeSpan timestamp)
    {
        if (!IsPointerInside && _leaveTimestamp is not null)
        {
            // 已处于宽限期时保留最早离开时刻，防止轮询重复重置计时导致无法收起。
            return;
        }

        Mark(false, timestamp);
    }

    public void Reset() => Mark(false, timestamp: null);

    public bool ShouldDismiss(TimeSpan timestamp)
    {
        if (IsPointerInside || _leaveTimestamp is not TimeSpan leave)
        {
            return false;
        }

        TimeSpan elapsed = timestamp - leave;

        // 防止时间戳回退产生负数差值时误判到期。
        return elapsed >= _gracePeriod && elapsed >= TimeSpan.Zero;
    }

    private void Mark(bool inside, TimeSpan? timestamp)
    {
        IsPointerInside = inside;
        _leaveTimestamp = inside ? null : timestamp;
    }
}
