namespace Pawland.Core.Physics;

/// <summary>
/// 一维二阶阻尼弹簧
/// </summary>
public sealed class Spring
{
    public const double DefaultSubstepSeconds = 1.0 / 240.0;

    // 限制单帧最大推进步长，避免长卡顿后位置跳变。
    public const double MaxFrameSeconds = 0.25;

    public const double DefaultStiffness = 300.0;
    public const double DefaultDamping = 30.0;
    public const double DefaultPositionTolerance = 0.5;
    public const double DefaultVelocityTolerance = 5.0;

    private readonly double _substepSeconds;

    private double _stiffness;
    private double _damping;
    private double _positionTolerance;
    private double _velocityTolerance;
    private double _position;
    private double _velocity;
    private double _target;
    private double _accumulator;
    private bool _settled = true;

    public Spring(
        double stiffness = DefaultStiffness,
        double damping = DefaultDamping,
        double positionTolerance = DefaultPositionTolerance,
        double velocityTolerance = DefaultVelocityTolerance,
        double initialPosition = 0.0,
        double substepSeconds = DefaultSubstepSeconds)
    {
        NumericGuard.Positive(stiffness, nameof(stiffness));
        NumericGuard.Positive(damping, nameof(damping));
        NumericGuard.Positive(positionTolerance, nameof(positionTolerance));
        NumericGuard.Positive(velocityTolerance, nameof(velocityTolerance));
        NumericGuard.Finite(initialPosition, nameof(initialPosition));
        NumericGuard.Positive(substepSeconds, nameof(substepSeconds));

        _stiffness = stiffness;
        _damping = damping;
        _positionTolerance = positionTolerance;
        _velocityTolerance = velocityTolerance;
        _substepSeconds = substepSeconds;
        _position = initialPosition;
        _target = initialPosition;
    }

    public double Stiffness
    {
        get => _stiffness;
        set
        {
            NumericGuard.Positive(value, nameof(Stiffness));
            _stiffness = value;
        }
    }

    public double Damping
    {
        get => _damping;
        set
        {
            NumericGuard.Positive(value, nameof(Damping));
            _damping = value;
        }
    }

    public double PositionTolerance
    {
        get => _positionTolerance;
        set
        {
            NumericGuard.Positive(value, nameof(PositionTolerance));
            _positionTolerance = value;
        }
    }

    public double VelocityTolerance
    {
        get => _velocityTolerance;
        set
        {
            NumericGuard.Positive(value, nameof(VelocityTolerance));
            _velocityTolerance = value;
        }
    }

    public double Position => _position;
    public double Velocity => _velocity;
    public double Target => _target;
    public bool IsSettled => _settled;

    public void SetTarget(double target)
    {
        NumericGuard.Finite(target, nameof(target));

        _target = target;

        if (HasConverged())
        {
            Settle();
            return;
        }

        _settled = false;
    }

    public void SnapTo(double position)
    {
        NumericGuard.Finite(position, nameof(position));

        _position = position;
        _target = position;
        Settle();
    }

    /// <summary>
    /// 按固定子步长推进一帧
    /// </summary>
    public bool Step(double deltaSeconds)
    {
        if (_settled || !double.IsFinite(deltaSeconds) || deltaSeconds <= 0.0)
        {
            return _settled;
        }

        _accumulator += Math.Min(deltaSeconds, MaxFrameSeconds);

        // 固定步长切片，确保掉帧或超长帧间隔不会破坏积分稳定性。
        while (_accumulator >= _substepSeconds)
        {
            _accumulator -= _substepSeconds;
            Integrate(_substepSeconds);

            // 极端参数产生非有限值时退回目标态，避免向渲染层输出 NaN/Infinity。
            if (!double.IsFinite(_position) || !double.IsFinite(_velocity) || HasConverged())
            {
                Settle();
                return true;
            }
        }

        return _settled;
    }

    private void Integrate(double h)
    {
        double acceleration = (-_stiffness * (_position - _target)) - (_damping * _velocity);
        _velocity += acceleration * h;
        _position += _velocity * h;
    }

    private bool HasConverged()
        => Math.Abs(_position - _target) <= _positionTolerance && Math.Abs(_velocity) <= _velocityTolerance;

    private void Settle()
    {
        _position = _target;
        _velocity = 0.0;
        _accumulator = 0.0;
        _settled = true;
    }
}

/// <summary>
/// 二维独立阻尼弹簧
/// </summary>
public sealed class Spring2D
{
    public Spring2D(Spring horizontal, Spring vertical)
    {
        ArgumentNullException.ThrowIfNull(horizontal);
        ArgumentNullException.ThrowIfNull(vertical);

        Horizontal = horizontal;
        Vertical = vertical;
    }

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

    public Spring Horizontal { get; }
    public Spring Vertical { get; }
    public bool IsSettled => Horizontal.IsSettled && Vertical.IsSettled;
    public (double X, double Y) Position => (Horizontal.Position, Vertical.Position);

    public void SetTarget(double x, double y)
    {
        Horizontal.SetTarget(x);
        Vertical.SetTarget(y);
    }

    public void SnapTo(double x, double y)
    {
        Horizontal.SnapTo(x);
        Vertical.SnapTo(y);
    }

    public bool Step(double deltaSeconds)
    {
        // 不使用短路求值，确保两轴在同一帧内均获得推进。
        bool horizontalSettled = Horizontal.Step(deltaSeconds);
        bool verticalSettled = Vertical.Step(deltaSeconds);

        return horizontalSettled && verticalSettled;
    }
}
