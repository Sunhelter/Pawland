using Pawland.Core.AiQuota.Cdp;
using Pawland.Core.Settings;

namespace Pawland.Core.AiQuota.Providers;

/// <summary>
/// 一次额度采集的上下文：配置、共享的浏览器连接与当前时刻（ADR-0007）。
/// 由 <see cref="AiQuotaCapsuleService"/> 每轮刷新创建一次，四个来源共用同一个
/// 浏览器连接，避免每次刷新都重新握手。
/// </summary>
/// <remarks>
/// 浏览器不可用时 <see cref="Cdp"/> 为 <see langword="null"/>，<see cref="CdpUnavailableReason"/>
/// 给出中文原因。来源应据此回退到缓存会话或给出操作引导，而不是抛异常。
/// </remarks>
public sealed class AiQuotaFetchContext
{
    private readonly Func<DateTimeOffset> _clock;

    /// <summary>构造采集上下文。</summary>
    /// <param name="settings">AI 额度配置。</param>
    /// <param name="cdp">已连接的 CDP 客户端；浏览器不可用时为 <see langword="null"/>。</param>
    /// <param name="cdpUnavailableReason">浏览器不可用的中文原因；可用时为空串。</param>
    /// <param name="clock">取当前时间的委托，便于测试。</param>
    public AiQuotaFetchContext(
        AiQuotaSettings settings,
        IChromiumCdpClient? cdp,
        string cdpUnavailableReason,
        Func<DateTimeOffset>? clock = null)
    {
        ArgumentNullException.ThrowIfNull(settings);

        Settings = settings;
        Cdp = cdp;
        CdpUnavailableReason = cdpUnavailableReason ?? string.Empty;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    /// <summary>AI 额度配置，读取时实时取值。</summary>
    public AiQuotaSettings Settings { get; }

    /// <summary>已连接的 CDP 客户端；浏览器未开启远程调试或连接失败时为 <see langword="null"/>。</summary>
    public IChromiumCdpClient? Cdp { get; }

    /// <summary>浏览器不可用的中文原因；<see cref="Cdp"/> 可用时为空串。</summary>
    public string CdpUnavailableReason { get; }

    /// <summary>当前时刻。</summary>
    public DateTimeOffset Now => _clock();
}
