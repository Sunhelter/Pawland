using Pawland.Core.Capsules;

namespace Pawland.Tests;

/// <summary>
/// 双环窗口的挑选（ADR-0007）：按标签语义区分外环（5 小时 / 滚动）与内环（每周）。
/// </summary>
public sealed class QuotaWindowClassifierTests
{
    [Theory]
    [InlineData("滚动 5 小时", QuotaWindowRole.Rolling)]
    [InlineData("滚动 24 小时", QuotaWindowRole.Rolling)]
    [InlineData("当前用量", QuotaWindowRole.Unknown)]
    [InlineData("Five Hour Limit Remaining", QuotaWindowRole.Rolling)]
    [InlineData("每周", QuotaWindowRole.Weekly)]
    [InlineData("Weekly Limit Remaining", QuotaWindowRole.Weekly)]
    [InlineData("每月", QuotaWindowRole.Monthly)]
    [InlineData("Monthly", QuotaWindowRole.Monthly)]
    [InlineData("今日积分", QuotaWindowRole.Daily)]
    [InlineData("每日额度", QuotaWindowRole.Daily)]
    [InlineData("24 小时", QuotaWindowRole.Daily)]
    [InlineData("Daily Limit", QuotaWindowRole.Daily)]
    public void Classify_RecognizesLocalizedLabels(string label, QuotaWindowRole expected)
    {
        var window = new QuotaWindow { Label = label, RemainingPercent = 50.0 };

        Assert.Equal(expected, QuotaWindowClassifier.Classify(window));
    }

    [Fact]
    public void SelectRingWindows_PrefersClassifiedWindows()
    {
        var monthly = new QuotaWindow { Label = "每月", RemainingPercent = 90.0 };
        var weekly = new QuotaWindow { Label = "每周", RemainingPercent = 40.0 };
        var rolling = new QuotaWindow { Label = "滚动 5 小时", RemainingPercent = 70.0 };

        RingWindows rings = QuotaWindowClassifier.SelectRingWindows([monthly, weekly, rolling]);

        Assert.Same(rolling, rings.Rolling);
        Assert.Same(weekly, rings.Weekly);
    }

    [Fact]
    public void SelectRingWindows_FallsBackToInterfaceOrderForUnknownLabels()
    {
        var first = new QuotaWindow { Label = "当前用量", RemainingPercent = 88.0 };
        var second = new QuotaWindow { Label = "每周限额", RemainingPercent = 60.0 };

        RingWindows rings = QuotaWindowClassifier.SelectRingWindows([first, second]);

        Assert.Same(first, rings.Rolling);
        Assert.Same(second, rings.Weekly);
    }

    [Fact]
    public void SelectRingWindows_SkipsNonPercentageWindows()
    {
        var amountOnly = new QuotaWindow { Label = "账户余额", RemainingAmount = 24.5, Unit = "CNY" };
        var weekly = new QuotaWindow { Label = "每周", RemainingPercent = 40.0 };

        RingWindows rings = QuotaWindowClassifier.SelectRingWindows([amountOnly, weekly]);

        Assert.Null(rings.Rolling);
        Assert.Same(weekly, rings.Weekly);
    }

    [Fact]
    public void SelectRingWindows_SingleWindow_LeavesInnerRingEmpty()
    {
        var only = new QuotaWindow { Label = "滚动 5 小时", RemainingPercent = 55.0 };

        RingWindows rings = QuotaWindowClassifier.SelectRingWindows([only]);

        Assert.Same(only, rings.Rolling);
        Assert.Null(rings.Weekly);
    }

    [Fact]
    public void SelectRingWindows_SingleDailyWindow_PlacesInOuterRing()
    {
        var daily = new QuotaWindow { Label = "今日积分", RemainingPercent = 83.75 };

        RingWindows rings = QuotaWindowClassifier.SelectRingWindows([daily]);

        Assert.Same(daily, rings.Rolling);
        Assert.Null(rings.Weekly);
    }
}
