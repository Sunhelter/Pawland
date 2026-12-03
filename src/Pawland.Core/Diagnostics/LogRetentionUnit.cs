namespace Pawland.Core.Diagnostics;

/// <summary>日志自动清理的期限单位。按日历换算（<c>DateOnly.AddDays</c> / <c>AddMonths</c> / <c>AddYears</c>）。</summary>
/// <remarks>枚举名即写入 <c>settings.json</c> 的字符串，改动名字会让旧配置读回默认值。</remarks>
public enum LogRetentionUnit
{
    /// <summary>天。</summary>
    Days = 0,

    /// <summary>月（日历月，非固定 30 天）。</summary>
    Months = 1,

    /// <summary>年（日历年）。</summary>
    Years = 2,
}
