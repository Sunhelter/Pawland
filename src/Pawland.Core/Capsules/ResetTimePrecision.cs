namespace Pawland.Core.Capsules;

/// <summary>
/// 重置时刻的可信精度。不同来源给出的信息粒度不同，界面据此决定展示形式：
/// 精确到秒时可显示具体时刻，仅精确到小时或天时仅适合显示「约」。
/// </summary>
public enum ResetTimePrecision
{
    /// <summary>无重置信息，倒计时与时刻均不可用。</summary>
    Unknown = 0,

    /// <summary>精确到天。</summary>
    Day = 1,

    /// <summary>精确到小时。</summary>
    Hour = 2,

    /// <summary>精确到分钟。</summary>
    Minute = 3,

    /// <summary>精确到秒，可作为准确时刻使用。</summary>
    Second = 4,
}
