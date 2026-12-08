using System.Text.Json.Serialization;
using Pawland.Core.Location;
using Pawland.Core.Weather;

namespace Pawland.Core.Settings;

/// <summary>
/// 天气胶囊的配置（ADR-0007）。只保存数据源、定位方式与刷新这类非敏感元信息，
/// 和风天气的 API Key 经由 <see cref="Pawland.Core.Security.ISecretStore"/>。
/// </summary>
/// <remarks>
/// <para>当前城市保存统一位置模型（<see cref="LocationPlace"/>）的字段：位置键、坐标、时区与展示名，
/// 以及确定来源与确定时刻；数据源专用位置参数（和风官方 <c>LocationID</c>）由第二层按当前数据源转换并单独缓存。</para>
/// <para>城市只有一份，自动定位与手动选择都写入同一组字段；<see cref="LocationMode"/> 只表示
/// 由谁继续维护它。位置信息不完整时 <see cref="Normalize"/> 会清除来源，并把定位方式回退至
/// <see cref="WeatherLocationMode.Auto"/>，避免出现「已选手动但没有任何可用城市」的状态。</para>
/// </remarks>
public sealed class WeatherSettings
{
    /// <summary>
    /// 刷新间隔档位（分钟）。设置页下拉框与 <see cref="Normalize"/> 共用该口径，
    /// 不在界面层单独维护选项。
    /// </summary>
    public static IReadOnlyList<int> RefreshIntervalOptions { get; } = [10, 15, 30, 60];

    /// <summary>刷新间隔下限（分钟），等于档位表首项，避免过高频请求无效消耗和风天气月度配额。</summary>
    public const int MinRefreshIntervalMinutes = 10;

    /// <summary>刷新间隔上限（分钟），等于档位表末项。</summary>
    public const int MaxRefreshIntervalMinutes = 60;

    /// <summary>默认刷新间隔（分钟）。</summary>
    public const int DefaultRefreshIntervalMinutes = 15;

    /// <summary>天气数据源，默认 Open-Meteo（免 Key）。</summary>
    public WeatherProviderKind Provider { get; set; } = WeatherProviderKind.OpenMeteo;

    /// <summary>定位方式，默认自动定位。</summary>
    public WeatherLocationMode LocationMode { get; set; } = WeatherLocationMode.Auto;

    /// <summary>
    /// 手动位置的位置键：中国大陆为六位行政区划代码，其他地区为规范化坐标键
    /// <c>coord:{lon:F2},{lat:F2}</c>；未选择时为空串。
    /// </summary>
    public string LocationKey { get; set; } = string.Empty;

    /// <summary>手动位置是否属于中国大陆。</summary>
    public bool IsMainlandChina { get; set; }

    /// <summary>手动位置的完整展示名，如「浙江省 杭州市 西湖区」「日本 东京都 东京」；未选择时为空串。</summary>
    public string FullName { get; set; } = string.Empty;

    /// <summary>手动位置的简短展示名，取最末一级，如「西湖区」「东京」；未选择时为空串。</summary>
    public string ShortName { get; set; } = string.Empty;

    /// <summary>手动位置的纬度（<c>WGS-84</c>）。</summary>
    public double Latitude { get; set; }

    /// <summary>手动位置的经度（<c>WGS-84</c>）。</summary>
    public double Longitude { get; set; }

    /// <summary>手动位置的 IANA 时区标识，如 <c>Asia/Shanghai</c>；未选择时为空串。</summary>
    public string TimeZone { get; set; } = string.Empty;

    /// <summary>和风天气控制台分配的专属 Host（形如 <c>abcd.qweatherapi.com</c>），不含协议与路径。</summary>
    public string QWeatherHost { get; set; } = string.Empty;

    /// <summary>刷新间隔（分钟），始终为 <see cref="RefreshIntervalOptions"/> 中的一档。</summary>
    public int RefreshIntervalMinutes { get; set; } = DefaultRefreshIntervalMinutes;

    /// <summary>是否已确定可用的当前城市。</summary>
    [JsonIgnore]
    public bool HasPlace => ToPlace() is not null;

    /// <summary>当前城市的确定来源，说明这次城市是自动探测还是用户手动选择得到的。</summary>
    public PlaceOrigin PlaceOrigin { get; set; } = PlaceOrigin.None;

    /// <summary>当前城市的确定时刻；自动定位据此判断是否已超过有效期。</summary>
    public DateTimeOffset? PlaceResolvedAt { get; set; }

    /// <summary>把配置中的手动位置字段转换为统一位置模型。</summary>
    /// <returns>可用的位置；位置键、展示名、时区或坐标不完整时为 <see langword="null"/>。</returns>
    public LocationPlace? ToPlace()
    {
        // 位置键可能来自人工编辑的配置文件，判空与校验都基于清洗后的文本。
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

    /// <summary>把统一位置模型写入当前城市字段，不改动定位方式与数据源。</summary>
    /// <param name="place">已确定的城市位置。</param>
    /// <param name="origin">本次确定的来源。</param>
    /// <param name="resolvedAt">确定时刻；自动定位的失效判定与写盘回读都依赖它，传 <see langword="null"/> 表示已失效。</param>
    /// <exception cref="ArgumentNullException"><paramref name="place"/> 为 <see langword="null"/>。</exception>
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
    /// 把任意分钟数收敛到最近的合法档位：越界值落到首档或末档，中间值取最近一档。
    /// </summary>
    /// <param name="minutes">配置或界面传来的分钟数，允许任意整数。</param>
    /// <returns><see cref="RefreshIntervalOptions"/> 中的一档。</returns>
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

    /// <summary>
    /// 修正反序列化后的非法取值：未定义的枚举退回默认值，位置字段清洗空白，
    /// 坐标越界时清空位置字段，刷新间隔收敛到最近档位，手动模式缺位置时退回自动定位。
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

        if (!Enum.IsDefined(PlaceOrigin))
        {
            PlaceOrigin = PlaceOrigin.None;
        }

        LocationKey = Clean(LocationKey);
        FullName = Clean(FullName);
        ShortName = Clean(ShortName);
        TimeZone = Clean(TimeZone);
        QWeatherHost = Clean(QWeatherHost);

        // 坐标越界时整组位置字段视为无效，避免残留的展示名让定位方式看起来仍然可用。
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
            // 旧配置里没有来源字段，存在可用城市即视为用户手动选择。
            PlaceOrigin = PlaceOrigin.Manual;
        }
    }

    /// <summary>清洗文本：<see langword="null"/> 视为空串并去除首尾空白。</summary>
    /// <param name="value">原始文本。</param>
    /// <returns>清洗后的文本。</returns>
    private static string Clean(string? value) => string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim();
}
