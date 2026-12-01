namespace Pawland.Core.Settings;

/// <summary>
/// 天气胶囊的配置（ADR-0007）。只保存数据源、定位与刷新这类非敏感元信息，
/// 和风天气的 API Key 走 <see cref="Pawland.Core.Security.ISecretStore"/>。
/// </summary>
/// <remarks>
/// 手动模式下经纬度必须同时有效，否则 <see cref="Normalize"/> 会把定位方式退回
/// <see cref="WeatherLocationMode.Auto"/>，避免出现「选了手动城市但没有坐标」的死角。
/// </remarks>
public sealed class WeatherSettings
{
    /// <summary>刷新间隔下限（分钟）。低于它只会白白消耗和风天气的月度配额。</summary>
    public const int MinRefreshIntervalMinutes = 5;

    /// <summary>刷新间隔上限（分钟）。</summary>
    public const int MaxRefreshIntervalMinutes = 180;

    /// <summary>默认刷新间隔（分钟）。</summary>
    public const int DefaultRefreshIntervalMinutes = 30;

    /// <summary>交给数据源按坐标自动判定时区时使用的取值。</summary>
    public const string AutomaticTimeZone = "auto";

    /// <summary>天气数据源，默认 Open-Meteo（免 Key）。</summary>
    public WeatherProviderKind Provider { get; set; } = WeatherProviderKind.OpenMeteo;

    /// <summary>定位方式，默认自动定位。</summary>
    public WeatherLocationMode LocationMode { get; set; } = WeatherLocationMode.Auto;

    /// <summary>手动指定的城市名称；自动定位时只用于展示。</summary>
    public string CityName { get; set; } = string.Empty;

    /// <summary>手动指定的纬度（-90 到 90）；没有手动坐标时为 <see langword="null"/>。</summary>
    public double? Latitude { get; set; }

    /// <summary>手动指定的经度（-180 到 180）；没有手动坐标时为 <see langword="null"/>。</summary>
    public double? Longitude { get; set; }

    /// <summary>城市时区，默认 <see cref="AutomaticTimeZone"/> 交给数据源按坐标判定。</summary>
    public string TimeZone { get; set; } = AutomaticTimeZone;

    /// <summary>和风天气官方分配的专属 Host（形如 <c>abcd.qweatherapi.com</c>），不含协议与路径。</summary>
    public string QWeatherHost { get; set; } = string.Empty;

    /// <summary>刷新间隔（分钟），落在 [<see cref="MinRefreshIntervalMinutes"/>, <see cref="MaxRefreshIntervalMinutes"/>]。</summary>
    public int RefreshIntervalMinutes { get; set; } = DefaultRefreshIntervalMinutes;

    /// <summary>
    /// 修正反序列化后的非法取值：未定义的枚举退回默认值，越界或非有限的坐标置空，
    /// 刷新间隔裁剪到合法区间，手动模式缺坐标时退回自动定位。
    /// </summary>
    internal void Normalize()
    {
        if (!Enum.IsDefined(Provider))
        {
            Provider = WeatherProviderKind.OpenMeteo;
        }

        if (!Enum.IsDefined(LocationMode))
        {
            LocationMode = WeatherLocationMode.Auto;
        }

        CityName = string.IsNullOrWhiteSpace(CityName) ? string.Empty : CityName.Trim();
        TimeZone = string.IsNullOrWhiteSpace(TimeZone) ? AutomaticTimeZone : TimeZone.Trim();
        QWeatherHost = string.IsNullOrWhiteSpace(QWeatherHost) ? string.Empty : QWeatherHost.Trim();
        RefreshIntervalMinutes = Math.Clamp(
            RefreshIntervalMinutes,
            MinRefreshIntervalMinutes,
            MaxRefreshIntervalMinutes);

        if (!IsValidLatitude(Latitude) || !IsValidLongitude(Longitude))
        {
            Latitude = null;
            Longitude = null;
        }

        if (LocationMode == WeatherLocationMode.Manual && (Latitude is null || Longitude is null))
        {
            LocationMode = WeatherLocationMode.Auto;
        }
    }

    /// <summary>纬度为有限数且落在 [-90, 90]。</summary>
    /// <param name="value">待校验的纬度。</param>
    private static bool IsValidLatitude(double? value)
        => value is double latitude && double.IsFinite(latitude) && latitude is >= -90.0 and <= 90.0;

    /// <summary>经度为有限数且落在 [-180, 180]。</summary>
    /// <param name="value">待校验的经度。</param>
    private static bool IsValidLongitude(double? value)
        => value is double longitude && double.IsFinite(longitude) && longitude is >= -180.0 and <= 180.0;
}
