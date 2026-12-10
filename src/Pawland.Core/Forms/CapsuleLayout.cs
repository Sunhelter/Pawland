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
    public const double FloatingCapsuleHeight = 36.0;

    // 多出 4 DIP 用于刘海附着态的反向圆角过渡。
    public const double NotchAttachedHeight = 40.0;

    public const double LogoOnlyWidth = 66.0;
    public const double WeatherWidth = 132.0;
    public const double AiWidth = 172.0;
    public const double FullWidth = 238.0;

    // 固定最小宽度，防止百分比与余额文本变化引发胶囊跳动。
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
/// 悬停迟滞状态机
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

        // _gracePeriod 已保证非负，时间戳回退产生负差值时直接返回 false。
        return timestamp - leave >= _gracePeriod;
    }

    private void Mark(bool inside, TimeSpan? timestamp)
    {
        IsPointerInside = inside;
        _leaveTimestamp = inside ? null : timestamp;
    }
}
