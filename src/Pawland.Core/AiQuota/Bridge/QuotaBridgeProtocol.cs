using Pawland.Core.Capsules;

namespace Pawland.Core.AiQuota.Bridge;

/// <summary>
/// 油猴脚本与本地回环桥接服务之间的协议常量与来源名映射（ADR-0008）。
/// </summary>
/// <remarks>
/// 来源名固定用 <see cref="AiQuotaProviderKind"/> 的枚举名，脚本与宿主都不另立别名；
/// 这样脚本侧写错来源时能被明确拒绝，而不是静默落进一个不存在的账号。
/// </remarks>
public static class QuotaBridgeProtocol
{
    /// <summary>健康检查响应里的应用标识。</summary>
    public const string AppId = "pawland";

    /// <summary>协议版本；字段或语义变更时递增，脚本据此提示升级。</summary>
    public const int Version = 1;

    /// <summary>请求头里的配对令牌名。</summary>
    public const string TokenHeaderName = "X-Pawland-Token";

    /// <summary>判定一个来源名是否受支持，成功时给出对应枚举。</summary>
    /// <param name="name">脚本发来的来源名，前后空白会被忽略。</param>
    /// <param name="kind">解析出的来源。</param>
    /// <returns>受支持时为 <see langword="true"/>；空值、未知名字与 <c>OpenCodeGo</c> 之外的非法写法为 <see langword="false"/>。</returns>
    /// <remarks>只认枚举名，不认数字序号：<c>"3"</c> 这类写法一律按未知来源拒绝。</remarks>
    public static bool TryParseProvider(string? name, out AiQuotaProviderKind kind)
    {
        kind = default;

        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        string value = name.Trim();

        foreach (AiQuotaProviderKind candidate in Enum.GetValues<AiQuotaProviderKind>())
        {
            if (string.Equals(value, candidate.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                kind = candidate;
                return true;
            }
        }

        return false;
    }

    /// <summary>取来源在协议里的名字；未定义的枚举退回 <see cref="object.ToString"/>。</summary>
    /// <param name="kind">AI 额度来源。</param>
    public static string ProviderName(AiQuotaProviderKind kind) => kind.ToString();
}
