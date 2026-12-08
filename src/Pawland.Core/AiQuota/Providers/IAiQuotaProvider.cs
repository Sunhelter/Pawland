using Pawland.Core.Capsules;
using Pawland.Core.Settings;

namespace Pawland.Core.AiQuota.Providers;

/// <summary>来源的数据通道：决定应用是否主动为其发起网络请求。</summary>
public enum AiQuotaProviderTransport
{
    BridgePush = 0,

    HttpPull = 1,
}

/// <summary>单个模型用量来源的契约：失败须返回带中文原因的快照，不向外抛异常。</summary>
public interface IAiQuotaProvider
{
    AiQuotaProviderKind Kind { get; }

    string DisplayName { get; }

    AiQuotaProviderTransport Transport => AiQuotaProviderTransport.BridgePush;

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

/// <summary>一次模型用量更新的上下文：配置与当前时刻，同轮多个来源共用。</summary>
public sealed class AiQuotaFetchContext
{
    private readonly Func<DateTimeOffset> _clock;

    public AiQuotaFetchContext(AiQuotaSettings settings, Func<DateTimeOffset>? clock = null)
    {
        ArgumentNullException.ThrowIfNull(settings);

        Settings = settings;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    public AiQuotaSettings Settings { get; }

    public DateTimeOffset Now => _clock();
}
