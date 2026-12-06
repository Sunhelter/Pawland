using Pawland.Core.Forms;

namespace Pawland.Tests;

/// <summary>
/// 悬停迟滞：胶囊与展开卡片之间移动时空档不误收起，离开超时后才收起（ADR-0006）。
/// </summary>
public sealed class HoverLatchTests
{
    private static readonly TimeSpan Grace = TimeSpan.FromMilliseconds(180);

    [Fact]
    public void ShouldDismiss_InsidePointer_ReturnsFalse()
    {
        var latch = new HoverLatch(Grace);

        latch.NotifyPointerInside();

        Assert.False(latch.ShouldDismiss(Grace + Grace));
    }

    [Fact]
    public void ShouldDismiss_BeforeGraceElapsed_ReturnsFalse()
    {
        var latch = new HoverLatch(Grace);
        TimeSpan leftAt = TimeSpan.FromSeconds(10);

        latch.NotifyPointerOutside(leftAt);

        Assert.False(latch.ShouldDismiss(leftAt + TimeSpan.FromMilliseconds(120)));
    }

    [Fact]
    public void ShouldDismiss_AfterGraceElapsed_ReturnsTrue()
    {
        var latch = new HoverLatch(Grace);
        TimeSpan leftAt = TimeSpan.FromSeconds(10);

        latch.NotifyPointerOutside(leftAt);

        Assert.True(latch.ShouldDismiss(leftAt + Grace));
    }

    [Fact]
    public void NotifyPointerInside_CancelsPendingDismiss()
    {
        var latch = new HoverLatch(Grace);
        TimeSpan leftAt = TimeSpan.Zero;

        latch.NotifyPointerOutside(leftAt);
        latch.NotifyPointerInside();

        Assert.False(latch.ShouldDismiss(Grace + Grace));
        Assert.False(latch.IsAwaitingDismiss);
    }

    [Fact]
    public void NotifyPointerOutside_KeepsEarliestLeaveTimestamp()
    {
        var latch = new HoverLatch(Grace);
        TimeSpan leftAt = TimeSpan.FromSeconds(5);

        latch.NotifyPointerOutside(leftAt);
        latch.NotifyPointerOutside(leftAt + TimeSpan.FromMilliseconds(100));

        // 每次轮询都刷新时间会让宽限无限续期，因此以最早一次离开为准。
        Assert.True(latch.ShouldDismiss(leftAt + Grace));
    }

    [Fact]
    public void ShouldDismiss_WhenTimestampGoesBackwards_ReturnsFalse()
    {
        var latch = new HoverLatch(Grace);
        TimeSpan leftAt = TimeSpan.FromSeconds(5);

        latch.NotifyPointerOutside(leftAt);

        Assert.False(latch.ShouldDismiss(leftAt - TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public void ZeroGrace_DismissesImmediatelyAfterLeave()
    {
        var latch = new HoverLatch(TimeSpan.Zero);
        TimeSpan leftAt = TimeSpan.FromSeconds(1);

        latch.NotifyPointerOutside(leftAt);

        Assert.True(latch.ShouldDismiss(leftAt));
    }

    [Fact]
    public void Reset_ClearsPendingDismiss()
    {
        var latch = new HoverLatch(Grace);

        latch.NotifyPointerOutside(TimeSpan.Zero);
        latch.Reset();

        Assert.False(latch.IsAwaitingDismiss);
        Assert.False(latch.ShouldDismiss(Grace + Grace));
    }

    [Fact]
    public void Constructor_RejectsNegativeGrace()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new HoverLatch(TimeSpan.FromMilliseconds(-1)));
    }
}
