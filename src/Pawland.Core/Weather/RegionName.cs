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
    internal static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        string text = value.Trim();
        bool stripped = true;

        // 反复剥离，兼容「广西壮族自治区」这类本身含「自治区」的全称。
        while (stripped)
        {
            stripped = false;

            foreach (string suffix in AdministrativeSuffixes)
            {
                // 保留至少一个字符，避免「市」这类单字名被剥成空串。
                if (text.Length > suffix.Length && text.EndsWith(suffix, StringComparison.Ordinal))
                {
                    text = text[..^suffix.Length];
                    stripped = true;
                    break;
                }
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
