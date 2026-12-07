using System.Globalization;
using System.Text.Json;

namespace Pawland.Core.Location;

/// <summary>定位模块解析外部响应时使用的取值助手，统一兼容数字与数字字符串，并拒绝非有限值。</summary>
internal static class LocationJson
{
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

        return element.ValueKind switch
        {
            JsonValueKind.String => element.GetString() ?? string.Empty,
            JsonValueKind.Number => element.GetRawText(),
            _ => string.Empty,
        };
    }

    /// <summary>读取一个数值字段，数字与数字字符串都接受。</summary>
    /// <param name="parent">父对象。</param>
    /// <param name="propertyName">字段名。</param>
    /// <param name="value">读到的有限数值。</param>
    /// <returns>字段存在、可解析且为有限数时为 <see langword="true"/>。</returns>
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

    /// <summary>读取布尔字段，兼容 <c>true</c> 与字符串 <c>"true"</c>。</summary>
    /// <param name="parent">父对象。</param>
    /// <param name="propertyName">字段名。</param>
    /// <returns>字段为真时为 <see langword="true"/>；缺失或类型不符时为 <see langword="false"/>。</returns>
    internal static bool ReadBoolean(JsonElement parent, string propertyName)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(propertyName, out JsonElement element))
        {
            return false;
        }

        return element.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.String => bool.TryParse(element.GetString(), out bool parsed) && parsed,
            _ => false,
        };
    }

    /// <summary>读取嵌套对象中的字符串字段，对象缺失时返回空串。</summary>
    /// <param name="parent">父对象。</param>
    /// <param name="propertyName">嵌套对象字段名。</param>
    /// <param name="nestedPropertyName">嵌套对象内的字段名。</param>
    /// <returns>嵌套字段文本；任一层缺失时返回空串。</returns>
    internal static string ReadNestedString(JsonElement parent, string propertyName, string nestedPropertyName)
    {
        if (parent.ValueKind != JsonValueKind.Object
            || !parent.TryGetProperty(propertyName, out JsonElement nested)
            || nested.ValueKind != JsonValueKind.Object)
        {
            return string.Empty;
        }

        return ReadString(nested, nestedPropertyName);
    }
}
