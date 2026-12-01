namespace Pawland.Core.Weather;

/// <summary>
/// 地理编码与自动定位契约（ADR-0007）。搜索失败返回空集合、定位失败返回
/// <see langword="null"/>，由调用方提示用户手动选择城市。
/// </summary>
public interface IGeocodingService
{
    /// <summary>按名称搜索城市。</summary>
    /// <param name="query">城市名，允许中文或拉丁字母。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>最多若干个候选位置；没有结果或请求失败时返回空集合。</returns>
    Task<IReadOnlyList<WeatherLocation>> SearchAsync(string query, CancellationToken cancellationToken = default);

    /// <summary>按当前出口 IP 粗略定位。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>定位到的位置；失败或数据不可用时返回 <see langword="null"/>。</returns>
    Task<WeatherLocation?> LocateAsync(CancellationToken cancellationToken = default);
}
