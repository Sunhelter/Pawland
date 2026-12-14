using System.Globalization;

namespace Pawland.Core.Capsules;

/// <summary>
/// 展开卡片页面
/// </summary>
public enum FlyoutPage
{
    Weather = 0,
    Quota = 1,
}

/// <summary>
/// 展开卡片页面可用性与切换
/// </summary>
public static class FlyoutPager
{
    public static bool IsAvailable(FlyoutPage page, bool weatherEnabled, bool quotaEnabled)
        => page switch
        {
            FlyoutPage.Weather => weatherEnabled,
            FlyoutPage.Quota => quotaEnabled,
            _ => false,
        };

    public static int Count(bool weatherEnabled, bool quotaEnabled)
        => (weatherEnabled ? 1 : 0) + (quotaEnabled ? 1 : 0);

    // 仅两个模块同时展示时才提供切页控件。
    public static bool ShowsPager(bool weatherEnabled, bool quotaEnabled)
        => weatherEnabled && quotaEnabled;

    /// <summary>
    /// 解析当前可停留的有效页
    /// </summary>
    public static FlyoutPage? Resolve(bool weatherEnabled, bool quotaEnabled, FlyoutPage? preferred)
    {
        if (preferred is FlyoutPage page && IsAvailable(page, weatherEnabled, quotaEnabled))
        {
            return page;
        }

        if (weatherEnabled)
        {
            return FlyoutPage.Weather;
        }

        return quotaEnabled ? FlyoutPage.Quota : null;
    }

    /// <summary>
    /// 按位移方向取相邻有效页
    /// </summary>
    public static FlyoutPage? Step(FlyoutPage current, int delta, bool weatherEnabled, bool quotaEnabled)
    {
        if (delta == 0 || !ShowsPager(weatherEnabled, quotaEnabled))
        {
            return Resolve(weatherEnabled, quotaEnabled, current);
        }

        return current == FlyoutPage.Weather ? FlyoutPage.Quota : FlyoutPage.Weather;
    }

    /// <summary>
    /// 归一化切页滑动方向
    /// </summary>
    public static int SlideDirection(int stepDelta)
        => stepDelta switch
        {
            > 0 => 1,
            < 0 => -1,
            _ => 0,
        };

    /// <summary>
    /// 生成页码文本
    /// </summary>
    public static string FormatPageNumber(FlyoutPage page, bool weatherEnabled, bool quotaEnabled)
    {
        int total = Count(weatherEnabled, quotaEnabled);
        if (!ShowsPager(weatherEnabled, quotaEnabled) || !IsAvailable(page, weatherEnabled, quotaEnabled))
        {
            return string.Empty;
        }

        int ordinal = page == FlyoutPage.Weather ? 1 : 2;
        return string.Create(CultureInfo.InvariantCulture, $"{ordinal} / {total}");
    }
}

/// <summary>
/// 展开卡片滚轮切页门控
/// </summary>
public sealed class FlyoutWheelGate
{
    public const int StandardDetent = 120;
    public static readonly TimeSpan DefaultCooldown = TimeSpan.FromMilliseconds(220);
    public static readonly TimeSpan DefaultIdleReset = TimeSpan.FromMilliseconds(300);

    private readonly int _detentThreshold;
    private readonly TimeSpan _cooldown;
    private readonly TimeSpan _idleReset;
    private long _accumulatedDelta;
    private TimeSpan? _lastAccumulateTimestamp;
    private TimeSpan? _lastTriggerTimestamp;

    public FlyoutWheelGate(
        int detentThreshold = StandardDetent,
        TimeSpan? cooldown = null,
        TimeSpan? idleReset = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(detentThreshold, 0, nameof(detentThreshold));

        TimeSpan cooldownValue = cooldown ?? DefaultCooldown;
        ArgumentOutOfRangeException.ThrowIfLessThan(cooldownValue, TimeSpan.Zero, nameof(cooldown));

        TimeSpan idleResetValue = idleReset ?? DefaultIdleReset;
        ArgumentOutOfRangeException.ThrowIfLessThan(idleResetValue, TimeSpan.Zero, nameof(idleReset));

        _detentThreshold = detentThreshold;
        _cooldown = cooldownValue;
        _idleReset = idleResetValue;
    }

    public int DetentThreshold => _detentThreshold;
    public TimeSpan Cooldown => _cooldown;
    public TimeSpan IdleReset => _idleReset;

    /// <summary>
    /// 消费一次滚轮增量并判定切页方向
    /// </summary>
    public int Consume(int wheelDelta, TimeSpan timestamp)
    {
        if (wheelDelta == 0)
        {
            return 0;
        }

        if (_lastTriggerTimestamp is TimeSpan lastTrigger)
        {
            TimeSpan sinceTrigger = timestamp - lastTrigger;
            if (sinceTrigger >= TimeSpan.Zero && sinceTrigger < _cooldown)
            {
                // 冷却期内忽略触控板惯性余波并清零余量，防止连续翻页。
                _accumulatedDelta = 0;
                _lastAccumulateTimestamp = null;
                return 0;
            }
        }

        if (_lastAccumulateTimestamp is TimeSpan lastAccumulate)
        {
            TimeSpan sinceAccumulate = timestamp - lastAccumulate;
            if (sinceAccumulate < TimeSpan.Zero || sinceAccumulate > _idleReset)
            {
                _accumulatedDelta = 0;
            }
        }

        if (_accumulatedDelta != 0 && Math.Sign(wheelDelta) != Math.Sign(_accumulatedDelta))
        {
            _accumulatedDelta = 0;
        }

        _accumulatedDelta += wheelDelta;
        _lastAccumulateTimestamp = timestamp;

        if (Math.Abs(_accumulatedDelta) < _detentThreshold)
        {
            return 0;
        }

        int direction = _accumulatedDelta < 0 ? 1 : -1;
        _accumulatedDelta = 0;
        _lastAccumulateTimestamp = null;
        _lastTriggerTimestamp = timestamp;
        return direction;
    }

    public void Reset()
    {
        _accumulatedDelta = 0;
        _lastAccumulateTimestamp = null;
        _lastTriggerTimestamp = null;
    }
}
