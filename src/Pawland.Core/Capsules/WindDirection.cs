namespace Pawland.Core.Capsules;

/// <summary>把风向角度换成中文方位，供天气胶囊显示。</summary>
public static class WindDirection
{
    /// <summary>八方位中文名，索引 0 为北，顺时针递增。</summary>
    private static readonly string[] Names = ["北", "东北", "东", "东南", "南", "西南", "西", "西北"];

    /// <summary>把气象风向角（0 为正北、顺时针增大）换算成八方位中文名。</summary>
    /// <param name="degrees">风向角，任意有限实数，超出 [0, 360) 的部分按 360 取模。</param>
    /// <returns>中文方位；<paramref name="degrees"/> 非有限时返回空串。</returns>
    public static string ToText(double degrees)
    {
        if (!double.IsFinite(degrees))
        {
            return string.Empty;
        }

        double normalized = degrees % 360.0;
        if (normalized < 0.0)
        {
            normalized += 360.0;
        }

        int index = (int)Math.Round(normalized / 45.0, MidpointRounding.AwayFromZero) % Names.Length;
        return Names[index];
    }
}
