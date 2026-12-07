using System.Globalization;
using System.Text.Json.Serialization;

namespace Pawland.Core.Location;

/// <summary>
/// 一处已解析的地理位置（ADR-0007）：中国大陆条目与「其他地区」条目共用同一套字段，
/// 是手动搜索、自动定位与天气位置转换的唯一位置口径。
/// </summary>
/// <remarks>
/// <para><see cref="LocationKey"/> 是跨模块识别位置的稳定键：中国大陆为六位区划代码，
/// 其他地区为规范化坐标键 <c>coord:{lon:F2},{lat:F2}</c>。出口 IP 已确认属于中国大陆、
/// 但未能匹配到内置区划代码时，<see cref="RegionCode"/> 为空、位置键退化为坐标键。</para>
/// <para>坐标为 <c>WGS-84</c>，与 Open-Meteo、和风天气等数据源的入参口径一致；
/// 构造本身不做校验，使用 <see cref="TryCreateForMainland"/>、
/// <see cref="TryCreateForOtherRegion"/> 或检查 <see cref="IsValid"/>。</para>
/// </remarks>
public sealed class LocationPlace
{
    /// <summary>中国大陆条目的固定时区标识。</summary>
    public const string MainlandTimeZone = "Asia/Shanghai";

    /// <summary>坐标键前缀。</summary>
    public const string CoordinateKeyPrefix = "coord:";

    /// <summary>标准行政区划代码的位数。</summary>
    public const int RegionCodeLength = 6;

    /// <summary>构造一个位置，各字段的空白在构造时清洗。</summary>
    /// <param name="locationKey">位置键，中国大陆为六位区划代码，其他地区为坐标键。</param>
    /// <param name="isMainlandChina">是否属于中国大陆。</param>
    /// <param name="regionCode">六位行政区划代码；其他地区与未匹配到区划代码时为 null。</param>
    /// <param name="fullName">完整展示名，如「浙江省 杭州市 西湖区」「日本 东京都 东京」。</param>
    /// <param name="shortName">简短展示名，取最末一级，如「西湖区」「东京」。</param>
    /// <param name="latitude">纬度（<c>WGS-84</c>）。</param>
    /// <param name="longitude">经度（<c>WGS-84</c>）。</param>
    /// <param name="timeZone">IANA 时区标识。</param>
    [JsonConstructor]
    public LocationPlace(
        string? locationKey,
        bool isMainlandChina,
        string? regionCode,
        string? fullName,
        string? shortName,
        double latitude,
        double longitude,
        string? timeZone)
    {
        LocationKey = Clean(locationKey);
        IsMainlandChina = isMainlandChina;
        RegionCode = Clean(regionCode);
        FullName = Clean(fullName);
        ShortName = Clean(shortName);
        Latitude = latitude;
        Longitude = longitude;
        TimeZone = Clean(timeZone);
    }

    /// <summary>位置键：中国大陆为六位区划代码，其他地区为坐标键。</summary>
    public string LocationKey { get; }

    /// <summary>是否属于中国大陆。</summary>
    public bool IsMainlandChina { get; }

    /// <summary>六位行政区划代码；其他地区与未匹配到区划代码时为空串。</summary>
    public string RegionCode { get; }

    /// <summary>完整展示名，如「浙江省 杭州市 西湖区」。</summary>
    public string FullName { get; }

    /// <summary>简短展示名，灵动岛与悬停提示使用。</summary>
    public string ShortName { get; }

    /// <summary>纬度（<c>WGS-84</c>）。</summary>
    public double Latitude { get; }

    /// <summary>经度（<c>WGS-84</c>）。</summary>
    public double Longitude { get; }

    /// <summary>IANA 时区标识，如 <c>Asia/Shanghai</c>、<c>Europe/Berlin</c>。</summary>
    public string TimeZone { get; }

    /// <summary>字段是否自洽：展示名非空、坐标与时区可用，且位置键与区划代码、坐标一致。</summary>
    [JsonIgnore]
    public bool IsValid
    {
        get
        {
            if (FullName.Length == 0
                || ShortName.Length == 0
                || TimeZone.Length == 0
                || !IsValidCoordinate(Latitude, Longitude)
                || LocationKey.Length == 0)
            {
                return false;
            }

            if (RegionCode.Length > 0 && (!IsMainlandChina || !IsValidRegionCode(RegionCode)))
            {
                // 区划代码只属于中国大陆条目；其他地区出现代码说明字段自相矛盾。
                return false;
            }

            // 位置键必须能从区划代码或坐标重建，避免缓存写入不一致的键导致后续匹配失效。
            string expectedKey = RegionCode.Length > 0
                ? RegionCode
                : CreateCoordinateKey(Longitude, Latitude);

            return string.Equals(LocationKey, expectedKey, StringComparison.Ordinal);
        }
    }

    /// <summary>按内置大陆条目构造位置，时区固定为 <see cref="MainlandTimeZone"/>。</summary>
    /// <param name="regionCode">六位行政区划代码。</param>
    /// <param name="fullName">完整展示名。</param>
    /// <param name="shortName">简短展示名。</param>
    /// <param name="latitude">纬度（<c>WGS-84</c>）。</param>
    /// <param name="longitude">经度（<c>WGS-84</c>）。</param>
    /// <returns>可用的位置；代码、展示名或坐标不合法时为 <see langword="null"/>。</returns>
    public static LocationPlace? TryCreateForMainland(
        string? regionCode,
        string? fullName,
        string? shortName,
        double latitude,
        double longitude)
    {
        string code = Clean(regionCode);
        if (!IsValidRegionCode(code))
        {
            return null;
        }

        return Validate(new LocationPlace(code, true, code, fullName, shortName, latitude, longitude, MainlandTimeZone));
    }

    /// <summary>按坐标键构造「其他地区」位置。</summary>
    /// <param name="fullName">完整展示名。</param>
    /// <param name="shortName">简短展示名。</param>
    /// <param name="latitude">纬度（<c>WGS-84</c>）。</param>
    /// <param name="longitude">经度（<c>WGS-84</c>）。</param>
    /// <param name="timeZone">IANA 时区标识。</param>
    /// <returns>可用的位置；展示名、坐标或时区不合法时为 <see langword="null"/>。</returns>
    public static LocationPlace? TryCreateForOtherRegion(
        string? fullName,
        string? shortName,
        double latitude,
        double longitude,
        string? timeZone)
    {
        string key = CreateCoordinateKey(longitude, latitude);
        var place = new LocationPlace(key, false, null, fullName, shortName, latitude, longitude, timeZone);

        return Validate(place);
    }

    /// <summary>按坐标键构造已确认属于中国大陆、但未匹配到区划代码的位置。</summary>
    /// <param name="fullName">完整展示名。</param>
    /// <param name="shortName">简短展示名。</param>
    /// <param name="latitude">纬度（<c>WGS-84</c>）。</param>
    /// <param name="longitude">经度（<c>WGS-84</c>）。</param>
    /// <returns>可用的位置；展示名或坐标不合法时为 <see langword="null"/>。</returns>
    /// <remarks>时区固定为 <see cref="MainlandTimeZone"/>，位置键退化为坐标键。</remarks>
    public static LocationPlace? TryCreateForUnresolvedMainland(
        string? fullName,
        string? shortName,
        double latitude,
        double longitude)
    {
        string key = CreateCoordinateKey(longitude, latitude);
        var place = new LocationPlace(key, true, null, fullName, shortName, latitude, longitude, MainlandTimeZone);

        return Validate(place);
    }

    /// <summary>生成规范化坐标键，与 <see cref="LocationKey"/> 使用同一格式。</summary>
    /// <param name="longitude">经度。</param>
    /// <param name="latitude">纬度。</param>
    /// <returns>形如 <c>coord:120.13,30.26</c> 的键。</returns>
    public static string CreateCoordinateKey(double longitude, double latitude)
        => string.Create(
            CultureInfo.InvariantCulture,
            $"{CoordinateKeyPrefix}{longitude:F2},{latitude:F2}");

    /// <summary>判断经纬度是否可用。</summary>
    /// <param name="latitude">纬度。</param>
    /// <param name="longitude">经度。</param>
    /// <returns>两个值都是有限数且分别在各自范围内时为 <see langword="true"/>。</returns>
    public static bool IsValidCoordinate(double latitude, double longitude)
        => double.IsFinite(latitude)
            && double.IsFinite(longitude)
            && latitude is >= -90.0 and <= 90.0
            && longitude is >= -180.0 and <= 180.0;

    /// <summary>判断行政区划代码是否可用。</summary>
    /// <param name="code">待校验的代码，可为 <see langword="null"/>。</param>
    /// <returns>长度为 <see cref="RegionCodeLength"/> 且全部为阿拉伯数字时为 <see langword="true"/>。</returns>
    public static bool IsValidRegionCode(string? code)
    {
        if (code is null || code.Length != RegionCodeLength)
        {
            return false;
        }

        foreach (char ch in code)
        {
            if (!char.IsAsciiDigit(ch))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>校验并返回位置本身。</summary>
    /// <param name="place">待校验的位置。</param>
    /// <returns>字段自洽时为 <paramref name="place"/>，否则为 <see langword="null"/>。</returns>
    private static LocationPlace? Validate(LocationPlace place) => place.IsValid ? place : null;

    /// <summary>清洗文本：<see langword="null"/> 视为空串并去除首尾空白。</summary>
    /// <param name="value">原始文本。</param>
    /// <returns>清洗后的文本。</returns>
    private static string Clean(string? value) => string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim();
}
