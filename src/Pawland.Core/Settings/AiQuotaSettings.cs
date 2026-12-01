namespace Pawland.Core.Settings;

/// <summary>
/// AI 额度胶囊的配置（ADR-0007）。只保存浏览器选择与各 Web 源的开关，
/// 网页会话凭据走 <see cref="Pawland.Core.Security.ISecretStore"/>。
/// </summary>
public sealed class AiQuotaSettings
{
    /// <summary>刷新间隔下限（分钟）。</summary>
    public const int MinRefreshIntervalMinutes = 1;

    /// <summary>刷新间隔上限（分钟）。</summary>
    public const int MaxRefreshIntervalMinutes = 60;

    /// <summary>默认刷新间隔（分钟）。</summary>
    public const int DefaultRefreshIntervalMinutes = 5;

    /// <summary>优先连接的 Chromium 浏览器，默认 Edge。</summary>
    public ChromiumBrowserKind Browser { get; set; } = ChromiumBrowserKind.Edge;

    /// <summary>自定义 Chromium 用户数据目录；<see cref="ChromiumBrowserKind.Custom"/> 之外不使用。</summary>
    public string UserDataDirectory { get; set; } = string.Empty;

    /// <summary>是否启用 Gemini Web 额度源。</summary>
    public bool GeminiWebEnabled { get; set; } = true;

    /// <summary>是否启用 WorkBuddy 额度源。</summary>
    public bool WorkBuddyEnabled { get; set; } = true;

    /// <summary>是否启用 OpenCode Go 额度源。</summary>
    public bool OpenCodeGoEnabled { get; set; }

    /// <summary>是否启用 Antigravity Web 额度源。</summary>
    public bool AntigravityWebEnabled { get; set; }

    /// <summary>OpenCode Go 控制台页面地址；留空时由采集端按已打开的标签页动态匹配。</summary>
    public string OpenCodeConsoleUrl { get; set; } = string.Empty;

    /// <summary>刷新间隔（分钟），落在 [<see cref="MinRefreshIntervalMinutes"/>, <see cref="MaxRefreshIntervalMinutes"/>]。</summary>
    public int RefreshIntervalMinutes { get; set; } = DefaultRefreshIntervalMinutes;

    /// <summary>
    /// 修正反序列化后的非法取值：未定义的浏览器类型退回 Edge，刷新间隔裁剪到合法区间，
    /// 非 http/https 的控制台地址直接清空，避免把任意字符串当成可访问页面。
    /// </summary>
    internal void Normalize()
    {
        if (!Enum.IsDefined(Browser))
        {
            Browser = ChromiumBrowserKind.Edge;
        }

        UserDataDirectory = string.IsNullOrWhiteSpace(UserDataDirectory) ? string.Empty : UserDataDirectory.Trim();
        OpenCodeConsoleUrl = NormalizeConsoleUrl(OpenCodeConsoleUrl);
        RefreshIntervalMinutes = Math.Clamp(
            RefreshIntervalMinutes,
            MinRefreshIntervalMinutes,
            MaxRefreshIntervalMinutes);
    }

    /// <summary>校验并规整控制台地址，非绝对 http/https 地址返回空串。</summary>
    /// <param name="value">用户填写的地址。</param>
    private static string NormalizeConsoleUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        string trimmed = value.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri))
        {
            return string.Empty;
        }

        return uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp ? trimmed : string.Empty;
    }
}
