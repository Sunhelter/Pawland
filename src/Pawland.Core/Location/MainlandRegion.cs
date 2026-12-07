namespace Pawland.Core.Location;

/// <summary>
/// 内置对照表中的一条中国大陆区划条目（ADR-0007）：六位区划代码、省市区县三级名称、
/// <c>WGS-84</c> 中心坐标与拼音检索字段。
/// </summary>
/// <remarks>
/// <para>区县级封顶：直辖市没有市级段，不设区的地级市与省直辖县级行政区没有区县段，
/// 缺失层级保持空串而不是占位名称。</para>
/// <para><see cref="FullName"/> 与 <see cref="ShortName"/> 是展示口径的单一真源：设置页与
/// 自动定位胶囊使用完整展示名，灵动岛与悬停提示使用末级简短展示名。</para>
/// </remarks>
public sealed class MainlandRegion
{
    /// <summary>六位行政区划代码。</summary>
    public string Code { get; set; } = string.Empty;

    /// <summary>省级名称，如「浙江省」「北京市」；省直辖县级行政区同样记在市级。</summary>
    public string Province { get; set; } = string.Empty;

    /// <summary>地级市名称，如「杭州市」；直辖市为空串。</summary>
    public string City { get; set; } = string.Empty;

    /// <summary>区县名称，如「西湖区」；不设区的地级市与省直辖县级行政区为空串。</summary>
    public string District { get; set; } = string.Empty;

    /// <summary>整条路径的全拼，逐级小写并去除音节内空格，层级之间用竖线分隔，如 <c>zhejiang|hangzhou|xihu</c>。</summary>
    public string Pinyin { get; set; } = string.Empty;

    /// <summary>整条路径的简拼，逐级取每字首字母，层级之间用竖线分隔，如 <c>zj|hz|xh</c>。</summary>
    public string PinyinShort { get; set; } = string.Empty;

    /// <summary>中心点纬度（<c>WGS-84</c>）。</summary>
    public double Latitude { get; set; }

    /// <summary>中心点经度（<c>WGS-84</c>）。</summary>
    public double Longitude { get; set; }

    /// <summary>完整展示名：非空层级用空格连接，重复的相邻层级只保留一次。</summary>
    /// <example>「浙江省 杭州市 西湖区」「北京市 朝阳区」「广东省 东莞市」「湖北省 仙桃市」。</example>
    public string FullName
    {
        get
        {
            List<string> parts = [];
            AppendLevel(parts, Province);
            AppendLevel(parts, City);
            AppendLevel(parts, District);

            return string.Join(' ', parts);
        }
    }

    /// <summary>简短展示名：最末一级非空名称。</summary>
    /// <example>「西湖区」「朝阳区」「东莞市」「仙桃市」。</example>
    public string ShortName
    {
        get
        {
            if (District.Length > 0)
            {
                return District;
            }

            return City.Length > 0 ? City : Province;
        }
    }

    /// <summary>条目是否可用：六位代码、坐标有效且至少有一级展示名。</summary>
    public bool IsValid
        => LocationPlace.IsValidRegionCode(Code)
            && LocationPlace.IsValidCoordinate(Latitude, Longitude)
            && ShortName.Length > 0;

    /// <summary>转换为统一位置模型，时区固定为 <see cref="LocationPlace.MainlandTimeZone"/>。</summary>
    /// <returns>位置；条目不可用时为 <see langword="null"/>。</returns>
    public LocationPlace? ToPlace()
        => LocationPlace.TryCreateForMainland(Code, FullName, ShortName, Latitude, Longitude);

    /// <summary>追加一级名称；与上一级完全同名时跳过，避免出现「北京市 北京市」。</summary>
    /// <param name="parts">已收集的名称。</param>
    /// <param name="name">待追加的名称，可为空串。</param>
    private static void AppendLevel(List<string> parts, string name)
    {
        if (name.Length == 0)
        {
            return;
        }

        if (parts.Count > 0 && string.Equals(parts[^1], name, StringComparison.Ordinal))
        {
            return;
        }

        parts.Add(name);
    }
}
