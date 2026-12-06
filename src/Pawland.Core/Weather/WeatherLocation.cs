using Pawland.Core.Settings;

namespace Pawland.Core.Weather;

/// <summary>
/// 一次天气请求的目标位置（ADR-0007）。构造时即校验经纬度，外部解析结果须先经
/// <see cref="TryCreate"/> 或 <see cref="IsValidCoordinate"/> 验证，避免将无效数据传入请求。
/// </summary>
/// <remarks>
/// <see cref="Provider"/> 与 <see cref="ProviderRemark"/> 记录该位置是为哪个数据源转换出来的、
/// 以及该数据源专用的位置参数（和风天气为官方 <c>LocationID</c>），使同一个区划条目可以按数据源分别缓存。
/// </remarks>
public sealed class WeatherLocation
{
    /// <summary>无地名时使用的展示名。</summary>
    public const string DefaultName = "当前位置";

    /// <summary>由数据源按坐标判定时区的取值。</summary>
    public const string AutomaticTimeZone = "auto";

    /// <summary>初始化天气请求的目标位置。</summary>
    /// <param name="name">城市名，可为 <see langword="null"/> 或空串，此时使用 <see cref="DefaultName"/>。</param>
    /// <param name="latitude">纬度，必须为有限数且在 [-90, 90]。</param>
    /// <param name="longitude">经度，必须为有限数且在 [-180, 180]。</param>
    /// <param name="timeZone">时区标识，为空时取 <see cref="AutomaticTimeZone"/>。</param>
    /// <param name="provider">该位置对应的天气数据源，默认 <see cref="WeatherProviderKind.OpenMeteo"/>。</param>
    /// <param name="providerRemark">数据源专用的位置参数，可为 <see langword="null"/> 或空串。</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="latitude"/> 或 <paramref name="longitude"/> 越界。</exception>
    public WeatherLocation(
        string? name,
        double latitude,
        double longitude,
        string? timeZone = null,
        WeatherProviderKind provider = WeatherProviderKind.OpenMeteo,
        string? providerRemark = null)
    {
        if (!IsValidCoordinate(latitude, longitude))
        {
            throw new ArgumentOutOfRangeException(
                nameof(latitude),
                latitude,
                "经纬度必须是有限数，纬度落在 [-90, 90]、经度落在 [-180, 180]。");
        }

        Name = string.IsNullOrWhiteSpace(name) ? DefaultName : name.Trim();
        Latitude = latitude;
        Longitude = longitude;
        TimeZone = string.IsNullOrWhiteSpace(timeZone) ? AutomaticTimeZone : timeZone.Trim();
        Provider = provider;
        ProviderRemark = string.IsNullOrWhiteSpace(providerRemark) ? string.Empty : providerRemark.Trim();
    }

    /// <summary>城市名，用于展示；第一层简短展示名。</summary>
    public string Name { get; }

    /// <summary>纬度（-90 到 90）。</summary>
    public double Latitude { get; }

    /// <summary>经度（-180 到 180）。</summary>
    public double Longitude { get; }

    /// <summary>时区标识，默认 <see cref="AutomaticTimeZone"/>。</summary>
    public string TimeZone { get; }

    /// <summary>该位置对应的天气数据源。</summary>
    public WeatherProviderKind Provider { get; }

    /// <summary>数据源专用的位置参数；和风天气为官方 <c>LocationID</c>，其他数据源为对应元数据。</summary>
    public string ProviderRemark { get; }

    /// <summary>判断经纬度是否可用。</summary>
    /// <returns>两个值都是有限数且分别在各自范围内时为 <see langword="true"/>。</returns>
    public static bool IsValidCoordinate(double latitude, double longitude)
        => double.IsFinite(latitude)
            && double.IsFinite(longitude)
            && latitude is >= -90.0 and <= 90.0
            && longitude is >= -180.0 and <= 180.0;

    /// <summary>尝试构造一个位置，坐标非法时返回 <see langword="null"/> 而不抛异常。</summary>
    /// <param name="name">城市名。</param>
    /// <param name="latitude">纬度。</param>
    /// <param name="longitude">经度。</param>
    /// <param name="timeZone">时区标识。</param>
    /// <param name="provider">该位置对应的天气数据源。</param>
    /// <param name="providerRemark">数据源专用的位置参数。</param>
    /// <returns>可用的位置；坐标非法时为 <see langword="null"/>。</returns>
    public static WeatherLocation? TryCreate(
        string? name,
        double latitude,
        double longitude,
        string? timeZone = null,
        WeatherProviderKind provider = WeatherProviderKind.OpenMeteo,
        string? providerRemark = null)
        => IsValidCoordinate(latitude, longitude)
            ? new WeatherLocation(name, latitude, longitude, timeZone, provider, providerRemark)
            : null;
}
