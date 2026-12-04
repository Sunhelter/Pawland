namespace Pawland.Core.Capsules;

/// <summary>AI 额度来源（ADR-0008）。四个网页源由篡改猴脚本推送，OpenCode Go 由应用直连接口。</summary>
public enum AiQuotaProviderKind
{
    /// <summary>Gemini Web 用量页。</summary>
    GeminiWeb = 0,

    /// <summary>WorkBuddy 套餐与用量页。</summary>
    WorkBuddy = 1,

    /// <summary>OpenCode Go 控制台。</summary>
    OpenCodeGo = 2,

    /// <summary>Antigravity Web 的 Models &amp; Usage 面板。</summary>
    AntigravityWeb = 3,

    /// <summary>DeepSeek Web 的用量页（账户余额与时段用量，由篡改猴脚本同步）。</summary>
    DeepSeekWeb = 4,
}
