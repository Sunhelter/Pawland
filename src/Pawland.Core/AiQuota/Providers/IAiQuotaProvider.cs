using Pawland.Core.Capsules;
using Pawland.Core.Settings;

namespace Pawland.Core.AiQuota.Providers;

/// <summary>
/// 模型用量来源的数据通道（ADR-0008）：决定应用是否主动为其发起网络请求。
/// </summary>
public enum AiQuotaProviderTransport
{
    /// <summary>外部桥接推送源：由篡改猴脚本在浏览器内获取后经本地回环桥接推送，应用不主动拉取。</summary>
    BridgePush = 0,

    /// <summary>主动 HTTP 拉取源：应用使用个人 API Key 直接请求官方接口。</summary>
    HttpPull = 1,
}

/// <summary>
/// 单个模型用量来源的契约（ADR-0007、ADR-0008）。
/// </summary>
/// <remarks>
/// <para>网页源仅保留静态解析器与来源元信息，数据由篡改猴脚本经 <c>QuotaBridgeServer</c> 推送，
/// 不实现 <see cref="FetchAsync"/>，也不持有任何凭据或 <see cref="HttpClient"/>。仅
/// <see cref="AiQuotaProviderTransport.HttpPull"/> 来源（如 OpenCode Go）由应用主动请求接口。</para>
/// <para>实现须返回快照而非抛出异常：失败时返回 <see cref="AiQuotaSnapshot.Succeeded"/> 为
/// <see langword="false"/> 且带中文 <see cref="AiQuotaSnapshot.ErrorMessage"/> 的快照，
/// 以便上层隔离单源故障并回退缓存。</para>
/// </remarks>
public interface IAiQuotaProvider
{
    /// <summary>来源标识，与配置开关一一对应。</summary>
    AiQuotaProviderKind Kind { get; }

    /// <summary>面向用户的来源展示名称。</summary>
    string DisplayName { get; }

    /// <summary>该来源的数据通道。默认为外部桥接推送；仅主动拉取来源需要覆写。</summary>
    AiQuotaProviderTransport Transport => AiQuotaProviderTransport.BridgePush;

    /// <summary>
    /// 拉取一次额度，仅对 <see cref="AiQuotaProviderTransport.HttpPull"/> 来源有效。
    /// </summary>
    /// <remarks>
    /// 默认实现返回失败快照而非空快照：调度层按 <see cref="Transport"/> 过滤，
    /// 即使被误调用也不会以空数据覆盖桥接已推送的快照。
    /// </remarks>
    Task<AiQuotaSnapshot> FetchAsync(AiQuotaFetchContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        return Task.FromResult(AiQuotaSnapshot.CreateFailure(
            Kind,
            DisplayName,
            context.Now,
            $"{DisplayName} 由篡改猴脚本同步，应用不主动拉取额度。"));
    }
}

/// <summary>
/// 一次模型用量更新的上下文，包含配置与当前时刻（ADR-0007、ADR-0008）。
/// 由 <see cref="AiQuotaCapsuleService"/> 每轮创建，同一轮内多个来源共用同一实例。
/// </summary>
/// <remarks>仅承载配置与时钟，供主动 HTTP 拉取源使用；网页源数据由篡改猴脚本经本地桥接推送。</remarks>
public sealed class AiQuotaFetchContext
{
    private readonly Func<DateTimeOffset> _clock;

    /// <summary>构造额度拉取上下文。</summary>
    /// <param name="settings">模型用量配置，读取时实时取值。</param>
    /// <param name="clock">取当前时间的委托，便于测试。</param>
    public AiQuotaFetchContext(AiQuotaSettings settings, Func<DateTimeOffset>? clock = null)
    {
        ArgumentNullException.ThrowIfNull(settings);

        Settings = settings;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    /// <summary>模型用量配置，读取时实时取值。</summary>
    public AiQuotaSettings Settings { get; }

    /// <summary>本次拉取的当前时刻。</summary>
    public DateTimeOffset Now => _clock();
}
