using Pawland.Core.Capsules;

namespace Pawland.Core.AiQuota.Providers;

/// <summary>
/// 额度来源的数据通道（ADR-0008）：决定应用该不该为它发起网络请求。
/// </summary>
public enum AiQuotaProviderTransport
{
    /// <summary>外部桥接推送源：由篡改猴脚本在浏览器内采集后经本地回环桥接推来，应用不主动拉取。</summary>
    BridgePush = 0,

    /// <summary>主动 HTTP 拉取源：应用用个人 API Key 直接请求官方接口。</summary>
    HttpPull = 1,
}

/// <summary>
/// 单个 AI 额度来源的契约（ADR-0007、ADR-0008）。
/// </summary>
/// <remarks>
/// <para>四个网页源只保留「静态解析器 + 来源元信息」，数据一律由篡改猴脚本经
/// <c>QuotaBridgeServer</c> 推送；它们不会实现 <see cref="FetchAsync"/>，也不持有任何凭据或
/// <see cref="HttpClient"/>。只有 <see cref="AiQuotaProviderTransport.HttpPull"/> 的来源
/// （OpenCode Go）才由应用主动请求接口。</para>
/// <para>实现必须返回快照而不是抛异常：失败时给出 <see cref="AiQuotaSnapshot.Succeeded"/> 为
/// <see langword="false"/> 且带中文 <see cref="AiQuotaSnapshot.ErrorMessage"/> 的快照，
/// 让上层能隔离单源故障、回退旧缓存。</para>
/// </remarks>
public interface IAiQuotaProvider
{
    /// <summary>来源标识，与配置开关一一对应。</summary>
    AiQuotaProviderKind Kind { get; }

    string DisplayName { get; }

    /// <summary>
    /// 该来源的数据通道。默认是外部桥接推送：只有明确实现主动拉取的来源才需要覆写。
    /// </summary>
    AiQuotaProviderTransport Transport => AiQuotaProviderTransport.BridgePush;

    /// <summary>
    /// 采集一次额度，仅对 <see cref="AiQuotaProviderTransport.HttpPull"/> 的来源有意义。
    /// </summary>
    /// <param name="context">采集上下文。</param>
    /// <param name="cancellationToken">取消令牌；取消时应向外抛出，其余异常都应转换成失败快照。</param>
    /// <returns>采集结果。</returns>
    /// <remarks>
    /// 默认实现回一条失败快照而不是空实现：调度层按 <see cref="Transport"/> 过滤，正常路径不会调用到这里，
    /// 万一被误调也不会把篡改猴刚推送的快照覆盖成一份空数据。
    /// </remarks>
    Task<AiQuotaSnapshot> FetchAsync(AiQuotaFetchContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        return Task.FromResult(new AiQuotaSnapshot
        {
            Provider = Kind,
            DisplayName = DisplayName,
            FetchedAt = context.Now,
            Succeeded = false,
            ErrorMessage = $"{DisplayName} 由篡改猴脚本同步，应用不主动拉取额度。",
        });
    }
}
