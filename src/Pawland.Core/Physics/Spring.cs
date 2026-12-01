namespace Pawland.Core.Physics;

/// <summary>
/// 一维二阶阻尼弹簧，驱动吸附过渡与归位位移这类位置动画。
/// </summary>
/// <remarks>
/// <para>运动方程为 <c>x'' = -k(x - target) - c x'</c>，采用半隐式欧拉（symplectic Euler）积分，
/// 比显式欧拉更适合弹簧系统：相同步长下不发散，且不会凭空注入能量。</para>
/// <para>积分步长固定为 <see cref="DefaultSubstepSeconds"/>。外部传入的帧间隔先按固定步长切片，再逐片积分，
/// 因此掉帧、断点或首帧超时带来的超大 <c>dt</c> 只会被拆成有限个稳定子步，
/// 不会一次跨过收敛区而震荡（单帧推进上限 <see cref="MaxFrameSeconds"/>）。</para>
/// <para>位置与速度同时落入容差后立即贴合目标并清零速度，<see cref="IsSettled"/> 转为 <see langword="true"/>。
/// 上层渲染循环据此在收敛当帧取消 <c>CompositionTarget.Rendering</c> 订阅，
/// 满足 AGENTS.md 的「静止零功耗」红线。</para>
/// </remarks>
public sealed class Spring
{
    /// <summary>默认固定积分步长，约 240 Hz。</summary>
    public const double DefaultSubstepSeconds = 1.0 / 240.0;

    /// <summary>单帧最多推进的时间，超出部分直接丢弃：宁可少走一点，也不让弹簧瞬移。</summary>
    public const double MaxFrameSeconds = 0.25;

    /// <summary>默认刚度，单位 1/s²。</summary>
    public const double DefaultStiffness = 300.0;

    /// <summary>默认阻尼，单位 1/s。</summary>
    public const double DefaultDamping = 30.0;

    /// <summary>默认位置容差（物理像素），与 <see cref="DefaultVelocityTolerance"/> 一起决定收敛判定。</summary>
    public const double DefaultPositionTolerance = 0.5;

    /// <summary>默认速度容差（物理像素每秒）。</summary>
    public const double DefaultVelocityTolerance = 5.0;

    private readonly double _substepSeconds;

    private double _position;
    private double _velocity;
    private double _target;
    private double _accumulator;
    private bool _settled = true;

    /// <param name="stiffness">刚度 k，必须为非负数。</param>
    /// <param name="damping">阻尼 c，必须为非负数。</param>
    /// <param name="positionTolerance">位置容差（物理像素），必须为正数。</param>
    /// <param name="velocityTolerance">速度容差（物理像素每秒），必须为正数。</param>
    /// <param name="initialPosition">初始位置，默认 0。</param>
    /// <param name="substepSeconds">固定积分步长，默认 <see cref="DefaultSubstepSeconds"/>。</param>
    public Spring(
        double stiffness = DefaultStiffness,
        double damping = DefaultDamping,
        double positionTolerance = DefaultPositionTolerance,
        double velocityTolerance = DefaultVelocityTolerance,
        double initialPosition = 0.0,
        double substepSeconds = DefaultSubstepSeconds)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(stiffness);
        ArgumentOutOfRangeException.ThrowIfNegative(damping);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(positionTolerance);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(velocityTolerance);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(substepSeconds);
        ThrowIfNotFinite(initialPosition, nameof(initialPosition));

        Stiffness = stiffness;
        Damping = damping;
        PositionTolerance = positionTolerance;
        VelocityTolerance = velocityTolerance;
        _substepSeconds = substepSeconds;
        _position = initialPosition;
        _target = initialPosition;
    }

    /// <summary>刚度 k。调高会让动画更利落，过高的 k 需要同步提高阻尼。</summary>
    public double Stiffness { get; set; }

    /// <summary>阻尼 c。临界阻尼为 <c>2 * sqrt(k)</c>：低于它是欠阻尼（有过冲），高于它是过阻尼（无过冲但偏慢）。</summary>
    public double Damping { get; set; }

    /// <summary>位置容差（物理像素），到达该范围内才可能判定收敛。</summary>
    public double PositionTolerance { get; set; }

    /// <summary>速度容差（物理像素每秒），低于该值才可能判定收敛。</summary>
    public double VelocityTolerance { get; set; }

    /// <summary>当前位移（物理像素）。</summary>
    public double Position => _position;

    /// <summary>当前速度（物理像素每秒）。</summary>
    public double Velocity => _velocity;

    /// <summary>当前目标位置（物理像素）。</summary>
    public double Target => _target;

    /// <summary>
    /// 是否已收敛。判定为真时位置必然等于目标、速度为零，
    /// 上层应停止渲染循环（AGENTS.md「静止零功耗」）。
    /// </summary>
    public bool IsSettled => _settled;

    /// <summary>
    /// 设置运动目标。若当前位置与速度已在容差内，则直接贴合目标并判定收敛，
    /// 避免为亚像素位移白启一帧。
    /// </summary>
    /// <param name="target">目标位置（物理像素）。</param>
    public void SetTarget(double target)
    {
        ThrowIfNotFinite(target, nameof(target));

        _target = target;

        if (Math.Abs(_velocity) <= VelocityTolerance && Math.Abs(_position - target) <= PositionTolerance)
        {
            Settle();
            return;
        }

        _settled = false;
    }

    /// <summary>
    /// 立即把位置与目标都置为 <paramref name="position"/> 并清零速度。
    /// 用于初始化、显示器变化后重新落位等不需要过渡的场景。
    /// </summary>
    /// <param name="position">目标位置（物理像素）。</param>
    public void SnapTo(double position)
    {
        ThrowIfNotFinite(position, nameof(position));

        _position = position;
        _target = position;
        Settle();
    }

    /// <summary>
    /// 按固定子步长推进一个帧间隔。
    /// </summary>
    /// <param name="deltaSeconds">自上一帧起的秒数。非正数或 NaN 会被忽略，超过 <see cref="MaxFrameSeconds"/> 的部分被丢弃。</param>
    /// <returns>推进结束后是否已收敛，等价于读取 <see cref="IsSettled"/>。</returns>
    public bool Step(double deltaSeconds)
    {
        if (_settled || !double.IsFinite(deltaSeconds) || deltaSeconds <= 0.0)
        {
            return _settled;
        }

        _accumulator += Math.Min(deltaSeconds, MaxFrameSeconds);

        // 固定步长切片：不足一个子步的余量留到下一帧，保证每次积分的步长恒定。
        while (_accumulator >= _substepSeconds)
        {
            _accumulator -= _substepSeconds;
            Integrate(_substepSeconds);

            // 非有限值只可能来自极端参数（例如刚度与阻尼都为 0 却带初速），
            // 同样退回目标态，绝不把脏值交给渲染层。
            if (!double.IsFinite(_position) || !double.IsFinite(_velocity) || HasConverged())
            {
                Settle();
                return true;
            }
        }

        return _settled;
    }

    /// <summary>半隐式欧拉推进一步：先按当前位移与速度更新速度，再用新速度更新位置。</summary>
    /// <param name="h">固定子步长（秒）。</param>
    private void Integrate(double h)
    {
        double acceleration = (-Stiffness * (_position - _target)) - (Damping * _velocity);
        _velocity += acceleration * h;
        _position += _velocity * h;
    }

    private bool HasConverged()
        => Math.Abs(_position - _target) <= PositionTolerance && Math.Abs(_velocity) <= VelocityTolerance;

    /// <summary>拒绝 NaN 与无穷：它们会让弹簧永远无法收敛，提前暴露成为显式的异常更易排查。</summary>
    /// <param name="value">待校验的数值。</param>
    /// <param name="paramName">参数名，用于异常信息。</param>
    private static void ThrowIfNotFinite(double value, string paramName)
    {
        if (!double.IsFinite(value))
        {
            throw new ArgumentOutOfRangeException(paramName, value, "必须为有限数。");
        }
    }

    /// <summary>贴合目标、清零速度与时间余量，并标记收敛。</summary>
    private void Settle()
    {
        _position = _target;
        _velocity = 0.0;
        _accumulator = 0.0;
        _settled = true;
    }
}
