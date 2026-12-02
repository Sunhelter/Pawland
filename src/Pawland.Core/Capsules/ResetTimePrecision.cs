namespace Pawland.Core.Capsules;

/// <summary>
/// 重置时刻的可信精度。不同来源给出的信息粒度不同，界面据此决定怎么展示倒计时：
/// 精确到秒的可以显示具体时刻，只到小时或天的只适合显示「约」。
/// </summary>
public enum ResetTimePrecision
{
    /// <summary>没有重置信息，倒计时与时刻都不可用。</summary>
    Unknown = 0,

    /// <summary>只精确到天。</summary>
    Day = 1,

    /// <summary>精确到小时。</summary>
    Hour = 2,

    /// <summary>精确到分钟。</summary>
    Minute = 3,

    /// <summary>精确到秒，可当作准确时刻使用。</summary>
    Second = 4,
}
