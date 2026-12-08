namespace Pawland.Core;

/// <summary>
/// 数值参数校验：内置区间抛错辅助方法对 <see cref="double.NaN"/> 与无穷大恒返回 <see langword="false"/>，
/// 因此此处统一先校验有限性再判定范围。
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

    /// <summary>要求严格为正（用于刚度、阻尼与容差，避免动画永不收敛）。</summary>
    internal static void Positive(double value, string paramName)
    {
        Finite(value, paramName);

        if (value <= 0.0)
        {
            throw new ArgumentOutOfRangeException(paramName, value, "必须大于 0。");
        }
    }
}
