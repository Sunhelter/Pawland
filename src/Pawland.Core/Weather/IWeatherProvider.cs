using Pawland.Core.Settings;

namespace Pawland.Core.Weather;

/// <summary>
/// 天气数据源契约（ADR-0007）。实现必须把网络、解析与限流错误收敛成
/// <see cref="WeatherFetchResult"/>，不向调用方抛未归类的异常。
/// </summary>
public interface IWeatherProvider
{
    /// <summary>本实现对应的数据源。</summary>
    WeatherProviderKind Kind { get; }

    /// <summary>当前是否处于熔断暂停状态，此时自动刷新应跳过而手动刷新会得到明确提示。</summary>
    bool IsPaused { get; }

    /// <summary>熔断结束时刻；未处于熔断状态时为 <see langword="null"/>。</summary>
    DateTimeOffset? PausedUntil { get; }

    /// <summary>拉取指定位置的天气。</summary>
    /// <param name="location">目标位置。</param>
    /// <param name="cancellationToken">取消令牌；调用方主动取消时会向外抛出。</param>
    /// <returns>成功快照或带原因与归类的失败结果，永不为 <see langword="null"/>。</returns>
    Task<WeatherFetchResult> FetchAsync(WeatherLocation location, CancellationToken cancellationToken = default);
}
