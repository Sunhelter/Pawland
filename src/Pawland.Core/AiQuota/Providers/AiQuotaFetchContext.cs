using Pawland.Core.Settings;

namespace Pawland.Core.AiQuota.Providers;

/// <summary>
/// 一次额度采集的上下文：配置与当前时刻（ADR-0007、ADR-0008）。
/// 由 <see cref="AiQuotaCapsuleService"/> 每轮刷新创建一次，同一轮内多个来源共用同一份。
/// </summary>
/// <remarks>
/// 去 CDP 之后上下文不再承载任何浏览器连接：网页源的数据由篡改猴脚本经本地回环桥接推送，
/// 应用侧只剩 OpenCode Go 这一个主动 HTTP 来源。
/// </remarks>
public sealed class AiQuotaFetchContext
{
    private readonly Func<DateTimeOffset> _clock;

    /// <param name="settings">AI 额度配置，读取时实时取值。</param>
    /// <param name="clock">取当前时间的委托，便于测试。</param>
    public AiQuotaFetchContext(AiQuotaSettings settings, Func<DateTimeOffset>? clock = null)
    {
        ArgumentNullException.ThrowIfNull(settings);

        Settings = settings;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    /// <summary>AI 额度配置，读取时实时取值。</summary>
    public AiQuotaSettings Settings { get; }

    /// <summary>本次采集的当前时刻。</summary>
    public DateTimeOffset Now => _clock();
}
