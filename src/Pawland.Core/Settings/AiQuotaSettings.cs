using Pawland.Core.Capsules;

namespace Pawland.Core.Settings;

/// <summary>
/// 模型用量胶囊配置
/// </summary>
public sealed class AiQuotaSettings
{
    public const int MinRefreshIntervalMinutes = 1;
    public const int MaxRefreshIntervalMinutes = 60;
    public const int DefaultRefreshIntervalMinutes = 5;

    public const int MinStaggeredPollIntervalMinutes = 1;
    public const int MaxStaggeredPollIntervalMinutes = 60;
    public const int DefaultStaggeredPollIntervalMinutes = 2;

    public const int MinCarouselIntervalSeconds = 5;
    public const int MaxCarouselIntervalSeconds = 600;
    public const int DefaultCarouselIntervalSeconds = 15;

    public const int MaxAccountLabelLength = 24;
    public const string GoogleAccountLabelKey = "Google";

    public static int DefaultBridgePort => AppBuildProfile.Current.DefaultBridgePort;

    // 避开需管理员权限的 1024 以下端口。
    public const int MinBridgePort = 1024;

    public const int MaxBridgePort = 65535;

    public bool Enabled { get; set; } = true;

    public bool GeminiWebEnabled { get; set; }
    public bool WorkBuddyEnabled { get; set; }
    public bool OpenCodeGoEnabled { get; set; }
    public bool AntigravityWebEnabled { get; set; }
    public bool DeepSeekWebEnabled { get; set; }
    public bool StitchWebEnabled { get; set; }

    public List<string> AttachedProviders { get; set; } = [];
    public Dictionary<string, string> AccountLabels { get; set; } = [];

    public int RefreshIntervalMinutes { get; set; } = DefaultRefreshIntervalMinutes;
    public int StaggeredPollIntervalMinutes { get; set; } = DefaultStaggeredPollIntervalMinutes;
    public AiQuotaCapsuleDisplayMode CapsuleDisplayMode { get; set; } = AiQuotaCapsuleDisplayMode.SingleCarousel;
    public AiQuotaDisplayStyle DisplayStyle { get; set; } = AiQuotaDisplayStyle.DualRing;
    public AiQuotaCarouselMode CarouselMode { get; set; } = AiQuotaCarouselMode.OnLatestRefresh;
    public int CarouselIntervalSeconds { get; set; } = DefaultCarouselIntervalSeconds;
    public AiQuotaProviderKind FixedCarouselProvider { get; set; } = AiQuotaProviderKind.GeminiWeb;
    public int BridgePort { get; set; } = DefaultBridgePort;

    public bool IsProviderEnabled(AiQuotaProviderKind kind) => kind switch
    {
        AiQuotaProviderKind.GeminiWeb => GeminiWebEnabled,
        AiQuotaProviderKind.WorkBuddy => WorkBuddyEnabled,
        AiQuotaProviderKind.OpenCodeGo => OpenCodeGoEnabled,
        AiQuotaProviderKind.AntigravityWeb => AntigravityWebEnabled,
        AiQuotaProviderKind.DeepSeekWeb => DeepSeekWebEnabled,
        AiQuotaProviderKind.StitchWeb => StitchWebEnabled,
        _ => false,
    };

    /// <summary>
    /// 统计已启用的同类来源数量
    /// </summary>
    public int CountEnabledProviders(bool balanceProviders)
        => AiQuotaSettingsText.ProviderDisplayOrder.Count(
            kind => IsProviderEnabled(kind) && CapsuleSummary.IsBalanceProvider(kind) == balanceProviders);

    public bool SetProviderEnabled(AiQuotaProviderKind kind, bool enabled)
    {
        if (IsProviderEnabled(kind) == enabled)
        {
            return false;
        }

        switch (kind)
        {
            case AiQuotaProviderKind.GeminiWeb: GeminiWebEnabled = enabled; break;
            case AiQuotaProviderKind.WorkBuddy: WorkBuddyEnabled = enabled; break;
            case AiQuotaProviderKind.OpenCodeGo: OpenCodeGoEnabled = enabled; break;
            case AiQuotaProviderKind.AntigravityWeb: AntigravityWebEnabled = enabled; break;
            case AiQuotaProviderKind.DeepSeekWeb: DeepSeekWebEnabled = enabled; break;
            case AiQuotaProviderKind.StitchWeb: StitchWebEnabled = enabled; break;
            default: return false;
        }

        return true;
    }

    public bool IsProviderAttached(AiQuotaProviderKind kind)
        => Enum.IsDefined(kind) && AttachedProviders.Contains(kind.ToString(), StringComparer.Ordinal);

    public bool AttachProvider(AiQuotaProviderKind kind)
    {
        if (!Enum.IsDefined(kind) || IsProviderAttached(kind))
        {
            return false;
        }

        AttachedProviders.Add(kind.ToString());
        return true;
    }

    public bool DetachProvider(AiQuotaProviderKind kind)
        => Enum.IsDefined(kind) && AttachedProviders.Remove(kind.ToString());

    public string GetAccountLabel(AiQuotaProviderKind kind) => ReadLabel(kind.ToString());

    public void SetAccountLabel(AiQuotaProviderKind kind, string? label) => WriteLabel(kind.ToString(), label);

    public bool HasAnyAttachedGoogleProvider() => AiQuotaSettingsText.GoogleProviders.Any(IsProviderAttached);

    public bool HasAnyEnabledGoogleProvider() => AiQuotaSettingsText.GoogleProviders.Any(IsProviderEnabled);

    /// <summary>
    /// 读取 Google 家族共享备注
    /// </summary>
    public string GetGoogleAccountLabel()
    {
        string shared = ReadLabel(GoogleAccountLabelKey);
        if (shared.Length > 0)
        {
            return shared;
        }

        foreach (AiQuotaProviderKind kind in AiQuotaSettingsText.GoogleProviders)
        {
            string label = GetAccountLabel(kind);
            if (label.Length > 0)
            {
                return label;
            }
        }

        return string.Empty;
    }

    /// <summary>
    /// 写入 Google 家族共享备注
    /// </summary>
    public void SetGoogleAccountLabel(string? label)
    {
        WriteLabel(GoogleAccountLabelKey, label);

        foreach (AiQuotaProviderKind kind in AiQuotaSettingsText.GoogleProviders)
        {
            AccountLabels.Remove(kind.ToString());
        }
    }

    /// <summary>
    /// 批量启停已接入 Google 子产品
    /// </summary>
    public bool SetGoogleProvidersEnabled(bool enabled)
    {
        bool changed = false;

        foreach (AiQuotaProviderKind kind in AiQuotaSettingsText.GoogleProviders)
        {
            if (IsProviderAttached(kind))
            {
                changed |= SetProviderEnabled(kind, enabled);
            }
        }

        return changed;
    }

    public bool DetachAllGoogleProviders()
    {
        bool changed = false;

        foreach (AiQuotaProviderKind kind in AiQuotaSettingsText.GoogleProviders)
        {
            changed |= SetProviderEnabled(kind, false);
            changed |= DetachProvider(kind);
            changed |= AccountLabels.Remove(kind.ToString());
        }

        changed |= AccountLabels.Remove(GoogleAccountLabelKey);
        return changed;
    }

    internal void Normalize()
    {
        if (!Enum.IsDefined(CapsuleDisplayMode))
        {
            CapsuleDisplayMode = AiQuotaCapsuleDisplayMode.SingleCarousel;
        }

        if (!Enum.IsDefined(DisplayStyle))
        {
            DisplayStyle = AiQuotaDisplayStyle.DualRing;
        }

        // 数值风格只采用单源轮播展示，不启用双环全铺。
        if (DisplayStyle == AiQuotaDisplayStyle.Numeric)
        {
            CapsuleDisplayMode = AiQuotaCapsuleDisplayMode.SingleCarousel;
        }

        if (!Enum.IsDefined(CarouselMode))
        {
            CarouselMode = AiQuotaCarouselMode.OnLatestRefresh;
        }

        if (!Enum.IsDefined(FixedCarouselProvider))
        {
            FixedCarouselProvider = AiQuotaProviderKind.GeminiWeb;
        }

        // 仅保留已定义来源，并将已启用来源补入已接入清单。
        AttachedProviders = [.. Enum.GetValues<AiQuotaProviderKind>()
            .Where(kind => IsProviderEnabled(kind)
                || (AttachedProviders?.Contains(kind.ToString(), StringComparer.Ordinal) ?? false))
            .Select(kind => kind.ToString())];

        if (AccountLabels is null)
        {
            AccountLabels = [];
        }
        else
        {
            foreach (string key in AccountLabels.Keys.ToArray())
            {
                WriteLabel(key, AccountLabels[key]);
            }
        }

        RefreshIntervalMinutes = Math.Clamp(
            RefreshIntervalMinutes,
            MinRefreshIntervalMinutes,
            MaxRefreshIntervalMinutes);
        StaggeredPollIntervalMinutes = Math.Clamp(
            StaggeredPollIntervalMinutes,
            MinStaggeredPollIntervalMinutes,
            MaxStaggeredPollIntervalMinutes);
        CarouselIntervalSeconds = Math.Clamp(
            CarouselIntervalSeconds,
            MinCarouselIntervalSeconds,
            MaxCarouselIntervalSeconds);

        if (BridgePort is < MinBridgePort or > MaxBridgePort)
        {
            BridgePort = DefaultBridgePort;
        }
    }

    private string ReadLabel(string key)
        => AccountLabels.TryGetValue(key, out string? label) ? label?.Trim() ?? string.Empty : string.Empty;

    private void WriteLabel(string key, string? label)
    {
        string trimmed = label?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            AccountLabels.Remove(key);
            return;
        }

        AccountLabels[key] = trimmed.Length > MaxAccountLabelLength
            ? trimmed[..MaxAccountLabelLength]
            : trimmed;
    }
}
