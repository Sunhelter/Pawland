namespace Pawland.Core.Weather;

/// <summary>
/// 行政区名的后缀归一化与比较（ADR-0007）。IP 归属地接口给出简称（「浙江」「北京」「广西」），
/// 区划目录与地理编码接口给出全称（「浙江省」「北京市」「广西壮族自治区」「西湖区」），
/// 比较前先剥离行政级别后缀。
/// </summary>
internal static class RegionName
{
    /// <summary>需要剥离的行政级别后缀，按长度从长到短匹配，避免「自治区」先于「壮族自治区」命中。</summary>
    private static readonly string[] AdministrativeSuffixes =
    [
        "特别行政区",
        "维吾尔自治区",
        "壮族自治区",
        "回族自治区",
        "自治区",
        "自治州",
        "自治县",
        "自治旗",
        "地区",
        "省",
        "市",
        "区",
        "县",
        "旗",
    ];

    /// <summary>剥离行政区后缀，得到可用于比较的简称。</summary>
    /// <param name="value">行政区名，可为 <see langword="null"/> 或空串。</param>
    /// <returns>剥离后缀后的简称；入参为空时返回空串。</returns>
    /// <remarks>
    /// <para>只剥离一次：后缀表已包含「壮族自治区」「自治县」这类复合写法，重复剥离会把
    /// 「沙市区」「新市区」再削成「沙」「新」，使不同地区被误判为同一地区。</para>
    /// <para>剥离后至少保留两个字符：「沙市」「芒市」这类本身就是完整地名的写法不再去掉末字，
    /// 否则会与「沙市」的真实名称失去对应关系。</para>
    /// </remarks>
    internal static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        string text = value.Trim();

        foreach (string suffix in AdministrativeSuffixes)
        {
            if (text.Length > suffix.Length + 1 && text.EndsWith(suffix, StringComparison.Ordinal))
            {
                return text[..^suffix.Length];
            }
        }

        return text;
    }

    /// <summary>判断两个行政区名是否指向同一地区。</summary>
    /// <param name="left">行政区名之一，可为 <see langword="null"/>。</param>
    /// <param name="right">行政区名之二，可为 <see langword="null"/>。</param>
    /// <returns>剥离后缀后完全相同、且两者均非空时为 <see langword="true"/>。</returns>
    internal static bool Matches(string? left, string? right)
    {
        string normalizedLeft = Normalize(left);
        string normalizedRight = Normalize(right);

        return normalizedLeft.Length > 0
            && normalizedRight.Length > 0
            && string.Equals(normalizedLeft, normalizedRight, StringComparison.Ordinal);
    }
}
