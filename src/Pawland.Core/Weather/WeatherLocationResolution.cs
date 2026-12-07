namespace Pawland.Core.Weather;

/// <summary>
/// 按统一位置模型转换天气数据源位置的结果（ADR-0007）。区分「命中或转换成功」「无匹配时回退经纬度」
/// 与「鉴权、限流、配额等硬失败」三种情形，使上层能决定是否继续请求天气接口。
/// </summary>
/// <remarks>
/// 硬失败一律携带可直接展示的中文原因；回退经纬度的结果不写入位置转换缓存，
/// 使下一次刷新仍会尝试反查官方位置参数。
/// </remarks>
public sealed class WeatherLocationResolution
{
    private WeatherLocationResolution(WeatherLocation? location, bool isFallback, string? errorMessage)
    {
        Location = location;
        IsFallback = isFallback;
        ErrorMessage = errorMessage;
    }

    /// <summary>转换得到的天气位置；硬失败时为 <see langword="null"/>。</summary>
    public WeatherLocation? Location { get; }

    /// <summary>是否因数据源没有匹配而回退为不带专用位置参数的经纬度。</summary>
    public bool IsFallback { get; }

    /// <summary>硬失败的可展示原因；成功时为 <see langword="null"/>。</summary>
    public string? ErrorMessage { get; }

    /// <summary>是否取得了可用的天气位置。</summary>
    public bool Succeeded => Location is not null;

    /// <summary>构造命中缓存或转换成功的结果。</summary>
    /// <param name="location">转换得到的天气位置。</param>
    /// <returns>不带回退标记的结果。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="location"/> 为 <see langword="null"/>。</exception>
    public static WeatherLocationResolution Resolved(WeatherLocation location)
    {
        ArgumentNullException.ThrowIfNull(location);

        return new WeatherLocationResolution(location, isFallback: false, errorMessage: null);
    }

    /// <summary>构造无匹配时回退经纬度的结果。</summary>
    /// <param name="location">只有坐标、没有数据源专用位置参数的位置。</param>
    /// <returns>带回退标记的结果，调用方不应把它写入缓存。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="location"/> 为 <see langword="null"/>。</exception>
    public static WeatherLocationResolution CoordinateFallback(WeatherLocation location)
    {
        ArgumentNullException.ThrowIfNull(location);

        return new WeatherLocationResolution(location, isFallback: true, errorMessage: null);
    }

    /// <summary>构造硬失败的结果。</summary>
    /// <param name="message">可展示的中文原因。</param>
    /// <returns>不带位置的结果。</returns>
    /// <exception cref="ArgumentException"><paramref name="message"/> 为空白。</exception>
    public static WeatherLocationResolution Failed(string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);

        return new WeatherLocationResolution(location: null, isFallback: false, errorMessage: message);
    }
}
