using Pawland.Core.Physics;

namespace Pawland.Tests;

/// <summary>
/// 弹簧物理的行为约定：收敛、阻尼表现、超大 <c>dt</c> 的数值稳定性，
/// 以及收敛后必须清零速度（供渲染循环停帧，AGENTS.md「静止零功耗」）。
/// </summary>
public sealed class SpringTests
{
    /// <summary>以 60 fps 推进，直到收敛或用尽帧数。</summary>
    private const double FrameSeconds = 1.0 / 60.0;

    [Fact]
    public void Constructor_StartsSettledAtInitialPosition()
    {
        var spring = new Spring(initialPosition: 42.0);

        Assert.True(spring.IsSettled);
        Assert.Equal(42.0, spring.Position);
        Assert.Equal(42.0, spring.Target);
        Assert.Equal(0.0, spring.Velocity);
    }

    [Fact]
    public void SetTarget_EventuallyConvergesAndSnapsToTarget()
    {
        var spring = new Spring(initialPosition: 0.0);
        spring.SetTarget(1000.0);

        Assert.False(spring.IsSettled);

        RunUntilSettled(spring, maxFrames: 600);

        Assert.True(spring.IsSettled);
        Assert.Equal(1000.0, spring.Position);
        Assert.Equal(0.0, spring.Velocity);
    }

    [Fact]
    public void SetTarget_ConvergesWithinOneSecond()
    {
        var spring = new Spring(initialPosition: 0.0);
        spring.SetTarget(1000.0);

        // 吸附过渡必须在 1 秒内结束，否则手感会被明显拖慢。
        int frames = RunUntilSettled(spring, maxFrames: 60);

        Assert.True(spring.IsSettled);
        Assert.InRange(frames, 1, 60);
    }

    [Fact]
    public void SetTarget_WithinTolerance_SettlesImmediately()
    {
        var spring = new Spring(initialPosition: 0.0);
        spring.SetTarget(1000.0);
        RunUntilSettled(spring, maxFrames: 600);

        // 位移已在容差内：不应为了亚像素差异再启一帧。
        spring.SetTarget(1000.2);

        Assert.True(spring.IsSettled);
        Assert.Equal(1000.2, spring.Position);
    }

    [Fact]
    public void Step_AfterSettled_KeepsPositionAndReturnsTrue()
    {
        var spring = new Spring(initialPosition: 0.0);
        spring.SetTarget(120.0);
        RunUntilSettled(spring, maxFrames: 600);

        Assert.True(spring.Step(FrameSeconds));
        Assert.True(spring.Step(5.0));
        Assert.Equal(120.0, spring.Position);
        Assert.Equal(0.0, spring.Velocity);
    }

    [Fact]
    public void SnapTo_TeleportsAndClearsVelocity()
    {
        var spring = new Spring(initialPosition: 0.0);
        spring.SetTarget(1000.0);
        spring.Step(FrameSeconds);

        Assert.NotEqual(0.0, spring.Velocity);

        spring.SnapTo(250.0);

        Assert.True(spring.IsSettled);
        Assert.Equal(250.0, spring.Position);
        Assert.Equal(250.0, spring.Target);
        Assert.Equal(0.0, spring.Velocity);
    }

    [Fact]
    public void Overdamped_NeverOvershootsTarget()
    {
        // 阻尼系数约为临界阻尼（2 * sqrt(300) ≈ 34.6）的两倍以上。
        var spring = new Spring(stiffness: 300.0, damping: 80.0, initialPosition: 0.0);
        spring.SetTarget(1000.0);

        double maxPosition = 0.0;
        for (int i = 0; i < 600 && !spring.IsSettled; i++)
        {
            spring.Step(FrameSeconds);
            maxPosition = Math.Max(maxPosition, spring.Position);
        }

        Assert.True(spring.IsSettled);
        Assert.InRange(maxPosition, 0.0, 1000.0 + 1e-3);
    }

    [Fact]
    public void Underdamped_OvershootsThenSettles()
    {
        // 阻尼远低于临界阻尼：应当明显过冲，但最终仍然收敛。
        var spring = new Spring(stiffness: 300.0, damping: 8.0, initialPosition: 0.0);
        spring.SetTarget(1000.0);

        double maxPosition = 0.0;
        for (int i = 0; i < 600 && !spring.IsSettled; i++)
        {
            spring.Step(FrameSeconds);
            maxPosition = Math.Max(maxPosition, spring.Position);
        }

        Assert.True(spring.IsSettled);
        Assert.True(maxPosition > 1200.0, $"欠阻尼应当过冲，实际峰值 {maxPosition}。");
        Assert.Equal(1000.0, spring.Position);
    }

    [Theory]
    [InlineData(10.0)]
    [InlineData(0.5)]
    [InlineData(1e6)]
    public void Step_WithHugeDelta_StaysFiniteAndConverges(double deltaSeconds)
    {
        var spring = new Spring(initialPosition: 0.0);
        spring.SetTarget(1000.0);

        // 断点、调试挂起或严重卡顿都会给出荒谬的 dt：既不能发散，也不能跳出工作区量级。
        for (int i = 0; i < 40; i++)
        {
            spring.Step(deltaSeconds);
            Assert.True(double.IsFinite(spring.Position));
            Assert.InRange(spring.Position, -10_000.0, 10_000.0);
        }

        RunUntilSettled(spring, maxFrames: 600);
        Assert.Equal(1000.0, spring.Position);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-0.5)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Step_WithInvalidDelta_DoesNotMove(double deltaSeconds)
    {
        var spring = new Spring(initialPosition: 0.0);
        spring.SetTarget(500.0);

        spring.Step(deltaSeconds);

        Assert.Equal(0.0, spring.Position);
        Assert.False(spring.IsSettled);
    }

    [Theory]
    [InlineData(-1.0, 30.0)]
    [InlineData(300.0, -1.0)]
    public void Constructor_WithNegativeTuning_Throws(double stiffness, double damping)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Spring(stiffness, damping));
    }

    [Theory]
    [InlineData(0.0, 30.0)]
    [InlineData(300.0, 0.0)]
    public void Constructor_WithZeroTuning_Throws(double stiffness, double damping)
    {
        // 刚度为零位置不再变化、阻尼为零振荡永不衰减，两种情况都收敛不了，
        // 渲染循环就永远取消不掉订阅。
        Assert.Throws<ArgumentOutOfRangeException>(() => new Spring(stiffness, damping));
    }

    [Theory]
    [InlineData(double.NaN, 30.0)]
    [InlineData(300.0, double.NaN)]
    [InlineData(double.PositiveInfinity, 30.0)]
    [InlineData(300.0, double.NegativeInfinity)]
    public void Constructor_WithNonFiniteTuning_Throws(double stiffness, double damping)
    {
        // ThrowIfNegative 系列不会拦 NaN / Infinity，必须显式校验。
        Assert.Throws<ArgumentOutOfRangeException>(() => new Spring(stiffness, damping));
    }

    [Fact]
    public void Constructor_WithNonFiniteSubstep_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Spring(substepSeconds: double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Spring(substepSeconds: 0.0));
    }

    [Fact]
    public void Properties_RejectInvalidValues()
    {
        var spring = new Spring();

        Assert.Throws<ArgumentOutOfRangeException>(() => { spring.Stiffness = 0.0; });
        Assert.Throws<ArgumentOutOfRangeException>(() => { spring.Stiffness = double.NaN; });
        Assert.Throws<ArgumentOutOfRangeException>(() => { spring.Damping = -1.0; });
        Assert.Throws<ArgumentOutOfRangeException>(() => { spring.Damping = double.PositiveInfinity; });
        Assert.Throws<ArgumentOutOfRangeException>(() => { spring.PositionTolerance = 0.0; });
        Assert.Throws<ArgumentOutOfRangeException>(() => { spring.VelocityTolerance = double.NaN; });
    }

    [Fact]
    public void Properties_RetuneTakesEffect()
    {
        var spring = new Spring(initialPosition: 0.0);

        spring.Stiffness = 600.0;
        spring.Damping = 60.0;

        spring.SetTarget(500.0);
        RunUntilSettled(spring, maxFrames: 600);

        Assert.True(spring.IsSettled);
        Assert.Equal(500.0, spring.Position);
    }

    [Theory]
    [InlineData(0.0, 5.0)]
    [InlineData(0.5, 0.0)]
    public void Constructor_WithNonPositiveTolerance_Throws(double positionTolerance, double velocityTolerance)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new Spring(positionTolerance: positionTolerance, velocityTolerance: velocityTolerance));
    }

    [Fact]
    public void Constructor_WithNonFiniteInitialPosition_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Spring(initialPosition: double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Spring(initialPosition: double.PositiveInfinity));
    }

    [Fact]
    public void SetTarget_WithNonFiniteTarget_Throws()
    {
        var spring = new Spring();

        Assert.Throws<ArgumentOutOfRangeException>(() => spring.SetTarget(double.NaN));
    }

    [Fact]
    public void SnapTo_WithNonFinitePosition_Throws()
    {
        var spring = new Spring();

        Assert.Throws<ArgumentOutOfRangeException>(() => spring.SnapTo(double.NegativeInfinity));
    }

    [Fact]
    public void TwoDimensional_ConvergesBothAxesIndependently()
    {
        var spring2D = new Spring2D();
        spring2D.SetTarget(400.0, -120.0);

        for (int i = 0; i < 600 && !spring2D.IsSettled; i++)
        {
            spring2D.Step(FrameSeconds);
        }

        Assert.True(spring2D.IsSettled);
        (double x, double y) = spring2D.Position;
        Assert.Equal(400.0, x);
        Assert.Equal(-120.0, y);
    }

    [Fact]
    public void TwoDimensional_StepReturnsTrueOnlyWhenBothAxesSettled()
    {
        // 水平轴已到位、垂直轴仍在动：整体不能提前判定收敛，否则渲染循环会停掉垂直动画。
        var spring2D = new Spring2D(
            new Spring(initialPosition: 100.0),
            new Spring(initialPosition: 0.0));

        spring2D.SetTarget(100.0, 800.0);

        Assert.False(spring2D.Step(FrameSeconds));

        for (int i = 0; i < 600 && !spring2D.IsSettled; i++)
        {
            spring2D.Step(FrameSeconds);
        }

        Assert.True(spring2D.IsSettled);
        Assert.Equal(800.0, spring2D.Vertical.Position);
    }

    [Fact]
    public void TwoDimensional_SnapTo_SettlesBothAxes()
    {
        var spring2D = new Spring2D();
        spring2D.SetTarget(800.0, 600.0);

        spring2D.SnapTo(12.0, 34.0);

        Assert.True(spring2D.IsSettled);
        (double x, double y) = spring2D.Position;
        Assert.Equal(12.0, x);
        Assert.Equal(34.0, y);
    }

    /// <summary>按 60 fps 推进直到收敛，返回实际消耗的帧数。</summary>
    /// <param name="spring">待推进的弹簧。</param>
    /// <param name="maxFrames">帧数上限，防止实现退化时测试死循环。</param>
    private static int RunUntilSettled(Spring spring, int maxFrames)
    {
        int frames = 0;
        while (!spring.IsSettled && frames < maxFrames)
        {
            spring.Step(FrameSeconds);
            frames++;
        }

        return frames;
    }
}
