using Pawland.App.Capsules;
using Pawland.Core.Settings;

namespace Pawland.App.SettingsUi;

/// <summary>
/// 模型用量卡片宿主抽象
/// </summary>
internal interface IProviderCardHost
{
    AiQuotaSettings Quota { get; }

    CapsuleCoordinator? Coordinator { get; }

    AvatarCacheService? Avatars { get; }

    bool IsClosed { get; }

    CancellationToken Token { get; }

    SettingsSession? Session { get; }

    string? SaveAndApply();
}

/// <summary>
/// 设置会话卡片宿主
/// </summary>
internal sealed class SettingsSessionCardHost(SettingsSession session) : IProviderCardHost
{
    public AiQuotaSettings Quota => session.Settings.Island.AiQuota;

    public CapsuleCoordinator? Coordinator => session.Coordinator;

    public AvatarCacheService? Avatars => session.Composition?.Avatars;

    public bool IsClosed => session.IsClosed;

    public CancellationToken Token => session.Token;

    public SettingsSession? Session => session;

    public string? SaveAndApply() => session.SaveAndApply();
}

/// <summary>
/// 灵动岛展开卡片宿主
/// </summary>
internal sealed class FlyoutProviderCardHost(
    AiQuotaSettings quota,
    CapsuleCoordinator coordinator,
    Action saveAndApply,
    Func<bool> isClosed,
    CancellationToken token = default) : IProviderCardHost
{
    public AiQuotaSettings Quota => quota;

    public CapsuleCoordinator? Coordinator => coordinator;

    public AvatarCacheService? Avatars => coordinator.Avatars;

    public bool IsClosed => isClosed();

    public CancellationToken Token => token;

    public SettingsSession? Session => null;

    public string? SaveAndApply()
    {
        saveAndApply();
        return null;
    }
}
