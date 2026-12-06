using System.Text.Json;

namespace Pawland.Core.Weather;

/// <summary>
/// 和风天气响应中共用的取值逻辑（ADR-0007）。实况、逐日预报与城市地理编码都带
/// <c>code</c> 字段，读取口径必须一致，避免各接口各自解析。
/// </summary>
internal static class QWeatherApi
{
    /// <summary>业务成功的状态码。</summary>
    internal const string SuccessCode = "200";

    /// <summary>从响应正文读取业务状态码。</summary>
    /// <param name="body">响应正文。</param>
    /// <returns>状态码字符串；正文不可解析、缺少该字段或类型不符时为 <see langword="null"/>。</returns>
    internal static string? ReadCode(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement root = document.RootElement;

            return root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("code", out JsonElement element)
                && element.ValueKind == JsonValueKind.String
                ? element.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
