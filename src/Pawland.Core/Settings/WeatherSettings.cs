using System.Text.Json.Serialization;
using Pawland.Core.Location;

namespace Pawland.Core.Settings;

/// <summary>
/// 天气胶囊配置
/// </summary>
public sealed class WeatherSettings
{
    public static IReadOnlyList<int> RefreshIntervalOptions { get; } = [10, 15, 30, 60];

    public const int MinRefreshIntervalMinutes = 10;
    public const int MaxRefreshIntervalMinutes = 60;
    public const int DefaultRefreshIntervalMinutes = 15;

    public bool Enabled { get; set; } = true;
    public WeatherProviderKind Provider { get; set; } = WeatherProviderKind.OpenMeteo;
    public WeatherLocationMode LocationMode { get; set; } = WeatherLocationMode.Auto;
    public string LocationKey { get; set; } = string.Empty;

    public bool IsMainlandChina { get; set; }
    public string FullName { get; set; } = string.Empty;
    public string ShortName { get; set; } = string.Empty;
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public string TimeZone { get; set; } = string.Empty;

    public string QWeatherHost { get; set; } = string.Empty;

    public int RefreshIntervalMinutes { get; set; } = DefaultRefreshIntervalMinutes;

    [JsonIgnore]
    public bool HasPlace => ToPlace() is not null;

    public PlaceOrigin PlaceOrigin { get; set; } = PlaceOrigin.None;
    public DateTimeOffset? PlaceResolvedAt { get; set; }

    public LocationPlace? ToPlace()
    {
        // 位置键可能来自人工编辑的配置文件，判空与校验均基于清洗后的文本。
        string key = Clean(LocationKey);
        if (key.Length == 0)
        {
            return null;
        }

        string? regionCode = IsMainlandChina && LocationPlace.IsValidRegionCode(key)
            ? key
            : null;

        var place = new LocationPlace(
            key,
            IsMainlandChina,
            regionCode,
            FullName,
            ShortName,
            Latitude,
            Longitude,
            TimeZone);

        return place.IsValid ? place : null;
    }

    public void ApplyPlace(LocationPlace place, PlaceOrigin origin, DateTimeOffset? resolvedAt)
    {
        ArgumentNullException.ThrowIfNull(place);

        LocationKey = place.LocationKey;
        IsMainlandChina = place.IsMainlandChina;
        FullName = place.FullName;
        ShortName = place.ShortName;
        Latitude = place.Latitude;
        Longitude = place.Longitude;
        TimeZone = place.TimeZone;
        PlaceOrigin = origin;
        PlaceResolvedAt = resolvedAt;
    }

    /// <summary>
    /// 收敛刷新间隔至合法档位
    /// </summary>
    public static int SnapRefreshIntervalMinutes(int minutes)
    {
        int best = RefreshIntervalOptions[0];
        long nearest = long.MaxValue;

        foreach (int option in RefreshIntervalOptions)
        {
            long distance = Math.Abs((long)minutes - option);
            if (distance < nearest)
            {
                nearest = distance;
                best = option;
            }
        }

        return best;
    }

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

        if (!Enum.IsDefined(PlaceOrigin))
        {
            PlaceOrigin = PlaceOrigin.None;
        }

        LocationKey = Clean(LocationKey);
        FullName = Clean(FullName);
        ShortName = Clean(ShortName);
        TimeZone = Clean(TimeZone);
        QWeatherHost = Clean(QWeatherHost);

        // 坐标越界时清空整组位置字段，避免残留展示名误导为可用位置。
        if (!LocationPlace.IsValidCoordinate(Latitude, Longitude))
        {
            IsMainlandChina = false;
            Latitude = 0;
            Longitude = 0;
            LocationKey = string.Empty;
            FullName = string.Empty;
            ShortName = string.Empty;
            TimeZone = string.Empty;
        }

        RefreshIntervalMinutes = SnapRefreshIntervalMinutes(RefreshIntervalMinutes);

        if (!HasPlace)
        {
            PlaceOrigin = PlaceOrigin.None;
            PlaceResolvedAt = null;

            if (LocationMode == WeatherLocationMode.Manual)
            {
                LocationMode = WeatherLocationMode.Auto;
            }
        }
        else if (PlaceOrigin == PlaceOrigin.None)
        {
            // 缺少来源字段但存在完整城市信息时，按手动选择处理。
            PlaceOrigin = PlaceOrigin.Manual;
        }
    }

    private static string Clean(string? value) => value?.Trim() ?? string.Empty;
}
