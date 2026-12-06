namespace Pawland.Core.Capsules;

/// <summary>信息胶囊后台刷新的指数退避计算。</summary>
internal static class BackoffCalculator
{
    private const int MaxExponent = 6;

    /// <summary>计算下一次允许自动刷新的时刻。</summary>
    /// <param name="lastAttemptAt">最近一次尝试刷新的时刻。</param>
    /// <param name="baseInterval">常规刷新间隔。</param>
    /// <param name="consecutiveFailures">连续失败次数。</param>
    /// <param name="maxBackoff">指数退避上限。</param>
    /// <returns>下一次允许自动刷新的时刻。</returns>
    internal static DateTimeOffset ComputeNextAttempt(
        DateTimeOffset lastAttemptAt,
        TimeSpan baseInterval,
        int consecutiveFailures,
        TimeSpan maxBackoff)
    {
        DateTimeOffset next = lastAttemptAt + baseInterval;

        if (consecutiveFailures > 0)
        {
            double factor = Math.Pow(2.0, Math.Min(consecutiveFailures, MaxExponent));
            TimeSpan backoff = TimeSpan.FromTicks((long)Math.Min(baseInterval.Ticks * factor, maxBackoff.Ticks));
            DateTimeOffset retry = lastAttemptAt + backoff;
            if (retry > next)
            {
                next = retry;
            }
        }

        return next;
    }
}
