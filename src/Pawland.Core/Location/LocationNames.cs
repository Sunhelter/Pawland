namespace Pawland.Core.Location;

/// <summary>展示名拼接的公共实现：非空层级用空格连接，相邻同名层级只保留一次。</summary>
/// <remarks>
/// 去重只比较相邻两级，因此「浙江省 杭州市 西湖区」原样保留，
/// 「香港 香港」这类单层重复写法收敛为一段。
/// </remarks>
internal static class LocationNames
{
    /// <summary>按顺序保留非空名称，相邻同名层级只保留一次。</summary>
    /// <param name="values">候选名称，按由外到内排列。</param>
    /// <returns>去重后的名称序列。</returns>
    internal static List<string> Distinct(params string[] values)
    {
        List<string> parts = [];
        foreach (string value in values)
        {
            string text = value.Trim();
            if (text.Length == 0)
            {
                continue;
            }

            if (parts.Count > 0 && string.Equals(parts[^1], text, StringComparison.Ordinal))
            {
                continue;
            }

            parts.Add(text);
        }

        return parts;
    }

    /// <summary>按顺序拼接非空名称，相邻同名层级只保留一次。</summary>
    /// <param name="values">候选名称，按由外到内排列。</param>
    /// <returns>空格连接的展示名；全部为空时返回空串。</returns>
    internal static string Join(params string[] values) => string.Join(' ', Distinct(values));

    /// <summary>取第一个非空名称。</summary>
    /// <param name="values">候选名称，按优先级排列。</param>
    /// <returns>第一个非空名称；全部为空时返回空串。</returns>
    internal static string FirstNotEmpty(params string[] values)
    {
        foreach (string value in values)
        {
            if (value.Trim().Length > 0)
            {
                return value.Trim();
            }
        }

        return string.Empty;
    }
}
