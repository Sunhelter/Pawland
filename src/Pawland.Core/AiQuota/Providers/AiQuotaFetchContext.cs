using Pawland.Core.AiQuota.Cdp;
using Pawland.Core.Settings;

namespace Pawland.Core.AiQuota.Providers;

/// <summary>
/// 一次额度采集的上下文：配置、按需取得的浏览器连接与当前时刻（ADR-0007）。
/// 由 <see cref="AiQuotaCapsuleService"/> 每轮刷新创建一次，同一轮内多个来源共用同一个连接。
/// </summary>
/// <remarks>
/// <para>浏览器连接是惰性的：只有来源确实需要（会话失效要续期、或页面是唯一数据源）时才通过
/// <see cref="GetCdpAsync"/> 申请，避免「有缓存会话也先连一次浏览器」。</para>
/// <para>浏览器不可用时 <see cref="GetCdpAsync"/> 返回 <see langword="null"/>，
/// <see cref="CdpUnavailableReason"/> 给出中文原因；来源应据此回退到缓存会话或给出操作引导，
/// 而不是抛异常。</para>
/// </remarks>
public sealed class AiQuotaFetchContext
{
    private readonly Lock _gate = new();
    private readonly Func<CancellationToken, Task<IChromiumCdpClient?>>? _cdpFactory;
    private readonly Func<DateTimeOffset> _clock;

    private Task<IChromiumCdpClient?>? _cdpTask;
    private string _cdpUnavailableReason;

    /// <summary>构造采集上下文。</summary>
    /// <param name="settings">AI 额度配置。</param>
    /// <param name="cdp">已连接的 CDP 客户端；浏览器不可用时为 <see langword="null"/>。</param>
    /// <param name="cdpUnavailableReason">浏览器不可用的中文原因；可用时为空串。</param>
    /// <param name="clock">取当前时间的委托，便于测试。</param>
    /// <param name="cdpFactory">
    /// 惰性连接工厂：来源调用 <see cref="GetCdpAsync"/> 时才执行，同一实例内只执行一次。
    /// 传 <see langword="null"/> 时只能使用构造时传入的现成连接。
    /// </param>
    public AiQuotaFetchContext(
        AiQuotaSettings settings,
        IChromiumCdpClient? cdp,
        string cdpUnavailableReason,
        Func<DateTimeOffset>? clock = null,
        Func<CancellationToken, Task<IChromiumCdpClient?>>? cdpFactory = null)
    {
        ArgumentNullException.ThrowIfNull(settings);

        Settings = settings;
        Cdp = cdp;
        _cdpUnavailableReason = cdpUnavailableReason ?? string.Empty;
        _cdpFactory = cdpFactory;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    /// <summary>AI 额度配置，读取时实时取值。</summary>
    public AiQuotaSettings Settings { get; }

    /// <summary>已连接的 CDP 客户端；尚未按需连接或连接失败时为 <see langword="null"/>。</summary>
    public IChromiumCdpClient? Cdp { get; private set; }

    /// <summary>浏览器不可用的中文原因；连接可用时为空串。</summary>
    public string CdpUnavailableReason
    {
        get
        {
            lock (_gate)
            {
                return _cdpUnavailableReason;
            }
        }
    }

    /// <summary>当前时刻。</summary>
    public DateTimeOffset Now => _clock();

    /// <summary>
    /// 按需取得浏览器连接：优先返回构造时传入的客户端，否则执行一次惰性连接工厂。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>已连接的客户端；用户未开启浏览器采集、端口不可用或连接失败时为 <see langword="null"/>。</returns>
    public async Task<IChromiumCdpClient?> GetCdpAsync(CancellationToken cancellationToken)
    {
        if (Cdp is not null)
        {
            return Cdp;
        }

        if (_cdpFactory is null)
        {
            return null;
        }

        Task<IChromiumCdpClient?> task;
        lock (_gate)
        {
            _cdpTask ??= _cdpFactory(cancellationToken);
            task = _cdpTask;
        }

        IChromiumCdpClient? connected = await task.WaitAsync(cancellationToken).ConfigureAwait(false);
        if (connected is not null)
        {
            Cdp = connected;
        }

        return connected;
    }

    /// <summary>记录一次连接失败的中文原因，供来源生成操作引导。</summary>
    /// <param name="reason">失败原因。</param>
    internal void ReportCdpUnavailable(string reason)
    {
        lock (_gate)
        {
            _cdpUnavailableReason = reason ?? string.Empty;
        }
    }
}
