using System.Text.Json.Serialization;
using Pawland.Core.AiQuota.Providers;

namespace Pawland.Core.Capsules;

/// <summary>
/// 模型用量来源
/// </summary>
public enum AiQuotaProviderKind
{
    GeminiWeb = 0,
    WorkBuddy = 1,
    OpenCodeGo = 2,
    AntigravityWeb = 3,
    DeepSeekWeb = 4,
    StitchWeb = 5,
}

/// <summary>
/// 重置时刻可信精度
/// </summary>
public enum ResetTimePrecision
{
    Unknown = 0,
    Day = 1,
    Hour = 2,
    Minute = 3,
    Second = 4,
}

/// <summary>
/// 额度已用语义档位
/// </summary>
public enum QuotaUsageTone
{
    Success,
    Caution,
    Critical,
}

/// <summary>
/// 额度已用比例与档位换算
/// </summary>
public static class QuotaUsage
{
    public const double CautionUsedPercent = 80.0;

    public const double CriticalUsedPercent = 100.0;

    /// <summary>
    /// 剩余比例换算已用比例
    /// </summary>
    public static double? UsedPercent(double? remainingPercent)
        => remainingPercent is double remaining && double.IsFinite(remaining)
            ? CriticalUsedPercent - remaining
            : null;

    /// <summary>
    /// 裁剪已用比例至有效区间
    /// </summary>
    public static double FillPercent(double? remainingPercent)
        => UsedPercent(remainingPercent) is double used ? Math.Clamp(used, 0.0, 100.0) : 0.0;

    /// <summary>
    /// 按已用比例判定语义档位
    /// </summary>
    public static QuotaUsageTone FromUsed(double usedPercent)
    {
        // 非有限值按绿色处理，避免脏数据把进度条刷红。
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

    public static QuotaUsageTone FromRemaining(double? remainingPercent)
        => UsedPercent(remainingPercent) is double used ? FromUsed(used) : QuotaUsageTone.Success;
}

/// <summary>
/// 单个额度窗口
/// </summary>
public sealed class QuotaWindow
{
    public string? Group { get; set; }

    public string Label { get; set; } = string.Empty;

    public double? RemainingPercent { get; set; }

    public double? RemainingAmount { get; set; }

    public double? UsedAmount { get; set; }

    public double? TotalAmount { get; set; }

    public string Unit { get; set; } = string.Empty;

    public DateTimeOffset? ResetsAt { get; set; }

    public TimeSpan? ResetCountdown { get; set; }

    public ResetTimePrecision ResetPrecision { get; set; }

    public string ResetInText { get; set; } = string.Empty;

    [JsonIgnore]
    public bool IsPercentage => RemainingPercent.HasValue;
}

/// <summary>
/// 单个来源的额度快照
/// </summary>
public sealed class AiQuotaSnapshot
{
    public static readonly TimeSpan DefaultStaleAge = TimeSpan.FromHours(2);

    private IReadOnlyList<QuotaWindow> _windows = [];

    public AiQuotaProviderKind Provider { get; set; }

    public string DisplayName { get; set; } = string.Empty;

    public string PlanName { get; set; } = string.Empty;

    public string AccountLabel { get; set; } = string.Empty;

    public DateTimeOffset FetchedAt { get; set; }

    public IReadOnlyList<QuotaWindow> Windows
    {
        get => _windows;
        set => _windows = value ?? [];
    }

    public bool Succeeded { get; set; } = true;

    public string? ErrorMessage { get; set; }

    public bool IsStale { get; set; }

    /// <summary>
    /// 判断快照在指定时刻是否已过期
    /// </summary>
    public bool IsExpiredAt(DateTimeOffset now, TimeSpan? maxAge = null)
    {
        if (IsStale)
        {
            return true;
        }

        if (FetchedAt != default && now - FetchedAt > (maxAge ?? DefaultStaleAge))
        {
            return true;
        }

        foreach (QuotaWindow window in _windows)
        {
            if (window?.ResetsAt is DateTimeOffset resetsAt && resetsAt <= now)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 过滤掉指定来源在界面中隐藏的窗口
    /// </summary>
    public IReadOnlyList<QuotaWindow> VisibleWindows()
    {
        if (Provider != AiQuotaProviderKind.AntigravityWeb || _windows.Count == 0)
        {
            return _windows;
        }

        var visible = new List<QuotaWindow>(_windows.Count);
        foreach (QuotaWindow window in _windows)
        {
            if (window is not null && !IsHiddenAntigravityWindow(window))
            {
                visible.Add(window);
            }
        }

        return AntigravityWebQuotaProvider.OrderWindowsByPeriod(visible);
    }

    /// <summary>
    /// 取百分比窗口最紧剩余比例
    /// </summary>
    public double? TightestRemainingPercent()
    {
        double? tightest = null;

        foreach (QuotaWindow window in VisibleWindows())
        {
            if (window?.RemainingPercent is not double percent || !double.IsFinite(percent))
            {
                continue;
            }

            double clamped = Math.Clamp(percent, 0.0, 100.0);
            if (tightest is null || clamped < tightest.Value)
            {
                tightest = clamped;
            }
        }

        return tightest;
    }

    private static bool IsHiddenAntigravityWindow(QuotaWindow window)
        => (window.Group?.Contains("Claude", StringComparison.OrdinalIgnoreCase) ?? false)
            || window.Label.Contains("Claude", StringComparison.OrdinalIgnoreCase);

    internal AiQuotaSnapshot AsFailure(string message)
    {
        Succeeded = false;
        ErrorMessage = message;
        Windows = [];
        return this;
    }

    internal static AiQuotaSnapshot CreateFailure(
        AiQuotaProviderKind provider,
        string displayName,
        DateTimeOffset fetchedAt,
        string message) => new()
        {
            Provider = provider,
            DisplayName = displayName,
            FetchedAt = fetchedAt,
            Succeeded = false,
            ErrorMessage = message,
            Windows = [],
        };
}

/// <summary>
/// 模型用量离线缓存状态
/// </summary>
public sealed class AiQuotaCacheState
{
    private IReadOnlyList<AiQuotaSnapshot> _snapshots = [];

    public DateTimeOffset SavedAt { get; set; }

    public IReadOnlyList<AiQuotaSnapshot> Snapshots
    {
        get => _snapshots;
        set => _snapshots = value ?? [];
    }

    public AiQuotaSnapshot? Find(AiQuotaProviderKind provider)
    {
        foreach (AiQuotaSnapshot snapshot in _snapshots)
        {
            if (snapshot is not null && snapshot.Provider == provider)
            {
                return snapshot;
            }
        }

        return null;
    }
}
