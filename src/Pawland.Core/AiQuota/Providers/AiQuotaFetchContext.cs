using Pawland.Core.Settings;

namespace Pawland.Core.AiQuota.Providers;

/// <summary>
/// 一次模型用量更新的上下文，包含配置与当前时刻（ADR-0007、ADR-0008）。
/// 由 <see cref="AiQuotaCapsuleService"/> 每轮创建，同一轮内多个来源共用同一实例。
/// </summary>
/// <remarks>
/// 仅承载配置与时钟，供主动 HTTP 拉取源（如 OpenCode Go）使用；网页源数据由篡改猴脚本经本地桥接推送。
/// </remarks>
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
