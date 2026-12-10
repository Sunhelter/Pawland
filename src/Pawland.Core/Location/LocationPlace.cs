using System.Globalization;
using System.Text.Json.Serialization;

namespace Pawland.Core.Location;

/// <summary>
/// 当前城市确定来源
/// </summary>
public enum PlaceOrigin
{
    None,
    Auto,
    Manual,
}

/// <summary>
/// 自动定位探测状态
/// </summary>
public enum LocationProbeState
{
    Idle,
    Locating,
    Resolved,
    Failed,
}

/// <summary>
/// 自动定位状态展示文案
/// </summary>
public static class LocationProbeText
{
    public const string IdleLabel = "等待定位";
    public const string LocatingLabel = "正在定位…";
    public const string FailedLabel = "自动定位失败，请手动选择地区";

    public static string Describe(LocationProbeState state, LocationPlace? place)
    {
        if (state == LocationProbeState.Resolved && !string.IsNullOrWhiteSpace(place?.FullName))
        {
            return place.FullName;
        }

        return state switch
        {
            LocationProbeState.Locating => LocatingLabel,
            LocationProbeState.Failed => FailedLabel,
            _ => IdleLabel,
        };
    }
}

/// <summary>
/// 统一地理位置模型
/// </summary>
public sealed class LocationPlace
{
    public const string MainlandTimeZone = "Asia/Shanghai";
    public const string CoordinateKeyPrefix = "coord:";
    public const int RegionCodeLength = 6;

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

    public string LocationKey { get; }
    public bool IsMainlandChina { get; }
    public string RegionCode { get; }
    public string FullName { get; }
    public string ShortName { get; }
    public double Latitude { get; }
    public double Longitude { get; }
    public string TimeZone { get; }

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
                return false;
            }

            // 位置键须可由区划代码或坐标重建，避免缓存索引不一致。
            string expectedKey = RegionCode.Length > 0
                ? RegionCode
                : CreateCoordinateKey(Longitude, Latitude);

            return string.Equals(LocationKey, expectedKey, StringComparison.Ordinal);
        }
    }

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

    public static LocationPlace? TryCreateForOtherRegion(
        string? fullName,
        string? shortName,
        double latitude,
        double longitude,
        string? timeZone)
    {
        string key = CreateCoordinateKey(longitude, latitude);
        return Validate(new LocationPlace(key, false, null, fullName, shortName, latitude, longitude, timeZone));
    }

    /// <summary>
    /// 创建未匹配区划的中国大陆位置
    /// </summary>
    public static LocationPlace? TryCreateForUnresolvedMainland(
        string? fullName,
        string? shortName,
        double latitude,
        double longitude)
    {
        string key = CreateCoordinateKey(longitude, latitude);
        return Validate(new LocationPlace(key, true, null, fullName, shortName, latitude, longitude, MainlandTimeZone));
    }

    public static string CreateCoordinateKey(double longitude, double latitude)
        => string.Create(
            CultureInfo.InvariantCulture,
            $"{CoordinateKeyPrefix}{longitude:F2},{latitude:F2}");

    public static bool IsValidCoordinate(double latitude, double longitude)
        => double.IsFinite(latitude)
            && double.IsFinite(longitude)
            && latitude is >= -90.0 and <= 90.0
            && longitude is >= -180.0 and <= 180.0;

    public static bool IsValidRegionCode(string? code)
        => code is not null
            && code.Length == RegionCodeLength
            && !code.AsSpan().ContainsAnyExceptInRange('0', '9');

    private static LocationPlace? Validate(LocationPlace place) => place.IsValid ? place : null;

    private static string Clean(string? value) => value?.Trim() ?? string.Empty;
}

/// <summary>
/// 地点层级名拼接工具
/// </summary>
internal static class LocationNames
{
    internal static List<string> Distinct(params string[] values)
    {
        List<string> parts = [];
        foreach (string value in values)
        {
            string text = value.Trim();
            if (text.Length == 0 || (parts.Count > 0 && string.Equals(parts[^1], text, StringComparison.Ordinal)))
            {
                continue;
            }

            parts.Add(text);
        }

        return parts;
    }

    internal static string Join(params string[] values) => string.Join(' ', Distinct(values));

    internal static string FirstNotEmpty(params string[] values)
    {
        foreach (string value in values)
        {
            string trimmed = value.Trim();
            if (trimmed.Length > 0)
            {
                return trimmed;
            }
        }

        return string.Empty;
    }
}
