namespace Pawland.Core.AiQuota.Cdp;

/// <summary>
/// 轻量只读 CDP 客户端（ADR-0007）。只暴露采集额度必需的四类操作，
/// 不提供导航、注入、截图或任意 <c>Runtime.evaluate</c> 之外的写操作入口。
/// </summary>
/// <remarks>
/// <para>约定：所有方法都不会启动或关闭浏览器进程，也不会切换标签页、修改页面状态。</para>
/// <para>实现允许在连接断开后抛 <see cref="CdpProtocolException"/>，调用方应按单源失败处理。</para>
/// </remarks>
public interface IChromiumCdpClient : IAsyncDisposable
{
    /// <summary>建立到浏览器调试端点的 WebSocket 连接并启动帧接收循环。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>连接完成的任务。</returns>
    Task ConnectAsync(CancellationToken cancellationToken = default);

    /// <summary>列出浏览器当前的所有调试目标。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>目标列表；浏览器没有目标时为空集合。</returns>
    Task<IReadOnlyList<ChromiumTargetInfo>> GetTargetsAsync(CancellationToken cancellationToken = default);

    /// <summary>附加到一个目标，采用扁平会话（<c>flatten: true</c>）。</summary>
    /// <param name="targetId">目标标识，取自 <see cref="ChromiumTargetInfo.TargetId"/>。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>已附加的会话。</returns>
    Task<IChromiumCdpSession> AttachToTargetAsync(string targetId, CancellationToken cancellationToken = default);

    /// <summary>断开一个会话，不关闭标签页。</summary>
    /// <param name="session">待断开的会话。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>断开完成的任务。</returns>
    Task DetachFromTargetAsync(IChromiumCdpSession session, CancellationToken cancellationToken = default);

    /// <summary>读取指定地址范围内的 Cookie（<c>Network.getCookies</c>）。</summary>
    /// <param name="session">已附加的会话。</param>
    /// <param name="urls">限定地址；传 <see langword="null"/> 或空集合时读取该会话的全部 Cookie。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>Cookie 列表；没有可读 Cookie 时为空集合。</returns>
    Task<IReadOnlyList<ChromiumCookie>> GetCookiesAsync(
        IChromiumCdpSession session,
        IReadOnlyList<string>? urls = null,
        CancellationToken cancellationToken = default);

    /// <summary>在会话所在页面执行一段只读脚本并按值返回结果（<c>Runtime.evaluate</c>）。</summary>
    /// <param name="session">已附加的会话。</param>
    /// <param name="expression">脚本表达式；调用方必须保证它只读。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>执行结果；页面抛异常时 <see cref="ChromiumEvaluationResult.Succeeded"/> 为 <see langword="false"/>。</returns>
    Task<ChromiumEvaluationResult> EvaluateAsync(
        IChromiumCdpSession session,
        string expression,
        CancellationToken cancellationToken = default);
}
