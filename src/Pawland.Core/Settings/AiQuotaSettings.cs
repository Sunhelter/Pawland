namespace Pawland.Core.Settings;

/// <summary>
/// AI 额度胶囊的配置（ADR-0007）。只保存浏览器选择与各 Web 源的开关，
/// 网页会话与 API Key 一律走 <see cref="Pawland.Core.Security.ISecretStore"/>，不落这里。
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

    /// <summary>刷新间隔（分钟），落在 [<see cref="MinRefreshIntervalMinutes"/>, <see cref="MaxRefreshIntervalMinutes"/>]。</summary>
    public int RefreshIntervalMinutes { get; set; } = DefaultRefreshIntervalMinutes;

    /// <summary>
    /// 修正反序列化后的非法取值：未定义的浏览器类型退回 Edge，刷新间隔裁剪到合法区间。
    /// </summary>
    internal void Normalize()
    {
        if (!Enum.IsDefined(Browser))
        {
            Browser = ChromiumBrowserKind.Edge;
        }

        UserDataDirectory = string.IsNullOrWhiteSpace(UserDataDirectory) ? string.Empty : UserDataDirectory.Trim();
        RefreshIntervalMinutes = Math.Clamp(
            RefreshIntervalMinutes,
            MinRefreshIntervalMinutes,
            MaxRefreshIntervalMinutes);
    }
}
