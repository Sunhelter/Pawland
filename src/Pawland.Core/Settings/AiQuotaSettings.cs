using Pawland.Core.Capsules;

namespace Pawland.Core.Settings;

/// <summary>
/// 模型用量胶囊配置（ADR-0007、ADR-0008）：保存各来源的开关、备注与刷新节奏；
/// 个人 API Key 均经由 <see cref="Pawland.Core.Security.ISecretStore"/> 保存。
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

    /// <summary>Google 家族共享备注在 <see cref="AccountLabels"/> 中的键名。</summary>
    public const string GoogleAccountLabelKey = "Google";

    public const int DefaultBridgePort = 19820;

    /// <summary>避开需管理员权限的 1024 以下端口。</summary>
    public const int MinBridgePort = 1024;

    public const int MaxBridgePort = 65535;

    public bool GeminiWebEnabled { get; set; }
    public bool WorkBuddyEnabled { get; set; }
    public bool OpenCodeGoEnabled { get; set; }
    public bool AntigravityWebEnabled { get; set; }
    public bool DeepSeekWebEnabled { get; set; }
    public bool StitchWebEnabled { get; set; }

    /// <summary>已添加账号的来源清单，用于区分「未接入」与「已暂停更新」。</summary>
    public List<string> AttachedProviders { get; set; } = [];

    /// <summary>各来源备注别名（仅用于界面区分账号，非敏感信息）。</summary>
    public Dictionary<string, string> AccountLabels { get; set; } = [];

    public int RefreshIntervalMinutes { get; set; } = DefaultRefreshIntervalMinutes;
    public int StaggeredPollIntervalMinutes { get; set; } = DefaultStaggeredPollIntervalMinutes;
    public AiQuotaCarouselMode CarouselMode { get; set; } = AiQuotaCarouselMode.OnLatestRefresh;
    public int CarouselIntervalSeconds { get; set; } = DefaultCarouselIntervalSeconds;
    public AiQuotaProviderKind FixedCarouselProvider { get; set; } = AiQuotaProviderKind.GeminiWeb;

    /// <summary>篡改猴脚本本地回环桥接端口（仅绑定 <c>127.0.0.1</c>）。</summary>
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

    /// <summary>读取 Google 家族共享备注；优先共享键，回退读取子产品键。</summary>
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

    /// <summary>写入或清除 Google 家族共享备注，并清除子产品上的冗余备注键。</summary>
    public void SetGoogleAccountLabel(string? label)
    {
        WriteLabel(GoogleAccountLabelKey, label);

        foreach (AiQuotaProviderKind kind in AiQuotaSettingsText.GoogleProviders)
        {
            AccountLabels.Remove(kind.ToString());
        }
    }

    /// <summary>仅批量启停已接入的 Google 子产品，避免误启用未添加来源。</summary>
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
