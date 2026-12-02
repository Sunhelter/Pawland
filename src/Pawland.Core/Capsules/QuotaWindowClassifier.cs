namespace Pawland.Core.Capsules;

/// <summary>额度窗口在灵动岛双环上的角色（ADR-0007）。</summary>
public enum QuotaWindowRole
{
    /// <summary>无法从标签判断窗口周期。</summary>
    Unknown = 0,

    /// <summary>滚动 / 5 小时窗口，画外环。</summary>
    Rolling = 1,

    /// <summary>每周窗口，画内环。</summary>
    Weekly = 2,

    /// <summary>每月窗口，双环不展示，只在设置页的进度条里出现。</summary>
    Monthly = 3,
}

/// <summary>
/// 双环窗口的挑选（ADR-0007）。各站点的窗口标签随界面语言变化（「滚动 5 小时」「每周」
/// 「Five Hour Limit Remaining」「Weekly Limit Remaining」），这里统一按语义归类，
/// 认不出来时按接口顺序兜底，保证圆环始终有可展示的窗口。
/// </summary>
public static class QuotaWindowClassifier
{
    /// <summary>按标签判断窗口的周期角色。</summary>
    /// <param name="window">额度窗口。</param>
    /// <returns>识别出的角色；标签为空或无法识别时为 <see cref="QuotaWindowRole.Unknown"/>。</returns>
    public static QuotaWindowRole Classify(QuotaWindow window)
    {
        ArgumentNullException.ThrowIfNull(window);

        string label = window.Label;
        if (string.IsNullOrWhiteSpace(label))
        {
            return QuotaWindowRole.Unknown;
        }

        // 先判周与月：中文的「每周」含「周」、「每月」含「月」，与时长词没有交集，
        // 英文的 weekly / monthly 也不会命中 hour。
        if (ContainsAny(label, "周", "week"))
        {
            return QuotaWindowRole.Weekly;
        }

        if (ContainsAny(label, "月", "month"))
        {
            return QuotaWindowRole.Monthly;
        }

        if (ContainsAny(label, "小时", "hour", "rolling", "滚动", "5h", "short"))
        {
            return QuotaWindowRole.Rolling;
        }

        return QuotaWindowRole.Unknown;
    }

    /// <summary>
    /// 从来源的窗口中挑出外环与内环要用的两个百分比窗口。
    /// </summary>
    /// <param name="windows">来源的全部额度窗口。</param>
    /// <returns>外环（5 小时 / 滚动）与内环（每周）窗口；来源只有一个窗口时内环为空。</returns>
    public static RingWindows SelectRingWindows(IReadOnlyList<QuotaWindow> windows)
    {
        ArgumentNullException.ThrowIfNull(windows);

        QuotaWindow? shortWindow = null;
        QuotaWindow? weeklyWindow = null;

        foreach (QuotaWindow window in windows)
        {
            if (window?.RemainingPercent is not double percent || !double.IsFinite(percent))
            {
                continue;
            }

            switch (Classify(window))
            {
                case QuotaWindowRole.Rolling when shortWindow is null:
                    shortWindow = window;
                    break;
                case QuotaWindowRole.Weekly when weeklyWindow is null:
                    weeklyWindow = window;
                    break;
                default:
                    break;
            }
        }

        // 标签认不出来（或站点只给了窗口没给名字）时按接口顺序兜底：
        // 第一个窗口当外环、第二个当内环，至少让用户看到最近的额度变化。
        foreach (QuotaWindow window in windows)
        {
            if (shortWindow is null && IsUsable(window, except: weeklyWindow))
            {
                shortWindow = window;
                continue;
            }

            if (weeklyWindow is null && IsUsable(window, except: shortWindow))
            {
                weeklyWindow = window;
            }
        }

        return new RingWindows(shortWindow, weeklyWindow);
    }

    /// <summary>判断窗口是否可用于双环，并排除已经被另一环占用的实例。</summary>
    /// <param name="window">待判断的窗口。</param>
    /// <param name="except">另一环已占用的窗口。</param>
    private static bool IsUsable(QuotaWindow? window, QuotaWindow? except)
        => window is not null
            && !ReferenceEquals(window, except)
            && window.RemainingPercent is double percent
            && double.IsFinite(percent);

    /// <summary>判断文本是否包含任意一个片段（忽略大小写）。</summary>
    /// <param name="text">待检查的文本。</param>
    /// <param name="markers">片段集合。</param>
    private static bool ContainsAny(string text, params string[] markers)
    {
        foreach (string marker in markers)
        {
            if (text.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>双环要展示的两个窗口。</summary>
/// <param name="Rolling">外环窗口（滚动 / 5 小时），没有时为 <see langword="null"/>。</param>
/// <param name="Weekly">内环窗口（每周），没有时为 <see langword="null"/>。</param>
public readonly record struct RingWindows(QuotaWindow? Rolling, QuotaWindow? Weekly);
