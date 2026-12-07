using Pawland.Core.Location;
using Pawland.Core.Settings;

namespace Pawland.Core.Weather;

/// <summary>
/// 按统一位置模型转换的天气数据源契约（ADR-0007）：把 <see cref="LocationPlace"/> 转换为该数据源
/// 所需的坐标、时区与专用位置参数。实现只做只读查询，不抛异常。
/// </summary>
/// <remarks>
/// 数据源自身就能直接使用统一位置模型给出的 <c>WGS-84</c> 坐标时（如 Open-Meteo）不需要实现本接口，
/// 由 <see cref="WeatherLocationResolver"/> 直接构造位置，不发起任何网络请求。
/// </remarks>
public interface IPlaceWeatherLocationResolver
{
    /// <summary>本实现负责的天气数据源。</summary>
    WeatherProviderKind Kind { get; }

    /// <summary>把统一位置模型转换为该数据源可用的位置。</summary>
    /// <param name="place">统一位置模型给出的位置，须为可用位置。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>带状态与原因的转换结果。</returns>
    Task<WeatherLocationResolution> ResolveAsync(LocationPlace place, CancellationToken cancellationToken = default);
}
