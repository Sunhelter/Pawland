namespace Pawland.Core.Capsules;

/// <summary>
/// AI 额度的三档语义档位（ADR-0006：语义色严格独立于系统强调色）。
/// </summary>
public enum QuotaUsageTone
{
    /// <summary>已用不足 80%：绿色。</summary>
    Success,

    /// <summary>已用 80%（含）到 100%（不含）：黄色。</summary>
    Caution,

    /// <summary>已用达到或超过 100%：红色。</summary>
    Critical,
}

/// <summary>
/// 额度「已用百分比」的换算与档位判定（ADR-0006、ADR-0007）。
/// </summary>
/// <remarks>
/// <para>接口给出的始终是剩余比例，而设计规范按<b>已用</b>比例着色：已用 <c>&lt; 80%</c> 绿、
/// <c>80%–99%</c> 黄、<c>≥ 100%</c> 红。设置页的横向进度条与灵动岛双环共用这里的口径，
/// 颜色因此不受 Windows 系统强调色影响。</para>
/// <para>这里只有纯数值与枚举，不引用 WPF，档位判定可以直接跑单元测试。</para>
/// </remarks>
public static class QuotaUsage
{
    /// <summary>从绿色转入黄色的已用比例下界。</summary>
    public const double CautionUsedPercent = 80.0;

    /// <summary>从黄色转入红色的已用比例下界。</summary>
    public const double CriticalUsedPercent = 100.0;

    /// <summary>把剩余比例换算成已用比例，不做裁剪。</summary>
    /// <param name="remainingPercent">剩余比例，可以为 <see langword="null"/>。</param>
    /// <returns>已用比例；剩余比例缺失或为 <see cref="double.NaN"/> 时返回 <see langword="null"/>。</returns>
    public static double? UsedPercent(double? remainingPercent)
        => remainingPercent is double remaining && double.IsFinite(remaining)
            ? CriticalUsedPercent - remaining
            : null;

    /// <summary>取进度条 / 圆弧的填充比例：已用比例裁剪到 0–100。</summary>
    /// <param name="remainingPercent">剩余比例，可以为 <see langword="null"/>。</param>
    /// <returns>0 到 100 的填充值；没有可用比例时为 0。</returns>
    public static double FillPercent(double? remainingPercent)
        => UsedPercent(remainingPercent) is double used ? Math.Clamp(used, 0.0, 100.0) : 0.0;

    /// <summary>按已用比例取档位。</summary>
    /// <param name="usedPercent">已用比例，可超过 100。</param>
    /// <returns>绿 / 黄 / 红三档；非有限值按绿色处理，避免脏数据把整条进度条刷红。</returns>
    public static QuotaUsageTone FromUsed(double usedPercent)
    {
        if (!double.IsFinite(usedPercent))
        {
            return QuotaUsageTone.Success;
        }

        if (usedPercent >= CriticalUsedPercent)
        {
            return QuotaUsageTone.Critical;
        }

        return usedPercent >= CautionUsedPercent ? QuotaUsageTone.Caution : QuotaUsageTone.Success;
    }

    /// <summary>按剩余比例取档位，供只有剩余值的调用方直接使用。</summary>
    /// <param name="remainingPercent">剩余比例，可以为 <see langword="null"/>。</param>
    /// <returns>剩余比例缺失时返回 <see cref="QuotaUsageTone.Success"/>。</returns>
    public static QuotaUsageTone FromRemaining(double? remainingPercent)
        => UsedPercent(remainingPercent) is double used ? FromUsed(used) : QuotaUsageTone.Success;
}
