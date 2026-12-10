using Pawland.Core.Capsules;

namespace Pawland.Tests;

/// <summary>
/// 双环时间刻度的周期进度推算：按标签识别周期，结合重置时刻或倒计时折算已流逝比例。
/// 周期未知、缺重置时刻、已过期或剩余时间超出周期时不给刻度。
/// </summary>
public sealed class QuotaCyclePaceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 10, 0, 0, TimeSpan.FromHours(8));

    [Fact]
    public void ElapsedPercent_RollingWindowUsesFiveHourCycle()
    {
        var window = new QuotaWindow
        {
            Label = "滚动 5 小时",
            RemainingPercent = 20.0,
            ResetsAt = Now.AddHours(1),
        };

        Assert.Equal(80.0, QuotaCyclePace.ElapsedPercent(window, Now)!.Value, 6);
    }

    [Fact]
    public void ElapsedPercent_RollingWindowWithoutHoursInLabel_DefaultsToFiveHours()
    {
        var window = new QuotaWindow
        {
            Label = "Five Hour Limit Remaining",
            RemainingPercent = 20.0,
            ResetsAt = Now.AddHours(1),
        };

        Assert.Equal(80.0, QuotaCyclePace.ElapsedPercent(window, Now)!.Value, 6);
    }

    [Fact]
    public void ElapsedPercent_RollingWindowReadsHoursFromLabel()
    {
        var window = new QuotaWindow
        {
            Label = "滚动 24 小时",
            RemainingPercent = 25.0,
            ResetsAt = Now.AddHours(6),
        };

        Assert.Equal(75.0, QuotaCyclePace.ElapsedPercent(window, Now)!.Value, 6);
    }

    [Fact]
    public void ElapsedPercent_WeeklyWindowUsesSevenDays()
    {
        var window = new QuotaWindow
        {
            Label = "每周",
            RemainingPercent = 50.0,
            ResetsAt = Now.AddDays(3.5),
        };

        Assert.Equal(50.0, QuotaCyclePace.ElapsedPercent(window, Now)!.Value, 6);
    }

    [Fact]
    public void ElapsedPercent_MonthlyWindowUsesThirtyDays()
    {
        var window = new QuotaWindow
        {
            Label = "每月",
            RemainingPercent = 50.0,
            ResetsAt = Now.AddDays(15),
        };

        Assert.Equal(50.0, QuotaCyclePace.ElapsedPercent(window, Now)!.Value, 6);
    }

    [Fact]
    public void ElapsedPercent_FallsBackToResetCountdown()
    {
        var window = new QuotaWindow
        {
            Label = "滚动 5 小时",
            RemainingPercent = 20.0,
            ResetCountdown = TimeSpan.FromHours(1),
        };

        Assert.Equal(80.0, QuotaCyclePace.ElapsedPercent(window, Now)!.Value, 6);
    }

    [Fact]
    public void ElapsedPercent_AtCycleStart_ReturnsZero()
    {
        var window = new QuotaWindow
        {
            Label = "每周",
            RemainingPercent = 100.0,
            ResetsAt = Now.AddDays(7),
        };

        Assert.Equal(0.0, QuotaCyclePace.ElapsedPercent(window, Now)!.Value, 6);
    }

    [Fact]
    public void ElapsedPercent_UnknownCycle_ReturnsNull()
    {
        var window = new QuotaWindow
        {
            Label = "账户余额",
            RemainingAmount = 24.5,
            Unit = "CNY",
            ResetsAt = Now.AddDays(1),
        };

        Assert.Null(QuotaCyclePace.ElapsedPercent(window, Now));
    }

    [Fact]
    public void ElapsedPercent_WithoutResetTime_ReturnsNull()
    {
        var window = new QuotaWindow { Label = "滚动 5 小时", RemainingPercent = 40.0 };

        Assert.Null(QuotaCyclePace.ElapsedPercent(window, Now));
    }

    [Fact]
    public void ElapsedPercent_ExpiredWindow_ReturnsNull()
    {
        var window = new QuotaWindow
        {
            Label = "滚动 5 小时",
            RemainingPercent = 0.0,
            ResetsAt = Now.AddMinutes(-1),
        };

        Assert.Null(QuotaCyclePace.ElapsedPercent(window, Now));
    }

    [Fact]
    public void ElapsedPercent_RemainingBeyondCycle_ReturnsNull()
    {
        // 剩余 6 小时超出 5 小时周期，说明周期或重置时刻不可信，不绘制假刻度。
        var window = new QuotaWindow
        {
            Label = "滚动 5 小时",
            RemainingPercent = 90.0,
            ResetsAt = Now.AddHours(6),
        };

        Assert.Null(QuotaCyclePace.ElapsedPercent(window, Now));
    }
}
