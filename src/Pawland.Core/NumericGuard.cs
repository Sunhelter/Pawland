namespace Pawland.Core;

/// <summary>
/// 数值参数校验辅助
/// </summary>
internal static class NumericGuard
{
    internal static void Finite(double value, string paramName)
    {
        if (!double.IsFinite(value))
        {
            throw new ArgumentOutOfRangeException(paramName, value, "必须为有限数。");
        }
    }

    internal static void NonNegative(double value, string paramName)
    {
        Finite(value, paramName);

        if (value < 0.0)
        {
            throw new ArgumentOutOfRangeException(paramName, value, "不能为负数。");
        }
    }

    // 要求严格为正，避免刚度、阻尼或容差导致动画永不收敛。
    internal static void Positive(double value, string paramName)
    {
        Finite(value, paramName);

        if (value <= 0.0)
        {
            throw new ArgumentOutOfRangeException(paramName, value, "必须大于 0。");
        }
    }
}
