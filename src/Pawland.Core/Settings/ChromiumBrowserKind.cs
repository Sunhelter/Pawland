namespace Pawland.Core.Settings;

/// <summary>AI 额度采集时优先连接的 Chromium 浏览器（ADR-0007）。</summary>
public enum ChromiumBrowserKind
{
    /// <summary>Microsoft Edge，默认，Win11 自带。</summary>
    Edge = 0,

    /// <summary>Google Chrome。</summary>
    Chrome = 1,

    /// <summary>自定义 Chromium 用户数据目录。</summary>
    Custom = 2,
}
