using System.Globalization;

namespace Pawland.Core.Capsules;

/// <summary>
/// 收起态胶囊上的摘要文案（ADR-0007）。宽度只有几十像素，因此这里只产出最短的形态：
/// 温度取整到度、百分比取整到 1%，没有数据时统一展示占位符而不是隐藏。
/// </summary>
/// <remarks>
/// 占位符固定为 <c>--°</c> 与 <c>--%</c>：胶囊宽度档位是预设的，文字长度变化会让内容在档位里左右跳动，
/// 用等宽数字加固定占位才能保证开关胶囊时胶囊中心不位移（ADR-0006）。
/// </remarks>
public static class CapsuleSummary
{
    /// <summary>温度占位符。</summary>
    public const string TemperaturePlaceholder = "--°";

    /// <summary>百分比占位符。</summary>
    public const string PercentPlaceholder = "--%";

    /// <summary>未知天气或没有数据时使用的符号。</summary>
    public const string UnknownGlyph = "·";

    /// <summary>把温度格式化成一位整数加度数符号。</summary>
    /// <param name="celsius">摄氏温度，可以为 <see langword="null"/> 或非有限数。</param>
    /// <returns>形如 <c>24°</c> 的文本；没有可用数值时返回 <see cref="TemperaturePlaceholder"/>。</returns>
    public static string FormatTemperature(double? celsius)
    {
        if (celsius is not double value || !double.IsFinite(value))
        {
            return TemperaturePlaceholder;
        }

        double rounded = Math.Round(value, MidpointRounding.AwayFromZero);
        return string.Create(CultureInfo.InvariantCulture, $"{(int)rounded}°");
    }

    /// <summary>把剩余百分比格式化成整数百分比。</summary>
    /// <param name="percent">0 到 100 的百分比，可以为 <see langword="null"/> 或非有限数。</param>
    /// <returns>形如 <c>35%</c> 的文本；没有可用数值时返回 <see cref="PercentPlaceholder"/>。</returns>
    public static string FormatPercent(double? percent)
    {
        if (percent is not double value || !double.IsFinite(value))
        {
            return PercentPlaceholder;
        }

        double clamped = Math.Clamp(value, 0.0, 100.0);
        double rounded = Math.Round(clamped, MidpointRounding.AwayFromZero);
        return string.Create(CultureInfo.InvariantCulture, $"{(int)rounded}%");
    }

    /// <summary>取天气状态对应的单字符符号。</summary>
    /// <param name="condition">归一化后的天气状态。</param>
    /// <returns>单个字符的符号，字体缺失时退化为 <see cref="UnknownGlyph"/>。</returns>
    public static string WeatherGlyph(WeatherCondition condition) => condition switch
    {
        WeatherCondition.Clear => "☀",
        WeatherCondition.PartlyCloudy => "⛅",
        WeatherCondition.Cloudy => "☁",
        WeatherCondition.Fog => "≋",
        WeatherCondition.Drizzle => "☂",
        WeatherCondition.Rain => "☂",
        WeatherCondition.Snow => "❄",
        WeatherCondition.Thunderstorm => "⚡",
        WeatherCondition.Windy => "≫",
        _ => UnknownGlyph,
    };

    /// <summary>取天气快照对应的胶囊温度文本。</summary>
    /// <param name="snapshot">天气快照，可以为 <see langword="null"/>。</param>
    /// <returns>形如 <c>24°</c> 的文本；没有快照或没有温度时返回占位符。</returns>
    public static string FormatWeatherTemperature(WeatherSnapshot? snapshot)
        => FormatTemperature(snapshot?.TemperatureCelsius);

    /// <summary>取额度聚合结果对应的胶囊百分比文本。</summary>
    /// <param name="aggregate">额度聚合结果，可以为 <see langword="null"/>。</param>
    /// <returns>形如 <c>35%</c> 的文本；没有百分比窗口时返回占位符。</returns>
    public static string FormatQuotaPercent(AiQuotaAggregate? aggregate)
        => FormatPercent(aggregate?.TightestRemainingPercent);
}
