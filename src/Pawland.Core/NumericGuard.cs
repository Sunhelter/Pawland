namespace Pawland.Core;

/// <summary>
/// 数值参数校验。
/// </summary>
/// <remarks>
/// <see cref="ArgumentOutOfRangeException.ThrowIfNegative"/> 与 <see cref="ArgumentOutOfRangeException.ThrowIfNegativeOrZero"/>
/// 对 <see cref="double.NaN"/> 与无穷都不抛异常（比较恒为 <see langword="false"/>），
/// 直接用它们做校验会放过让积分永不收敛的取值。这里的入口一律先判有限性再判区间。
/// </remarks>
internal static class NumericGuard
{
    /// <summary>要求为有限数。</summary>
    /// <param name="value">待校验的数值。</param>
    /// <param name="paramName">参数名，用于异常信息。</param>
    internal static void Finite(double value, string paramName)
    {
        if (!double.IsFinite(value))
        {
            throw new ArgumentOutOfRangeException(paramName, value, "必须为有限数。");
        }
    }

    /// <summary>要求为有限且非负的数。</summary>
    /// <param name="value">待校验的数值。</param>
    /// <param name="paramName">参数名，用于异常信息。</param>
    internal static void NonNegative(double value, string paramName)
    {
        Finite(value, paramName);

        if (value < 0.0)
        {
            throw new ArgumentOutOfRangeException(paramName, value, "不能为负数。");
        }
    }

    /// <summary>
    /// 要求为有限且严格为正的数。用于刚度、阻尼与各类容差：
    /// 取 0 会让弹簧永远收敛不了，上层就永远停不了渲染循环（AGENTS.md「静止零功耗」）。
    /// </summary>
    /// <param name="value">待校验的数值。</param>
    /// <param name="paramName">参数名，用于异常信息。</param>
    internal static void Positive(double value, string paramName)
    {
        Finite(value, paramName);

        if (value <= 0.0)
        {
            throw new ArgumentOutOfRangeException(paramName, value, "必须大于 0。");
        }
    }
}
