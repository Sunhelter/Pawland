namespace Pawland.Core.Forms;

/// <summary>收起态胶囊上可以出现的槽位，按从左到右的显示顺序排列。</summary>
public enum CapsuleSlot
{
    /// <summary>时间，始终保留。</summary>
    Clock = 0,

    /// <summary>天气摘要（符号 + 温度）。</summary>
    Weather = 1,

    /// <summary>AI 额度摘要（最紧剩余百分比）。</summary>
    AiQuota = 2,
}

/// <summary>
/// 收起态胶囊的槽位与宽度档位（ADR-0006、ADR-0007）。
/// </summary>
/// <remarks>
/// <para>胶囊是非分层窗口，每帧改宽度会让 DWM 反复重绘亚克力并出现闪烁，因此宽度只能取
/// 有限的几档预设值，并且只在胶囊开关变化导致槽位数量变化时切换一次。</para>
/// <para>档位是查表而不是按槽位相加：相加出来的宽度会随实现细节变化，用户看到的就是「开关一下宽度变了两次」。
/// 查表能保证同一组开关永远是同一个宽度。</para>
/// </remarks>
public static class CapsuleLayout
{
    /// <summary>胶囊高度（DIP），所有档位共用。</summary>
    public const double Height = 40;

    /// <summary>只有时间的档位宽度（DIP）。</summary>
    public const double ClockOnlyWidth = 136;

    /// <summary>时间 + 天气的档位宽度（DIP）。</summary>
    public const double WeatherWidth = 196;

    /// <summary>时间 + AI 额度的档位宽度（DIP）。</summary>
    public const double QuotaWidth = 184;

    /// <summary>时间 + 天气 + AI 额度的档位宽度（DIP）。</summary>
    public const double FullWidth = 244;

    /// <summary>按胶囊开关取槽位列表，顺序即显示顺序。</summary>
    /// <param name="weatherEnabled">是否显示天气槽位。</param>
    /// <param name="quotaEnabled">是否显示 AI 额度槽位。</param>
    /// <returns>至少包含 <see cref="CapsuleSlot.Clock"/> 的槽位列表。</returns>
    public static IReadOnlyList<CapsuleSlot> SlotsFor(bool weatherEnabled, bool quotaEnabled)
    {
        var slots = new List<CapsuleSlot>(3) { CapsuleSlot.Clock };

        if (weatherEnabled)
        {
            slots.Add(CapsuleSlot.Weather);
        }

        if (quotaEnabled)
        {
            slots.Add(CapsuleSlot.AiQuota);
        }

        return slots;
    }

    /// <summary>判断某个槽位在当前开关下是否显示。</summary>
    /// <param name="weatherEnabled">是否显示天气槽位。</param>
    /// <param name="quotaEnabled">是否显示 AI 额度槽位。</param>
    /// <param name="slot">待判断的槽位。</param>
    /// <returns>该槽位是否可见；时间槽位恒为 <see langword="true"/>。</returns>
    public static bool HasSlot(bool weatherEnabled, bool quotaEnabled, CapsuleSlot slot) => slot switch
    {
        CapsuleSlot.Clock => true,
        CapsuleSlot.Weather => weatherEnabled,
        CapsuleSlot.AiQuota => quotaEnabled,
        _ => false,
    };

    /// <summary>按胶囊开关取预设宽度档位。</summary>
    /// <param name="weatherEnabled">是否显示天气槽位。</param>
    /// <param name="quotaEnabled">是否显示 AI 额度槽位。</param>
    /// <returns>四个固定档位之一（DIP）。</returns>
    public static double WidthFor(bool weatherEnabled, bool quotaEnabled) => (weatherEnabled, quotaEnabled) switch
    {
        (true, true) => FullWidth,
        (true, false) => WeatherWidth,
        (false, true) => QuotaWidth,
        _ => ClockOnlyWidth,
    };
}
