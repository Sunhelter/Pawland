using Pawland.Core.Settings;

namespace Pawland.Core.Weather;

/// <summary>
/// 单个天气数据源的位置转换契约（ADR-0007）：把第一层的区划条目转换为该数据源所需的
/// 坐标、时区与专用位置参数。实现只做只读查询，失败时返回 <see langword="null"/> 而不抛异常。
/// </summary>
public interface IWeatherLocationResolver
{
    /// <summary>本实现负责的天气数据源。</summary>
    WeatherProviderKind Kind { get; }

    /// <summary>把一个区划条目转换为该数据源可用的位置。</summary>
    /// <param name="region">第一层的区划条目，须为可用条目。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>转换得到的位置；无匹配或查询失败时为 <see langword="null"/>。</returns>
    Task<WeatherLocation?> ResolveAsync(AdministrativeRegion region, CancellationToken cancellationToken = default);
}
