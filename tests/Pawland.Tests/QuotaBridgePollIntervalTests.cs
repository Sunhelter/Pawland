using Pawland.Core.AiQuota.Bridge;
using Pawland.Core.Capsules;

namespace Pawland.Tests;

/// <summary>
/// 脚本轮询间隔的协议解析与「立即刷新」排队倒计时的纯函数测试（ADR-0008 演进）。
/// </summary>
public sealed class QuotaBridgePollIntervalTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 10, 0, 0, TimeSpan.FromHours(8));

    [Theory]
    [InlineData("60", true, 60)]
    [InlineData(" 45 ", true, 45)]
    [InlineData("15", true, 15)]
    [InlineData("600", true, 600)]
    [InlineData("5", true, 15)]
    [InlineData("16", true, 16)]
    [InlineData("601", true, 600)]
    [InlineData("86400", true, 600)]
    public void TryParsePollIntervalSeconds_AcceptsAndClampsPositiveIntegers(
        string raw,
        bool expected,
        int expectedSeconds)
    {
        Assert.Equal(expected, QuotaBridgeProtocol.TryParsePollIntervalSeconds(raw, out int seconds));
        Assert.Equal(expectedSeconds, seconds);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("0")]
    [InlineData("-30")]
    [InlineData("abc")]
    [InlineData("1.5")]
    [InlineData("60s")]
    public void TryParsePollIntervalSeconds_RejectsInvalidValues(string? raw)
    {
        Assert.False(QuotaBridgeProtocol.TryParsePollIntervalSeconds(raw, out int seconds));
        Assert.Equal(0, seconds);
    }

    [Fact]
    public void ComputeBridgeQueueCountdown_UsesReportedInterval()
    {
        // 上次计划检查在 37 秒前、脚本每 60 秒来一次：还有 23 秒才会被带走。
        Assert.Equal(23, AiQuotaSettingsText.ComputeBridgeQueueCountdown(
            Now.AddSeconds(-37),
            60,
            Now));
    }

    [Fact]
    public void ComputeBridgeQueueCountdown_FallsBackToDefaultInterval()
    {
        // 脚本没上报过间隔时按默认 60 秒推算，而不是干脆不给倒计时。
        Assert.Equal(20, AiQuotaSettingsText.ComputeBridgeQueueCountdown(
            Now.AddSeconds(-40),
            null,
            Now));
    }

    [Fact]
    public void ComputeBridgeQueueCountdown_RoundsUpPartialSeconds()
    {
        // 剩余 23.4 秒按「不超过这么久」的说法向上取整成 24。
        Assert.Equal(24, AiQuotaSettingsText.ComputeBridgeQueueCountdown(
            Now.AddSeconds(-36.6),
            60,
            Now));
    }

    [Fact]
    public void ComputeBridgeQueueCountdown_ClampsOutOfRangeInterval()
    {
        // 5 秒这样的异常上报按 15 秒下限算：已过 5 秒，还剩 10 秒。
        Assert.Equal(10, AiQuotaSettingsText.ComputeBridgeQueueCountdown(
            Now.AddSeconds(-5),
            5,
            Now));
    }

    [Fact]
    public void ComputeBridgeQueueCountdown_ReturnsNullWhenScriptIsOverdue()
    {
        // 已经过了预计触发时刻：说明脚本这一轮没来，给不出可信的倒计时。
        Assert.Null(AiQuotaSettingsText.ComputeBridgeQueueCountdown(Now.AddSeconds(-61), 60, Now));

        // 正好到点也算「该来了」，不再显示 0 秒。
        Assert.Null(AiQuotaSettingsText.ComputeBridgeQueueCountdown(Now.AddSeconds(-60), 60, Now));
    }

    [Fact]
    public void ComputeBridgeQueueCountdown_ReturnsNullWithoutPlanCheck()
    {
        Assert.Null(AiQuotaSettingsText.ComputeBridgeQueueCountdown(null, 60, Now));
    }

    [Fact]
    public void FormatBridgeQueueButton_ShowsSecondsOrPlainQueuedText()
    {
        Assert.Equal(
            "已加入更新队列（23 秒）",
            AiQuotaSettingsText.FormatBridgeQueueButton(Now.AddSeconds(-37), 60, Now));

        Assert.Equal(
            AiQuotaSettingsText.QueueButtonWaiting,
            AiQuotaSettingsText.FormatBridgeQueueButton(null, 60, Now));

        // 已经过了预计触发时刻：给不出可信秒数，退回不带倒计时的写法。
        Assert.Equal(
            AiQuotaSettingsText.QueueButtonWaiting,
            AiQuotaSettingsText.FormatBridgeQueueButton(Now.AddMinutes(-5), 60, Now));
    }
}
