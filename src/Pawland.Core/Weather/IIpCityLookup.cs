namespace Pawland.Core.Weather;

/// <summary>
/// 按出口 IP 查询归属城市的只读契约（ADR-0007）。
/// </summary>
/// <remarks>
/// 本接口只获取 IP 与归属城市，不解析经纬度：归属城市到坐标的转换由
/// <see cref="Pawland.Core.Location.IAutoLocationService"/> 的探测路径完成，
/// 因此本接口不会发起地理编码或天气请求。
/// </remarks>
public interface IIpCityLookup
{
    /// <summary>查询出口 IP 与所在城市。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>查询结果；网络失败或内容不合法时为 <see langword="null"/>。</returns>
    Task<IpCityResult?> LookupAsync(CancellationToken cancellationToken = default);
}

/// <summary>出口 IP 的归属地查询结果。</summary>
/// <param name="Ip">出口 IP 地址；接口未返回时为空串。</param>
/// <param name="City">城市名，如「杭州」。</param>
/// <param name="Region">省级行政区，如「浙江」；接口未返回时为空串。</param>
public sealed record IpCityResult(string Ip, string City, string Region);
