using Pawland.Core.Capsules;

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

    /// <summary>错峰轮询间隔下限（分钟）：一次只刷新一个来源，过快会高频打扰站点。</summary>
    public const int MinStaggeredPollIntervalMinutes = 1;

    /// <summary>错峰轮询间隔上限（分钟）。</summary>
    public const int MaxStaggeredPollIntervalMinutes = 60;

    /// <summary>默认错峰轮询间隔（分钟），五个来源全轮完一轮约十分钟。</summary>
    public const int DefaultStaggeredPollIntervalMinutes = 2;

    /// <summary>收起态自定义轮播间隔下限（秒）。</summary>
    public const int MinCarouselIntervalSeconds = 5;

    /// <summary>收起态自定义轮播间隔上限（秒）。</summary>
    public const int MaxCarouselIntervalSeconds = 600;

    /// <summary>默认收起态自定义轮播间隔（秒）。</summary>
    public const int DefaultCarouselIntervalSeconds = 15;

    /// <summary>
    /// 是否允许通过浏览器远程调试（CDP）读取额度，默认关闭（ADR-0007）。
    /// </summary>
    /// <remarks>
    /// 关闭时不会探测端口、不会连接浏览器，也不会读取任何标签页：五个来源都可用已保存的 DPAPI
    /// 会话或 API Key 刷新，只有首次接入（还没有会话）时需要用户手动刷新连一次浏览器。
    /// 开启后也只有用户手动刷新时才会建立连接，后台定时轮询恒为纯 HTTP（ADR-0007 变更记录）。
    /// </remarks>
    public bool BrowserCollectionEnabled { get; set; }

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

    /// <summary>是否启用 DeepSeek Web 额度源（CDP，免填 API Key）。</summary>
    public bool DeepSeekWebEnabled { get; set; }

    /// <summary>刷新间隔（分钟），落在 [<see cref="MinRefreshIntervalMinutes"/>, <see cref="MaxRefreshIntervalMinutes"/>]。</summary>
    public int RefreshIntervalMinutes { get; set; } = DefaultRefreshIntervalMinutes;

    /// <summary>
    /// 错峰轮询间隔（分钟），落在 [<see cref="MinStaggeredPollIntervalMinutes"/>, <see cref="MaxStaggeredPollIntervalMinutes"/>]。
    /// 每次调度只刷新队列中的下一个已启用来源。
    /// </summary>
    public int StaggeredPollIntervalMinutes { get; set; } = DefaultStaggeredPollIntervalMinutes;

    /// <summary>收起态 AI 槽位的轮播模式。</summary>
    public AiQuotaCarouselMode CarouselMode { get; set; } = AiQuotaCarouselMode.OnLatestRefresh;

    /// <summary><see cref="AiQuotaCarouselMode.Timed"/> 模式下的轮播间隔（秒）。</summary>
    public int CarouselIntervalSeconds { get; set; } = DefaultCarouselIntervalSeconds;

    /// <summary><see cref="AiQuotaCarouselMode.Fixed"/> 模式下的固定来源；不可用时由轮播状态机回退。</summary>
    public AiQuotaProviderKind FixedCarouselProvider { get; set; } = AiQuotaProviderKind.GeminiWeb;

    /// <summary>判断某个来源在当前配置下是否启用。</summary>
    /// <param name="kind">来源标识。</param>
    /// <returns>已启用时为 <see langword="true"/>；未定义的来源恒为 <see langword="false"/>。</returns>
    public bool IsProviderEnabled(AiQuotaProviderKind kind) => kind switch
    {
        AiQuotaProviderKind.GeminiWeb => GeminiWebEnabled,
        AiQuotaProviderKind.WorkBuddy => WorkBuddyEnabled,
        AiQuotaProviderKind.OpenCodeGo => OpenCodeGoEnabled,
        AiQuotaProviderKind.AntigravityWeb => AntigravityWebEnabled,
        AiQuotaProviderKind.DeepSeekWeb => DeepSeekWebEnabled,
        _ => false,
    };

    /// <summary>启用或停用某个来源，供设置页的独立开关使用。</summary>
    /// <param name="kind">来源标识。</param>
    /// <param name="enabled">目标状态。</param>
    /// <returns>确实改动了配置时为 <see langword="true"/>；未定义的来源返回 <see langword="false"/>。</returns>
    public bool SetProviderEnabled(AiQuotaProviderKind kind, bool enabled)
    {
        if (IsProviderEnabled(kind) == enabled)
        {
            return false;
        }

        switch (kind)
        {
            case AiQuotaProviderKind.GeminiWeb:
                GeminiWebEnabled = enabled;
                return true;
            case AiQuotaProviderKind.WorkBuddy:
                WorkBuddyEnabled = enabled;
                return true;
            case AiQuotaProviderKind.OpenCodeGo:
                OpenCodeGoEnabled = enabled;
                return true;
            case AiQuotaProviderKind.AntigravityWeb:
                AntigravityWebEnabled = enabled;
                return true;
            case AiQuotaProviderKind.DeepSeekWeb:
                DeepSeekWebEnabled = enabled;
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// 修正反序列化后的非法取值：未定义的枚举退回各自默认值，所有间隔裁剪到合法区间。
    /// </summary>
    internal void Normalize()
    {
        if (!Enum.IsDefined(Browser))
        {
            Browser = ChromiumBrowserKind.Edge;
        }

        if (!Enum.IsDefined(CarouselMode))
        {
            CarouselMode = AiQuotaCarouselMode.OnLatestRefresh;
        }

        if (!Enum.IsDefined(FixedCarouselProvider))
        {
            FixedCarouselProvider = AiQuotaProviderKind.GeminiWeb;
        }

        UserDataDirectory = string.IsNullOrWhiteSpace(UserDataDirectory) ? string.Empty : UserDataDirectory.Trim();
        RefreshIntervalMinutes = Math.Clamp(
            RefreshIntervalMinutes,
            MinRefreshIntervalMinutes,
            MaxRefreshIntervalMinutes);
        StaggeredPollIntervalMinutes = Math.Clamp(
            StaggeredPollIntervalMinutes,
            MinStaggeredPollIntervalMinutes,
            MaxStaggeredPollIntervalMinutes);
        CarouselIntervalSeconds = Math.Clamp(
            CarouselIntervalSeconds,
            MinCarouselIntervalSeconds,
            MaxCarouselIntervalSeconds);
    }
}
