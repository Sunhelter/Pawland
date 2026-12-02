using Pawland.Core.Capsules;

namespace Pawland.Tests;

/// <summary>重置倒计时格式化的测试（ADR-0007）：按精度收敛，不补页面没提供的秒级值。</summary>
public sealed class QuotaResetFormatterTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 10, 0, 0, TimeSpan.FromHours(8));

    [Fact]
    public void FormatCountdown_HidesWhenPrecisionAndResetTimeAreBothUnknown()
    {
        Assert.Equal(
            string.Empty,
            QuotaResetFormatter.FormatCountdown(countdown: null, resetsAt: null, ResetTimePrecision.Unknown, Now));

        // 只有采集时刻的存量、没有精度也没有时刻：同样不显示，避免凭空造一个倒计时。
        Assert.Equal(
            string.Empty,
            QuotaResetFormatter.FormatCountdown(TimeSpan.FromMinutes(30), null, ResetTimePrecision.Unknown, Now));
    }

    [Fact]
    public void FormatCountdown_DayPrecisionKeepsDayGranularity()
    {
        Assert.Equal(
            "3 天后重置",
            QuotaResetFormatter.FormatCountdown(null, Now.AddDays(3).AddHours(5), ResetTimePrecision.Day, Now));

        Assert.Equal(
            "不到 1 天后重置",
            QuotaResetFormatter.FormatCountdown(null, Now.AddHours(12), ResetTimePrecision.Day, Now));
    }

    [Fact]
    public void FormatCountdown_HourPrecisionDropsMinutes()
    {
        Assert.Equal(
            "6 天 4 小时后重置",
            QuotaResetFormatter.FormatCountdown(null, Now.AddDays(6).AddHours(4).AddMinutes(59), ResetTimePrecision.Hour, Now));

        Assert.Equal(
            "2 小时后重置",
            QuotaResetFormatter.FormatCountdown(null, Now.AddHours(2).AddMinutes(40), ResetTimePrecision.Hour, Now));

        Assert.Equal(
            "不到 1 小时后重置",
            QuotaResetFormatter.FormatCountdown(null, Now.AddMinutes(40), ResetTimePrecision.Hour, Now));
    }

    [Fact]
    public void FormatCountdown_MinutePrecisionKeepsHoursAndMinutes()
    {
        Assert.Equal(
            "2 小时 15 分后重置",
            QuotaResetFormatter.FormatCountdown(null, Now.AddHours(2).AddMinutes(15).AddSeconds(30), ResetTimePrecision.Minute, Now));

        Assert.Equal(
            "15 分后重置",
            QuotaResetFormatter.FormatCountdown(null, Now.AddMinutes(15), ResetTimePrecision.Minute, Now));

        Assert.Equal(
            "不到 1 分后重置",
            QuotaResetFormatter.FormatCountdown(null, Now.AddSeconds(30), ResetTimePrecision.Minute, Now));
    }

    [Fact]
    public void FormatCountdown_SecondPrecisionKeepsSeconds()
    {
        Assert.Equal(
            "1 分 5 秒后重置",
            QuotaResetFormatter.FormatCountdown(null, Now.AddSeconds(65), ResetTimePrecision.Second, Now));

        Assert.Equal(
            "45 秒后重置",
            QuotaResetFormatter.FormatCountdown(null, Now.AddSeconds(45), ResetTimePrecision.Second, Now));

        Assert.Equal(
            "不到 1 秒后重置",
            QuotaResetFormatter.FormatCountdown(null, Now.AddMilliseconds(400), ResetTimePrecision.Second, Now));
    }

    [Fact]
    public void FormatCountdown_PrefersResetTimeOverStoredCountdown()
    {
        // 快照里存的是采集那一刻的 5 分钟，重置时刻才是能实时递减的真值。
        TimeSpan staleCountdown = TimeSpan.FromMinutes(5);
        DateTimeOffset resetsAt = Now.AddHours(2);

        Assert.Equal(
            "2 小时后重置",
            QuotaResetFormatter.FormatCountdown(staleCountdown, resetsAt, ResetTimePrecision.Hour, Now));
    }

    [Fact]
    public void FormatCountdown_UsesStoredCountdownWhenResetTimeMissing()
    {
        Assert.Equal(
            "15 分后重置",
            QuotaResetFormatter.FormatCountdown(TimeSpan.FromMinutes(15), null, ResetTimePrecision.Minute, Now));
    }

    [Fact]
    public void FormatCountdown_TreatsUnknownPrecisionWithResetTimeAsMinute()
    {
        Assert.Equal(
            "45 分后重置",
            QuotaResetFormatter.FormatCountdown(null, Now.AddMinutes(45), ResetTimePrecision.Unknown, Now));
    }

    [Fact]
    public void FormatCountdown_HidesExpiredReset()
    {
        Assert.Equal(
            string.Empty,
            QuotaResetFormatter.FormatCountdown(null, Now.AddMinutes(-1), ResetTimePrecision.Minute, Now));
    }

    [Fact]
    public void FormatCountdown_WindowOverloadReadsWindowFields()
    {
        var window = new QuotaWindow
        {
            Label = "每周",
            RemainingPercent = 40.0,
            ResetsAt = Now.AddDays(2).AddHours(3),
            ResetPrecision = ResetTimePrecision.Hour,
        };

        Assert.Equal("2 天 3 小时后重置", QuotaResetFormatter.FormatCountdown(window, Now));
    }

    [Fact]
    public void FormatCountdown_RejectsNullWindow()
        => Assert.Throws<ArgumentNullException>(() => QuotaResetFormatter.FormatCountdown(null!, Now));
}
