using System.Text.Json;

namespace Pawland.Core.Weather;

/// <summary>
/// 和风天气响应中共用的取值逻辑（ADR-0007）。实况、逐日预报与城市反查都带 <c>code</c> 字段，
/// 读取与清洗口径必须一致，避免各接口各自解析。
/// </summary>
internal static class QWeatherApi
{
    /// <summary>业务成功的状态码。</summary>
    internal const string SuccessCode = "200";

    /// <summary>未取得系统显示语言时使用的 <c>lang</c> 参数。</summary>
    internal const string DefaultLanguage = "zh";

    /// <summary>状态码允许写入文案的最大长度，超出部分截断。</summary>
    private const int MaxCodeLength = 32;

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

    /// <summary>过滤远端状态码中的控制字符并限制长度，避免异常字符污染界面。</summary>
    /// <param name="code">接口返回的状态码。</param>
    /// <returns>可拼入文案的状态码文本。</returns>
    internal static string SanitizeCode(string code)
    {
        Span<char> buffer = stackalloc char[Math.Min(code.Length, MaxCodeLength)];
        int written = 0;

        foreach (char ch in code.Trim())
        {
            if (char.IsControl(ch))
            {
                continue;
            }

            buffer[written++] = ch;
            if (written == MaxCodeLength)
            {
                break;
            }
        }

        return new string(buffer[..written]);
    }
}
