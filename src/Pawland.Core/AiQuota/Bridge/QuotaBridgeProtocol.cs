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
    /// 单账号阶段的账号标识：摄入请求未提供 <c>accountId</c> 时采用该默认值，
    /// 刷新计划同时使用该值回填，为多账号扩展预留兼容字段。
    /// </summary>
    public const string DefaultAccountId = "default";

    /// <summary>建议脚本轮询本地刷新计划的间隔（秒）。</summary>
    public const int DefaultPollIntervalSeconds = 60;

    /// <summary>脚本在请求头中上报自身轮询间隔的头名称（ADR-0008）。</summary>
    public const string PollSecondsHeaderName = "X-Pawland-Poll-Seconds";

    /// <summary>脚本轮询间隔下限（秒），避免高频轮询本地回环接口。</summary>
    public const int MinPollIntervalSeconds = 15;

    /// <summary>脚本轮询间隔上限（秒），避免手动刷新等待过久。</summary>
    public const int MaxPollIntervalSeconds = 600;

    /// <summary>
    /// 解析脚本上报的计划轮询间隔，并裁剪至 [<see cref="MinPollIntervalSeconds"/>,
    /// <see cref="MaxPollIntervalSeconds"/>]。
    /// </summary>
    /// <param name="raw">请求头原文，前后空白会被忽略。</param>
    /// <param name="seconds">裁剪后的间隔秒数。</param>
    /// <returns>
    /// 解析出正整数时为 <see langword="true"/>；空值、非数字或非正整数为
    /// <see langword="false"/>，调用方应保留上一次有效值。
    /// </returns>
    /// <remarks>
    /// 越界但合法的整数按边界值裁剪，防止局部配置异常导致整条上报被丢弃。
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

    /// <summary>判断来源名是否匹配已定义的来源枚举，成功时给出对应枚举。</summary>
    /// <param name="name">请求中的来源名，前后空白会被忽略。</param>
    /// <param name="kind">解析出的来源枚举。</param>
    /// <returns>匹配任一已定义的 <see cref="AiQuotaProviderKind"/> 枚举名时为 <see langword="true"/>；空值、未知名称或数字序号为 <see langword="false"/>。</returns>
    /// <remarks>仅接受枚举名，拒绝 <c>"3"</c> 等数字序号写法；不支持的通道（如 <c>OpenCodeGo</c>）由摄入分发器拦截。</remarks>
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

    /// <summary>获取来源的协议标识名；未定义枚举回退为 <see cref="object.ToString"/>。</summary>
    /// <param name="kind">模型用量来源。</param>
    public static string ProviderName(AiQuotaProviderKind kind) => kind.ToString();

    /// <summary>获取来源面向用户展示的名称，与 <see cref="AiQuotaSettingsText.ProviderName"/> 共用单一定义。</summary>
    /// <param name="kind">模型用量来源。</param>
    public static string DisplayName(AiQuotaProviderKind kind) => AiQuotaSettingsText.ProviderName(kind);
}
