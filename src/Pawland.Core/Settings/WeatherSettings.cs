using System.Text.Json.Serialization;
using Pawland.Core.Weather;

namespace Pawland.Core.Settings;

/// <summary>
/// 天气胶囊的配置（ADR-0007）。只保存数据源、定位方式与刷新这类非敏感元信息，
/// 和风天气的 API Key 经由 <see cref="Pawland.Core.Security.ISecretStore"/>。
/// </summary>
/// <remarks>
/// <para>手动定位保存第一层的结构化区划（区划代码与省、市、区县）；坐标与数据源专用位置参数
/// 由第二层按当前数据源转换并单独缓存。</para>
/// <para>手动模式下区划信息不完整时，<see cref="Normalize"/> 会将定位方式回退至
/// <see cref="WeatherLocationMode.Auto"/>，避免出现「已选手动但没有任何可用区划」的状态。</para>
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

    /// <summary>手动选定的标准行政区划代码；未选择时为空串。</summary>
    public string RegionCode { get; set; } = string.Empty;

    /// <summary>手动选定的省级名称；未选择时为空串。</summary>
    public string Province { get; set; } = string.Empty;

    /// <summary>手动选定的地级市名称；直辖市与省直辖县级行政区为空串。</summary>
    public string City { get; set; } = string.Empty;

    /// <summary>手动选定的区县名称；不设区的地级市为空串。</summary>
    public string District { get; set; } = string.Empty;

    /// <summary>和风天气控制台分配的专属 Host（形如 <c>abcd.qweatherapi.com</c>），不含协议与路径。</summary>
    public string QWeatherHost { get; set; } = string.Empty;

    /// <summary>刷新间隔（分钟），始终为 <see cref="RefreshIntervalOptions"/> 中的一档。</summary>
    public int RefreshIntervalMinutes { get; set; } = DefaultRefreshIntervalMinutes;

    /// <summary>是否已配置完整可用的手动区划。</summary>
    [JsonIgnore]
    public bool HasManualRegion => ToRegion() is not null;

    /// <summary>把配置中的结构化字段转换为区划条目。</summary>
    /// <returns>可用的区划条目；区划代码或各级名称不完整时为 <see langword="null"/>。</returns>
    public AdministrativeRegion? ToRegion()
        => AdministrativeRegion.TryCreate(RegionCode, Province, City, District);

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
    /// 修正反序列化后的非法取值：未定义的枚举退回默认值，区划字段清洗空白，
    /// 刷新间隔收敛到最近档位，手动模式缺区划时退回自动定位。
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

        RegionCode = string.IsNullOrWhiteSpace(RegionCode) ? string.Empty : RegionCode.Trim();
        Province = string.IsNullOrWhiteSpace(Province) ? string.Empty : Province.Trim();
        City = string.IsNullOrWhiteSpace(City) ? string.Empty : City.Trim();
        District = string.IsNullOrWhiteSpace(District) ? string.Empty : District.Trim();
        QWeatherHost = string.IsNullOrWhiteSpace(QWeatherHost) ? string.Empty : QWeatherHost.Trim();
        RefreshIntervalMinutes = SnapRefreshIntervalMinutes(RefreshIntervalMinutes);

        if (LocationMode == WeatherLocationMode.Manual && !HasManualRegion)
        {
            LocationMode = WeatherLocationMode.Auto;
        }
    }
}
