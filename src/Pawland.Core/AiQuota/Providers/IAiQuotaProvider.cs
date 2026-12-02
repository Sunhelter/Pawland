using Pawland.Core.Capsules;

namespace Pawland.Core.AiQuota.Providers;

/// <summary>
/// 单个 Web AI 额度来源的采集契约（ADR-0007）。
/// </summary>
/// <remarks>
/// <para>实现必须返回快照而不是抛异常：失败时给出 <see cref="AiQuotaSnapshot.Succeeded"/> 为
/// <see langword="false"/> 且带中文 <see cref="AiQuotaSnapshot.ErrorMessage"/> 的快照，
/// 让上层能隔离单源故障、回退旧缓存。</para>
/// <para>采集一律只读：只读页面文本、只读同源接口、只读 Cookie，不写入站点数据。</para>
/// </remarks>
public interface IAiQuotaProvider
{
    /// <summary>来源标识，与配置开关一一对应。</summary>
    AiQuotaProviderKind Kind { get; }

    /// <summary>界面上展示的来源名称。</summary>
    string DisplayName { get; }

    /// <summary>
    /// 该来源是否需要浏览器的远程调试连接；只走 HTTP 接口的来源可覆写为 <see langword="false"/>，
    /// 让调度层在全部启用源都不需要浏览器时跳过连接。
    /// </summary>
    bool RequiresBrowser => true;

    /// <summary>
    /// 是否离开浏览器就完全拿不到数据（只有页面 DOM / 面板文本，没有可缓存的会话或接口）。
    /// </summary>
    /// <remarks>
    /// 用户关闭浏览器采集时，调度层会跳过这类来源，只保留有 HTTP 会话或 API Key 的来源刷新，
    /// 避免每轮都产出「无法采集」的失败快照；它们上次成功的缓存仍会作为过期数据展示。
    /// </remarks>
    bool BrowserOnly => false;

    /// <summary>采集一次额度。</summary>
    /// <param name="context">采集上下文。</param>
    /// <param name="cancellationToken">取消令牌；取消时应向外抛出，其余异常都应转换成失败快照。</param>
    /// <returns>本次采集到的快照。</returns>
    Task<AiQuotaSnapshot> FetchAsync(AiQuotaFetchContext context, CancellationToken cancellationToken);

    /// <summary>建立并保存会话（可选）。</summary>
    /// <param name="context">采集上下文。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>连接结果；默认实现等同于采集一次，采集成功即视为会话已保存。</returns>
    Task<AiQuotaSnapshot> ConnectAsync(AiQuotaFetchContext context, CancellationToken cancellationToken)
        => FetchAsync(context, cancellationToken);

    /// <summary>清除已保存的会话（可选）。不支持会话的来源无需实现。</summary>
    void Disconnect()
    {
    }
}
