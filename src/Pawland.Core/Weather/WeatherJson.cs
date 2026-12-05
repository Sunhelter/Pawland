using System.Globalization;
using System.Text.Json;

namespace Pawland.Core.Weather;

/// <summary>
/// 天气响应解析用的取值助手。两个数据源的数值类型不一致（Open-Meteo 是数字，
/// 和风天气是字符串），这里统一兼容，并且一律拒绝非有限值。
/// </summary>
internal static class WeatherJson
{
    /// <summary>读取一个数值字段，数字与数字字符串都接受。</summary>
    /// <param name="parent">父对象。</param>
    /// <param name="propertyName">字段名。</param>
    /// <param name="value">读到的有限数值。</param>
    /// <returns>字段存在、类型可解析且为有限数时为 <see langword="true"/>。</returns>
    internal static bool TryReadNumber(JsonElement parent, string propertyName, out double value)
    {
        value = 0.0;

        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(propertyName, out JsonElement element))
        {
            return false;
        }

        string? raw = element.ValueKind switch
        {
            JsonValueKind.Number => element.GetRawText(),
            JsonValueKind.String => element.GetString(),
            _ => null,
        };

        return raw is not null
            && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && double.IsFinite(value);
    }

    /// <summary>读取可空的有限数值字段。</summary>
    /// <param name="parent">父对象。</param>
    /// <param name="propertyName">字段名。</param>
    /// <returns>有限数值；缺失或不可解析时为 <see langword="null"/>。</returns>
    internal static double? ReadNumberOrNull(JsonElement parent, string propertyName)
        => TryReadNumber(parent, propertyName, out double value) ? value : null;

    /// <summary>读取字符串字段；缺失或类型不匹配时返回空串。</summary>
    /// <param name="parent">父对象。</param>
    /// <param name="propertyName">字段名。</param>
    /// <returns>字段文本；缺失、为 <c>null</c> 或类型不符时返回空串。</returns>
    internal static string ReadString(JsonElement parent, string propertyName)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(propertyName, out JsonElement element))
        {
            return string.Empty;
        }

        return element.ValueKind == JsonValueKind.String ? element.GetString() ?? string.Empty : string.Empty;
    }

    /// <summary>将百分比裁剪到 [0, 100]。</summary>
    /// <param name="value">原始百分比，可以为 <see langword="null"/>。</param>
    /// <returns>裁剪后的百分比；入参为 <see langword="null"/> 时仍返回 <see langword="null"/>。</returns>
    internal static double? ClampPercent(double? value)
        => value is double percent && double.IsFinite(percent) ? Math.Clamp(percent, 0.0, 100.0) : null;

    /// <summary>读取按天数组中指定索引的有限数值。</summary>
    /// <param name="daily">包含数组字段的对象。</param>
    /// <param name="propertyName">数组字段名。</param>
    /// <param name="index">目标下标。</param>
    /// <returns>该下标上的有限数值；不可用时为 <see langword="null"/>。</returns>
    internal static double? ReadDailyValue(JsonElement daily, string propertyName, int index)
    {
        if (daily.ValueKind != JsonValueKind.Object
            || !daily.TryGetProperty(propertyName, out JsonElement array)
            || array.ValueKind != JsonValueKind.Array
            || index < 0
            || index >= array.GetArrayLength())
        {
            return null;
        }

        JsonElement element = array[index];
        return element.ValueKind switch
        {
            JsonValueKind.Number when element.TryGetDouble(out double number) && double.IsFinite(number) => number,
            JsonValueKind.String when double.TryParse(
                element.GetString(),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out double parsed) && double.IsFinite(parsed) => parsed,
            _ => null,
        };
    }
}
