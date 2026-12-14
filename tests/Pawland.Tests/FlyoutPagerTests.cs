using Pawland.Core.Capsules;

namespace Pawland.Tests;

/// <summary>
/// 展开卡片双页可用性与切换测试
/// </summary>
public sealed class FlyoutPagerTests
{
    [Fact]
    public void Resolve_BothPagesEnabled_KeepsPreferredPage()
    {
        Assert.Equal(FlyoutPage.Quota, FlyoutPager.Resolve(true, true, FlyoutPage.Quota));
        Assert.Equal(FlyoutPage.Weather, FlyoutPager.Resolve(true, true, FlyoutPage.Weather));
    }

    [Fact]
    public void Resolve_BothPagesEnabled_DefaultsToWeatherWithoutPreference()
    {
        Assert.Equal(FlyoutPage.Weather, FlyoutPager.Resolve(true, true, null));
    }

    [Fact]
    public void Resolve_WeatherOnly_FallsBackFromQuota()
    {
        Assert.Equal(FlyoutPage.Weather, FlyoutPager.Resolve(true, false, FlyoutPage.Quota));
        Assert.Equal(FlyoutPage.Weather, FlyoutPager.Resolve(true, false, null));
    }

    [Fact]
    public void Resolve_QuotaOnly_FallsBackFromWeather()
    {
        Assert.Equal(FlyoutPage.Quota, FlyoutPager.Resolve(false, true, FlyoutPage.Weather));
        Assert.Equal(FlyoutPage.Quota, FlyoutPager.Resolve(false, true, null));
    }

    [Fact]
    public void Resolve_BothDisabled_HasNoPage()
    {
        Assert.Null(FlyoutPager.Resolve(false, false, FlyoutPage.Weather));
        Assert.Null(FlyoutPager.Resolve(false, false, FlyoutPage.Quota));
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    public void ShowsPager_RequiresBothPages(bool weatherEnabled, bool quotaEnabled, bool expected)
        => Assert.Equal(expected, FlyoutPager.ShowsPager(weatherEnabled, quotaEnabled));

    [Theory]
    [InlineData(true, true, 2)]
    [InlineData(true, false, 1)]
    [InlineData(false, true, 1)]
    [InlineData(false, false, 0)]
    public void Count_TracksVisiblePages(bool weatherEnabled, bool quotaEnabled, int expected)
        => Assert.Equal(expected, FlyoutPager.Count(weatherEnabled, quotaEnabled));

    [Fact]
    public void Step_WithBothPages_WrapsBetweenThem()
    {
        Assert.Equal(FlyoutPage.Quota, FlyoutPager.Step(FlyoutPage.Weather, 1, true, true));
        Assert.Equal(FlyoutPage.Weather, FlyoutPager.Step(FlyoutPage.Quota, 1, true, true));
        Assert.Equal(FlyoutPage.Quota, FlyoutPager.Step(FlyoutPage.Weather, -1, true, true));
    }

    [Fact]
    public void Step_WithSinglePage_StaysOnVisiblePage()
    {
        Assert.Equal(FlyoutPage.Weather, FlyoutPager.Step(FlyoutPage.Weather, 1, true, false));
        Assert.Equal(FlyoutPage.Quota, FlyoutPager.Step(FlyoutPage.Quota, -1, false, true));
        Assert.Null(FlyoutPager.Step(FlyoutPage.Weather, 1, false, false));
    }

    [Fact]
    public void FormatPageNumber_OnlyShownWhenBothPagesExist()
    {
        Assert.Equal("1 / 2", FlyoutPager.FormatPageNumber(FlyoutPage.Weather, true, true));
        Assert.Equal("2 / 2", FlyoutPager.FormatPageNumber(FlyoutPage.Quota, true, true));
        Assert.Equal(string.Empty, FlyoutPager.FormatPageNumber(FlyoutPage.Weather, true, false));
        Assert.Equal(string.Empty, FlyoutPager.FormatPageNumber(FlyoutPage.Quota, false, true));
    }

    [Theory]
    [InlineData(-5, -1)]
    [InlineData(-1, -1)]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(5, 1)]
    public void SlideDirection_NormalizesStepSign(int stepDelta, int expected)
        => Assert.Equal(expected, FlyoutPager.SlideDirection(stepDelta));
}

/// <summary>
/// 展开卡片滚轮门控测试
/// </summary>
public sealed class FlyoutWheelGateTests
{
    [Fact]
    public void Consume_StandardDetentTriggersImmediatelyWithExpectedDirection()
    {
        var gate = new FlyoutWheelGate();
        TimeSpan t0 = TimeSpan.FromSeconds(10);

        Assert.Equal(0, gate.Consume(0, t0));
        // 向下滚动（-120）进入下一页（+1）。
        Assert.Equal(1, gate.Consume(-120, t0));
        // 冷却期过后向上滚动（+120）回到上一页（-1）。
        Assert.Equal(-1, gate.Consume(120, t0 + FlyoutWheelGate.DefaultCooldown));
    }

    [Fact]
    public void Consume_AccumulatesTouchpadDeltasAndSuppressesCooldownInertia()
    {
        var gate = new FlyoutWheelGate();
        TimeSpan t = TimeSpan.FromSeconds(5);

        Assert.Equal(0, gate.Consume(-30, t));
        Assert.Equal(0, gate.Consume(-30, t + TimeSpan.FromMilliseconds(20)));
        Assert.Equal(0, gate.Consume(-30, t + TimeSpan.FromMilliseconds(40)));

        TimeSpan triggerAt = t + TimeSpan.FromMilliseconds(60);
        Assert.Equal(1, gate.Consume(-30, triggerAt));

        // 冷却窗口内（< 220 ms）的触控板余波全部丢弃并清零余量。
        Assert.Equal(0, gate.Consume(-120, triggerAt + TimeSpan.FromMilliseconds(50)));
        Assert.Equal(0, gate.Consume(-90, triggerAt + TimeSpan.FromMilliseconds(219)));

        // 冷却期结束后即使再收到 -30，也不应借用冷却期内的余量立即翻页。
        TimeSpan afterCooldown = triggerAt + FlyoutWheelGate.DefaultCooldown;
        Assert.Equal(0, gate.Consume(-30, afterCooldown));
        Assert.Equal(1, gate.Consume(-90, afterCooldown + TimeSpan.FromMilliseconds(10)));
    }

    [Fact]
    public void Consume_OppositeDirectionClearsPreviousRemainder()
    {
        var gate = new FlyoutWheelGate();
        TimeSpan t = TimeSpan.FromSeconds(2);

        Assert.Equal(0, gate.Consume(-90, t));
        // 反向滚动先清零旧余量再累积。
        Assert.Equal(0, gate.Consume(60, t + TimeSpan.FromMilliseconds(30)));
        Assert.Equal(-1, gate.Consume(60, t + TimeSpan.FromMilliseconds(60)));
    }

    [Fact]
    public void Consume_IdleTimeoutDiscardsStaleRemainder()
    {
        var gate = new FlyoutWheelGate();
        TimeSpan t = TimeSpan.FromSeconds(4);

        Assert.Equal(0, gate.Consume(-90, t));
        // 超过 300 ms 空闲窗口后旧余量失效。
        Assert.Equal(0, gate.Consume(-30, t + TimeSpan.FromMilliseconds(301)));
        Assert.Equal(0, gate.Consume(-60, t + TimeSpan.FromMilliseconds(320)));
        Assert.Equal(1, gate.Consume(-30, t + TimeSpan.FromMilliseconds(340)));
    }

    [Fact]
    public void Reset_ClearsAccumulationAndCooldown()
    {
        var gate = new FlyoutWheelGate();
        TimeSpan t = TimeSpan.FromSeconds(8);

        Assert.Equal(1, gate.Consume(-120, t));
        gate.Reset();

        // Reset 后立刻再次输入也应重新生效。
        Assert.Equal(-1, gate.Consume(120, t + TimeSpan.FromMilliseconds(10)));
    }

    [Theory]
    [InlineData(0, 220, 300)]
    [InlineData(-120, 220, 300)]
    [InlineData(120, -1, 300)]
    [InlineData(120, 220, -1)]
    public void Constructor_RejectsInvalidParameters(int detentThreshold, int cooldownMs, int idleResetMs)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new FlyoutWheelGate(
            detentThreshold,
            TimeSpan.FromMilliseconds(cooldownMs),
            TimeSpan.FromMilliseconds(idleResetMs)));
    }
}
