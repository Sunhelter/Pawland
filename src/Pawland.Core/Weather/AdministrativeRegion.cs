using System.Text.Json.Serialization;

namespace Pawland.Core.Weather;

/// <summary>
/// 第一层自有行政区划条目（ADR-0007）：标准行政区划代码与省、市、区县三级结构化名称，
/// 是设置页手选、自动定位与天气数据源位置转换共用的唯一位置口径。
/// </summary>
/// <remarks>
/// <para>区县级封顶：只保存省、市、区县三级，不含街道与镇级。直辖市删除虚拟的「市辖区」与「县」层，
/// 不设区的地级市与省直辖县级行政区按实际层级填写，缺失层级保持空串而不是占位名称。</para>
/// <para><see cref="FullName"/> 与 <see cref="ShortName"/> 是展示口径的单一真源：设置页与自动定位胶囊
/// 使用完整展示名，灵动岛展开卡片与收起态悬停提示使用末级简短展示名。</para>
/// </remarks>
public sealed class AdministrativeRegion
{
    /// <summary>标准行政区划代码的位数，与民政部区划代码口径一致。</summary>
    public const int CodeLength = 6;

    /// <summary>构造一个空条目，供反序列化使用。</summary>
    public AdministrativeRegion()
    {
    }

    /// <summary>按各级名称构造行政区划条目，入参的空白在构造时清洗。</summary>
    /// <param name="code">标准行政区划代码。</param>
    /// <param name="province">省级名称，可为空串。</param>
    /// <param name="city">地级市名称，可为空串。</param>
    /// <param name="district">区县名称，可为空串。</param>
    public AdministrativeRegion(string? code, string? province, string? city, string? district)
    {
        Code = Clean(code);
        Province = Clean(province);
        City = Clean(city);
        District = Clean(district);
    }

    /// <summary>标准行政区划代码，六位数字。</summary>
    public string Code { get; set; } = string.Empty;

    /// <summary>省级名称，如「浙江省」「北京市」；省直辖县级行政区同样记在这里。</summary>
    public string Province { get; set; } = string.Empty;

    /// <summary>地级市名称，如「杭州市」；直辖市与省直辖县级行政区为空串。</summary>
    public string City { get; set; } = string.Empty;

    /// <summary>区县名称，如「西湖区」；不设区的地级市为空串。</summary>
    public string District { get; set; } = string.Empty;

    /// <summary>完整展示名：非空层级用空格连接，重复的相邻层级只保留一次。</summary>
    /// <example>「浙江省 杭州市 西湖区」「北京市 朝阳区」「广东省 东莞市」「湖北省 仙桃市」。</example>
    [JsonIgnore]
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

    /// <summary>简短展示名：最末一级非空名称，灵动岛与悬停提示使用。</summary>
    /// <example>「西湖区」「朝阳区」「东莞市」「仙桃市」。</example>
    [JsonIgnore]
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

    /// <summary>区划是否可用：代码为六位数字且至少有一级非空展示名。</summary>
    [JsonIgnore]
    public bool IsValid => IsValidCode(Code) && ShortName.Length > 0;

    /// <summary>判断行政区划代码是否可用。</summary>
    /// <param name="code">待校验的代码，可为 <see langword="null"/>。</param>
    /// <returns>长度为 <see cref="CodeLength"/> 且全部为阿拉伯数字时为 <see langword="true"/>。</returns>
    public static bool IsValidCode(string? code)
    {
        if (code is null || code.Length != CodeLength)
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

    /// <summary>尝试构造一个可用条目，代码或名称不合法时返回 <see langword="null"/>。</summary>
    /// <param name="code">标准行政区划代码。</param>
    /// <param name="province">省级名称。</param>
    /// <param name="city">地级市名称。</param>
    /// <param name="district">区县名称。</param>
    /// <returns>可用的条目；校验不通过时为 <see langword="null"/>。</returns>
    public static AdministrativeRegion? TryCreate(string? code, string? province, string? city, string? district)
    {
        var region = new AdministrativeRegion(code, province, city, district);
        return region.IsValid ? region : null;
    }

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

    /// <summary>清洗名称首尾空白；<see langword="null"/> 视为空串。</summary>
    /// <param name="value">原始名称。</param>
    /// <returns>去除首尾空白后的名称。</returns>
    private static string Clean(string? value) => string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim();
}
