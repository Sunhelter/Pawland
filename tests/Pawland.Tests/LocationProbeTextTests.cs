using Pawland.Core.Location;

namespace Pawland.Tests;

/// <summary>
/// 自动定位状态文案的测试（ADR-0007）：设置页「自动定位」子区按状态展示，
/// 已定位时展示完整地名，其余状态回落到状态文案。
/// </summary>
public sealed class LocationProbeTextTests
{
    [Fact]
    public void Describe_WhenIdle_ReturnsWaitingLabel()
    {
        Assert.Equal(LocationProbeText.IdleLabel, LocationProbeText.Describe(LocationProbeState.Idle, null));
    }

    [Fact]
    public void Describe_WhenLocating_ReturnsLocatingLabelEvenWithStalePlace()
    {
        // 重新定位期间旧结果仍在内存里，此时应展示探测中而不是旧地名。
        LocationPlace stale = WestLakePlace();

        Assert.Equal(LocationProbeText.LocatingLabel, LocationProbeText.Describe(LocationProbeState.Locating, stale));
    }

    [Fact]
    public void Describe_WhenFailed_ReturnsManualFallbackLabel()
    {
        Assert.Equal(LocationProbeText.FailedLabel, LocationProbeText.Describe(LocationProbeState.Failed, null));
    }

    [Fact]
    public void Describe_WhenResolved_ReturnsFullName()
    {
        LocationPlace place = WestLakePlace();

        Assert.Equal("浙江省 杭州市 西湖区", LocationProbeText.Describe(LocationProbeState.Resolved, place));
    }

    [Fact]
    public void Describe_WhenResolvedWithoutPlace_FallsBackToWaitingLabel()
    {
        // 状态与结果理论上同步，缺失结果时不得展示空串。
        Assert.Equal(LocationProbeText.IdleLabel, LocationProbeText.Describe(LocationProbeState.Resolved, null));
    }

    [Fact]
    public void Labels_DoNotEndWithSentencePeriod()
    {
        // 单行状态摘要按文案规范不加句末句号。
        Assert.DoesNotContain('。', LocationProbeText.IdleLabel);
        Assert.DoesNotContain('。', LocationProbeText.LocatingLabel);
        Assert.DoesNotContain('。', LocationProbeText.FailedLabel);
    }

    private static LocationPlace WestLakePlace()
        => Assert.IsType<LocationPlace>(
            LocationPlace.TryCreateForMainland("330106", "浙江省 杭州市 西湖区", "西湖区", 30.25961, 120.13031));
}
