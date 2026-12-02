namespace Pawland.Core.Forms;

/// <summary>收起态灵动岛上可以出现的槽位，按从左到右的固定顺序排列（ADR-0006）。</summary>
public enum CapsuleSlot
{
    /// <summary>Pawland 标识，始终保留。</summary>
    Logo = 0,

    /// <summary>天气摘要（符号 + 温度）。</summary>
    Weather = 1,

    /// <summary>AI 额度单源轮播摘要。</summary>
    AiQuota = 2,
}

/// <summary>
/// 收起态灵动岛的固定尺寸与槽位宽度档位（ADR-0006、ADR-0007）。
/// </summary>
/// <remarks>
/// <para>收起态窗口不允许随内容改尺寸：每帧改宽高会让 DWM 反复重绘亚克力并闪烁，
/// 因此宽度只能取有限几档预设值，并且只在槽位开关变化时切换一次；文字长度变化由槽位内的固定
/// <see cref="AiSlotMinWidth"/> 吸收。</para>
/// <para>两种外观的高度不同：悬浮胶囊态 36，物理刘海附着态 40（多出的高度用于反向圆角过渡）。</para>
/// </remarks>
public static class CapsuleLayout
{
    /// <summary>悬浮胶囊态的固定高度（DIP）。</summary>
    public const double FloatingCapsuleHeight = 36.0;

    /// <summary>物理刘海附着态的固定高度（DIP）。</summary>
    public const double NotchAttachedHeight = 40.0;

    /// <summary>只有 Pawland 标识时的宽度（DIP）。</summary>
    public const double LogoOnlyWidth = 66.0;

    /// <summary>标识 + 天气的宽度（DIP）。</summary>
    public const double WeatherWidth = 132.0;

    /// <summary>标识 + AI 额度的宽度（DIP）。</summary>
    public const double AiWidth = 172.0;

    /// <summary>标识 + 天气 + AI 额度的宽度（DIP）。</summary>
    public const double FullWidth = 238.0;

    /// <summary>AI 槽位的固定最小宽度（DIP），避免百分比、积分与余额长度差异导致文字左右跳动。</summary>
    public const double AiSlotMinWidth = 78.0;

    /// <summary>取某种外观对应的固定高度（DIP）。</summary>
    /// <param name="appearance">收起态外观形态。</param>
    /// <returns>悬浮胶囊态为 36，物理刘海附着态为 40。</returns>
    public static double HeightFor(IslandAppearance appearance)
        => appearance == IslandAppearance.NotchAttached ? NotchAttachedHeight : FloatingCapsuleHeight;

    /// <summary>按槽位开关取槽位列表，顺序即显示顺序。</summary>
    /// <param name="weatherEnabled">是否显示天气槽位。</param>
    /// <param name="quotaEnabled">是否显示 AI 额度槽位。</param>
    /// <returns>至少包含 <see cref="CapsuleSlot.Logo"/> 的槽位列表。</returns>
    public static IReadOnlyList<CapsuleSlot> SlotsFor(bool weatherEnabled, bool quotaEnabled)
    {
        var slots = new List<CapsuleSlot>(3) { CapsuleSlot.Logo };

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
    /// <returns>该槽位是否可见；标识槽位恒为 <see langword="true"/>。</returns>
    public static bool HasSlot(bool weatherEnabled, bool quotaEnabled, CapsuleSlot slot) => slot switch
    {
        CapsuleSlot.Logo => true,
        CapsuleSlot.Weather => weatherEnabled,
        CapsuleSlot.AiQuota => quotaEnabled,
        _ => false,
    };

    /// <summary>按槽位开关取预设宽度档位。</summary>
    /// <param name="weatherEnabled">是否显示天气槽位。</param>
    /// <param name="quotaEnabled">是否显示 AI 额度槽位。</param>
    /// <returns>四个固定档位之一（DIP）。</returns>
    public static double WidthFor(bool weatherEnabled, bool quotaEnabled) => (weatherEnabled, quotaEnabled) switch
    {
        (true, true) => FullWidth,
        (true, false) => WeatherWidth,
        (false, true) => AiWidth,
        _ => LogoOnlyWidth,
    };

    /// <summary>收起态与展开态之间的留白（DIP）：附着态平齐相接，悬浮态留出 8px 网格间距。</summary>
    /// <param name="appearance">收起态外观形态。</param>
    /// <returns>物理刘海附着态为 0，悬浮胶囊态为 8。</returns>
    public static double FlyoutGapDipFor(IslandAppearance appearance)
        => appearance == IslandAppearance.NotchAttached ? 0.0 : IslandPlacement.DefaultFlyoutGapDip;
}
