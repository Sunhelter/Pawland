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
/// <para>只有「添加账号」弹窗的 <c>AiQuotaSessionConnector</c> 会把
/// <see cref="AllowInteractiveBrowserConnect"/> 设为 <see langword="true"/> 并传入已连接的客户端；
/// 额度刷新创建的上下文一律不能连浏览器，<see cref="GetCdpAsync"/> 直接返回
/// <see langword="null"/>，因此定时与手动刷新都不可能弹远程调试授权（ADR-0007）。</para>
/// </remarks>
public sealed class AiQuotaFetchContext
{
    /// <summary>不允许连接浏览器时给出的通用原因，来源会把它拼进引导文案。</summary>
    public const string BackgroundNoBrowserReason =
        "后台静默刷新不会连接浏览器，只使用已保存的会话。";

    private readonly Lock _gate = new();
    private readonly Func<CancellationToken, Task<IChromiumCdpClient?>>? _cdpFactory;
    private readonly Func<DateTimeOffset> _clock;

    private Task<IChromiumCdpClient?>? _cdpTask;
    private string _cdpUnavailableReason;

    /// <param name="settings">AI 额度配置。</param>
    /// <param name="cdp">已连接的 CDP 客户端；浏览器不可用时为 <see langword="null"/>。</param>
    /// <param name="cdpUnavailableReason">浏览器不可用的中文原因；可用时为空串。</param>
    /// <param name="clock">取当前时间的委托，便于测试。</param>
    /// <param name="cdpFactory">
    /// 惰性连接工厂：来源调用 <see cref="GetCdpAsync"/> 时才执行，同一实例内只执行一次。
    /// 传 <see langword="null"/> 时只能使用构造时传入的现成连接。
    /// </param>
    /// <param name="allowInteractiveBrowserConnect">
    /// 是否允许本次采集使用浏览器连接。只有「添加账号」的连接器传 <see langword="true"/>，
    /// 额度刷新一律传 <see langword="false"/>。
    /// </param>
    public AiQuotaFetchContext(
        AiQuotaSettings settings,
        IChromiumCdpClient? cdp,
        string cdpUnavailableReason,
        Func<DateTimeOffset>? clock = null,
        Func<CancellationToken, Task<IChromiumCdpClient?>>? cdpFactory = null,
        bool allowInteractiveBrowserConnect = true)
    {
        ArgumentNullException.ThrowIfNull(settings);

        Settings = settings;
        Cdp = cdp;
        _cdpUnavailableReason = cdpUnavailableReason ?? string.Empty;
        _cdpFactory = cdpFactory;
        _clock = clock ?? (() => DateTimeOffset.Now);
        AllowInteractiveBrowserConnect = allowInteractiveBrowserConnect;
    }

    /// <summary>
    /// 本次采集是否允许建立 CDP 连接。为 <see langword="false"/> 时
    /// <see cref="GetCdpAsync"/> 恒返回 <see langword="null"/>，来源只能使用已保存会话的纯 HTTP 路径。
    /// </summary>
    public bool AllowInteractiveBrowserConnect { get; }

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

    public DateTimeOffset Now => _clock();

    /// <summary>
    /// 按需取得浏览器连接：优先返回构造时传入的客户端，否则执行一次惰性连接工厂。
    /// </summary>
    /// <returns>
    /// 已连接的客户端；本次不允许交互式连接、端口不可用或连接失败时为 <see langword="null"/>。
    /// </returns>
    public async Task<IChromiumCdpClient?> GetCdpAsync(CancellationToken cancellationToken)
    {
        if (!AllowInteractiveBrowserConnect)
        {
            // 调用方若已说明原因（例如「连接浏览器请在添加账号里操作」），不要用通用文案盖掉。
            if (string.IsNullOrEmpty(CdpUnavailableReason))
            {
                ReportCdpUnavailable(BackgroundNoBrowserReason);
            }

            return null;
        }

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
    internal void ReportCdpUnavailable(string reason)
    {
        lock (_gate)
        {
            _cdpUnavailableReason = reason ?? string.Empty;
        }
    }
}
