namespace Pawland.Core.Weather;

/// <summary>和风天气的当月出站请求计数状态（ADR-0007），持久化在本地计数文件里。</summary>
public sealed class MonthlyQuotaState
{
    /// <summary>计数所属年份。</summary>
    public int Year { get; set; }

    /// <summary>计数所属月份（1 到 12）。</summary>
    public int Month { get; set; }

    /// <summary>当月已经发出的请求数。</summary>
    public int Count { get; set; }
}
