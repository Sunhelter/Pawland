using System.Globalization;
using Pawland.Core.Capsules;

namespace Pawland.Core.AiQuota.Bridge;

/// <summary>
/// 篡改猴脚本与本地回环桥接服务之间的协议常量与来源名映射（ADR-0008）。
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

    /// <summary>
    /// 单账号阶段的账号标识：摄入请求不填 <c>accountId</c> 时按这个值处理，刷新计划也用它回填，
    /// 为 Phase 4 多账号预留字段而不改变现有协议形状。
    /// </summary>
    public const string DefaultAccountId = "default";

    /// <summary>建议脚本轮询本地刷新计划的间隔（秒）。</summary>
    public const int DefaultPollIntervalSeconds = 60;

    /// <summary>脚本在请求头里上报自身轮询间隔用的头名（ADR-0008 演进）。</summary>
    public const string PollSecondsHeaderName = "X-Pawland-Poll-Seconds";

    /// <summary>脚本轮询间隔的下限（秒）：比这更快只会白刷本地回环。</summary>
    public const int MinPollIntervalSeconds = 15;

    /// <summary>脚本轮询间隔的上限（秒）：比这更慢时「立即刷新」的等待已经失去意义。</summary>
    public const int MaxPollIntervalSeconds = 600;

    /// <summary>
    /// 解析脚本上报的计划轮询间隔，并按 [<see cref="MinPollIntervalSeconds"/>,
    /// <see cref="MaxPollIntervalSeconds"/>] 裁剪。
    /// </summary>
    /// <param name="raw">请求头原文，前后空白会被忽略。</param>
    /// <param name="seconds">裁剪后的间隔秒数。</param>
    /// <returns>
    /// 能解析出正整数时为 <see langword="true"/>；空值、非数字与非正整数（<c>0</c>、负数）为
    /// <see langword="false"/>，调用方应保留上一次的有效值。
    /// </returns>
    /// <remarks>
    /// 越界但仍合法的整数按边界值处理：脚本把 5 秒或 3600 秒传上来只说明它那侧配置异常，
    /// 服务端按自己的口径收窄，而不是整条上报作废。
    /// </remarks>
    public static bool TryParsePollIntervalSeconds(string? raw, out int seconds)
    {
        seconds = 0;

        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        if (!int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) || value <= 0)
        {
            return false;
        }

        seconds = Math.Clamp(value, MinPollIntervalSeconds, MaxPollIntervalSeconds);
        return true;
    }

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

    /// <summary>
    /// 取来源面向用户展示的名称，与各 Provider 的 <c>DisplayName</c> 保持一致。
    /// </summary>
    /// <param name="kind">AI 额度来源。</param>
    /// <remarks>
    /// 协议的 <c>provider</c> 字段必须是枚举名（脚本据此核对来源），但提示文案与失败快照的
    /// <c>DisplayName</c> 不能出现 <c>GeminiWeb</c> 这种内部写法，两套名字在这里一次对齐。
    /// </remarks>
    public static string DisplayName(AiQuotaProviderKind kind) => kind switch
    {
        AiQuotaProviderKind.GeminiWeb => "Gemini",
        AiQuotaProviderKind.AntigravityWeb => "Antigravity",
        AiQuotaProviderKind.WorkBuddy => "WorkBuddy",
        AiQuotaProviderKind.DeepSeekWeb => "DeepSeek",
        AiQuotaProviderKind.StitchWeb => "Stitch",
        AiQuotaProviderKind.OpenCodeGo => "OpenCode Go",
        _ => kind.ToString(),
    };
}
