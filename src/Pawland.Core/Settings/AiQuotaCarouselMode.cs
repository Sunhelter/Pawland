namespace Pawland.Core.Settings;

/// <summary>收起态 AI 槽位的单源轮播策略（ADR-0007）。状态机不内置定时器，由外部推进。</summary>
public enum AiQuotaCarouselMode
{
    /// <summary>某个来源完成刷新时切换到该来源，其余时间不重绘。</summary>
    OnLatestRefresh = 0,

    /// <summary>按固定间隔依次轮播已启用来源。</summary>
    Timed = 1,

    /// <summary>始终展示一个固定来源；该来源不可用时回退到其他来源。</summary>
    Fixed = 2,
}
