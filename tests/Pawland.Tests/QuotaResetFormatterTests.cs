using Pawland.Core.Capsules;

namespace Pawland.Tests;

/// <summary>
/// 重置倒计时的精度与文案（ADR-0007）：页面只给到分钟 / 小时时，倒计时不能表现得更精确。
/// </summary>
public sealed class QuotaResetFormatterTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 14, 0, 0, TimeSpan.FromHours(8));

    [Fact]
    public void FormatCountdown_WithoutResetInformation_ReturnsEmpty()
    {
        Assert.Equal(string.Empty, QuotaResetFormatter.FormatCountdown(null, null, ResetTimePrecision.Unknown, Now));
    }

    [Fact]
    public void FormatCountdown_SecondPrecisionFromTimestamp_UsesDaysHoursMinutes()
    {
        DateTimeOffset at = Now.AddHours(2).AddMinutes(15).AddSeconds(42);

        string text = QuotaResetFormatter.FormatCountdown(null, at, ResetTimePrecision.Second, Now);

        Assert.Equal("2 小时 15 分后重置", text);
    }

    [Fact]
    public void FormatCountdown_HourPrecision_HidesMinutes()
    {
        // Antigravity 的页面文案是「it will fully refresh in 6 days, 4 hours」，只到小时。
        string text = QuotaResetFormatter.FormatCountdown(
            TimeSpan.FromDays(6).Add(TimeSpan.FromHours(4)).Add(TimeSpan.FromMinutes(37)),
            null,
            ResetTimePrecision.Hour,
            Now);

        Assert.Equal("6 天 4 小时后重置", text);
    }

    [Fact]
    public void FormatCountdown_MinutePrecision_HidesSeconds()
    {
        // Gemini 页面只给「15:36」这种时间点，换算后精确到分钟。
        string text = QuotaResetFormatter.FormatCountdown(
            TimeSpan.FromMinutes(21).Add(TimeSpan.FromSeconds(50)),
            null,
            ResetTimePrecision.Minute,
            Now);

        Assert.Equal("21 分钟后重置", text);
    }

    [Fact]
    public void FormatCountdown_DayPrecision_DoesNotInventHours()
    {
        string text = QuotaResetFormatter.FormatCountdown(
            TimeSpan.FromHours(20),
            null,
            ResetTimePrecision.Day,
            Now);

        Assert.Equal("不足 1 天后重置", text);
    }

    [Fact]
    public void FormatCountdown_PastResetTime_ReturnsEmpty()
    {
        Assert.Equal(
            string.Empty,
            QuotaResetFormatter.FormatCountdown(null, Now.AddMinutes(-1), ResetTimePrecision.Minute, Now));
    }

    [Fact]
    public void FormatCountdown_TimestampWinsOverStoredCountdown()
    {
        // 快照里的存量倒计时不会自己减少，有实际时刻时必须按当前时刻重算。
        string text = QuotaResetFormatter.FormatCountdown(
            TimeSpan.FromHours(5),
            Now.AddMinutes(30),
            ResetTimePrecision.Minute,
            Now);

        Assert.Equal("30 分钟后重置", text);
    }

    [Fact]
    public void FormatCountdown_FromWindow_UsesWindowFields()
    {
        var window = new QuotaWindow
        {
            Label = "每周",
            RemainingPercent = 40.0,
            ResetCountdown = TimeSpan.FromHours(3),
            ResetPrecision = ResetTimePrecision.Hour,
        };

        Assert.Equal("3 小时后重置", QuotaResetFormatter.FormatCountdown(window, Now));
    }
}
