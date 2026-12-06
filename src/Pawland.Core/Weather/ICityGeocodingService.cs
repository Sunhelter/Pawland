namespace Pawland.Core.Weather;

/// <summary>
/// 城市名称到坐标的检索契约（ADR-0007）。实现只做只读查询，失败时返回空集合或
/// <see langword="null"/>，由 <see cref="IpCityGeocodingService"/> 决定是否回退到备用搜索器。
/// </summary>
public interface ICityGeocodingService
{
    /// <summary>按名称搜索城市，供用户手动选择城市使用。</summary>
    /// <param name="query">城市名，允许中文或拉丁字母。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>候选位置列表；无结果或请求失败时返回空集合。</returns>
    Task<IReadOnlyList<WeatherLocation>> SearchAsync(string query, CancellationToken cancellationToken = default);

    /// <summary>把「城市名 + 上级行政区」解析成单个坐标，供自动定位使用。</summary>
    /// <param name="city">IP 归属地给出的城市名，如「杭州」。</param>
    /// <param name="region">上级行政区名，如「浙江」；未知时可为空或 <see langword="null"/>。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>解析出的位置；无匹配或请求失败时为 <see langword="null"/>。</returns>
    Task<WeatherLocation?> ResolveCityAsync(
        string city,
        string? region,
        CancellationToken cancellationToken = default);
}
