namespace Pawland.Core.Weather;

/// <summary>
/// 一次天气请求的目标位置。构造时即校验经纬度，外部解析结果必须先过
/// <see cref="TryCreate"/> 或 <see cref="IsValidCoordinate"/>，不把脏数据带进请求。
/// </summary>
public sealed class WeatherLocation
{
    /// <summary>没有地名时使用的展示名。</summary>
    public const string DefaultName = "当前位置";

    /// <summary>交给数据源按坐标判定时区的取值。</summary>
    public const string AutomaticTimeZone = "auto";

    /// <param name="name">城市名，可为 <see langword="null"/> 或空串，此时用 <see cref="DefaultName"/>。</param>
    /// <param name="latitude">纬度，必须为有限数且在 [-90, 90]。</param>
    /// <param name="longitude">经度，必须为有限数且在 [-180, 180]。</param>
    /// <param name="timeZone">时区标识，为空时取 <see cref="AutomaticTimeZone"/>。</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="latitude"/> 或 <paramref name="longitude"/> 越界。</exception>
    public WeatherLocation(string? name, double latitude, double longitude, string? timeZone = null)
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
    }

    /// <summary>城市名，用于展示。</summary>
    public string Name { get; }

    /// <summary>纬度。</summary>
    public double Latitude { get; }

    /// <summary>经度。</summary>
    public double Longitude { get; }

    /// <summary>时区标识，默认 <see cref="AutomaticTimeZone"/>。</summary>
    public string TimeZone { get; }

    /// <summary>判断经纬度是否可用。</summary>
    /// <param name="latitude">纬度。</param>
    /// <param name="longitude">经度。</param>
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
    /// <returns>可用的位置；坐标非法时为 <see langword="null"/>。</returns>
    public static WeatherLocation? TryCreate(string? name, double latitude, double longitude, string? timeZone = null)
        => IsValidCoordinate(latitude, longitude) ? new WeatherLocation(name, latitude, longitude, timeZone) : null;
}
