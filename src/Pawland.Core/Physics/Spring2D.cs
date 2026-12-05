namespace Pawland.Core.Physics;

/// <summary>
/// 由两个独立的一维 <see cref="Spring"/> 组成的二维弹簧，用于窗口位置这类双轴位移。
/// </summary>
/// <remarks>
/// 两轴互不耦合：水平吸附（贴边左/右）与垂直吸附（吸附顶边）可以共用同一实例，
/// 各自按自己的位移收敛，不必为单轴场景再开一套动画。
/// 两轴各自维护积分余量，<see cref="Step"/> 会同时推进，不会因为短路求值漏推一轴。
/// </remarks>
public sealed class Spring2D
{
    /// <summary>以两个独立一维弹簧构造二维弹簧。</summary>
    /// <param name="horizontal">水平轴弹簧。</param>
    /// <param name="vertical">垂直轴弹簧。</param>
    public Spring2D(Spring horizontal, Spring vertical)
    {
        ArgumentNullException.ThrowIfNull(horizontal);
        ArgumentNullException.ThrowIfNull(vertical);

        Horizontal = horizontal;
        Vertical = vertical;
    }

    /// <summary>以相同参数创建两轴弹簧。</summary>
    /// <param name="stiffness">刚度 k，两轴共用。</param>
    /// <param name="damping">阻尼 c，两轴共用。</param>
    /// <param name="positionTolerance">位置容差（物理像素）。</param>
    /// <param name="velocityTolerance">速度容差（物理像素每秒）。</param>
    public Spring2D(
        double stiffness = Spring.DefaultStiffness,
        double damping = Spring.DefaultDamping,
        double positionTolerance = Spring.DefaultPositionTolerance,
        double velocityTolerance = Spring.DefaultVelocityTolerance)
        : this(
            new Spring(stiffness, damping, positionTolerance, velocityTolerance),
            new Spring(stiffness, damping, positionTolerance, velocityTolerance))
    {
    }

    /// <summary>水平方向弹簧。</summary>
    public Spring Horizontal { get; }

    /// <summary>垂直方向弹簧。</summary>
    public Spring Vertical { get; }

    /// <summary>两轴都已收敛。</summary>
    public bool IsSettled => Horizontal.IsSettled && Vertical.IsSettled;

    /// <summary>当前位移。</summary>
    public (double X, double Y) Position => (Horizontal.Position, Vertical.Position);

    /// <summary>设置两轴的运动目标。</summary>
    /// <param name="x">水平目标（物理像素）。</param>
    /// <param name="y">垂直目标（物理像素）。</param>
    public void SetTarget(double x, double y)
    {
        Horizontal.SetTarget(x);
        Vertical.SetTarget(y);
    }

    /// <summary>两轴同时瞬移到位。</summary>
    /// <param name="x">水平位置（物理像素）。</param>
    /// <param name="y">垂直位置（物理像素）。</param>
    public void SnapTo(double x, double y)
    {
        Horizontal.SnapTo(x);
        Vertical.SnapTo(y);
    }

    /// <summary>推进一帧，返回推进结束后是否两轴都已收敛。</summary>
    /// <param name="deltaSeconds">自上一帧起的秒数。</param>
    /// <returns>推进结束后是否两轴都已收敛。</returns>
    public bool Step(double deltaSeconds)
    {
        bool horizontalSettled = Horizontal.Step(deltaSeconds);
        bool verticalSettled = Vertical.Step(deltaSeconds);

        return horizontalSettled && verticalSettled;
    }
}
