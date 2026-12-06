namespace Pawland.Core.Weather;

/// <summary>
/// 设置窗口里和风天气专属 Host 输入框的即时校验文案（ADR-0007）。
/// </summary>
/// <remarks>
/// 校验本身复用 <see cref="QWeatherHostValidator.TryNormalize"/>：这里只把「空 / 不合法 / 合法」
/// 三种结果翻译成一句可读提示，并把标准化后的 Host 交回界面用于展示。
/// 提示里不回显用户输入的错误片段，避免把可能的凭据字符串带进界面或日志。
/// </remarks>
public static class QWeatherHostText
{
    /// <summary>未填写时的提示。</summary>
    public const string MissingMessage = "未填写专属 Host，和风天气暂不可用，当前将回退至 Open-Meteo。";

    /// <summary>格式不合法时的提示。</summary>
    public const string InvalidMessage = "专属 Host 格式不正确：须为 *.qweatherapi.com 子域名。";

    /// <summary>校验并给出提示文案。</summary>
    /// <param name="input">用户输入，可为空或 <see langword="null"/>。</param>
    /// <param name="host">校验通过时的标准化 Host；失败时为空串。</param>
    /// <param name="message">展示给用户的单行提示。</param>
    /// <returns>填写内容可用来访问和风天气时为 <see langword="true"/>。</returns>
    public static bool TryDescribe(string? input, out string host, out string message)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            host = string.Empty;
            message = MissingMessage;
            return false;
        }

        if (!QWeatherHostValidator.TryNormalize(input, out host))
        {
            host = string.Empty;
            message = InvalidMessage;
            return false;
        }

        message = string.Concat("已识别专属 Host：", host, "。");
        return true;
    }
}
