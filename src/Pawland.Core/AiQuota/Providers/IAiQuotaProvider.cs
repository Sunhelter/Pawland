using Pawland.Core.Capsules;
using Pawland.Core.Settings;

namespace Pawland.Core.AiQuota.Providers;

/// <summary>
/// 用量来源数据通道
/// </summary>
public enum AiQuotaProviderTransport
{
    BridgePush = 0,

    HttpPull = 1,
}

/// <summary>
/// 模型用量来源契约
/// </summary>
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
            $"{DisplayName} 由篡改猴脚本同步，应用不主动拉取额度。",
            context.AccountId));
    }
}

/// <summary>
/// 模型用量拉取上下文
/// </summary>
public sealed class AiQuotaFetchContext
{
    private readonly Func<DateTimeOffset> _clock;

    public AiQuotaFetchContext(
        AiQuotaSettings settings,
        Func<DateTimeOffset>? clock = null,
        string? accountId = null)
    {
        ArgumentNullException.ThrowIfNull(settings);

        Settings = settings;
        _clock = clock ?? (() => DateTimeOffset.Now);
        AccountId = QuotaEntryKey.NormalizeAccountId(accountId);
    }

    public AiQuotaSettings Settings { get; }

    public string AccountId { get; }

    public DateTimeOffset Now => _clock();
}
