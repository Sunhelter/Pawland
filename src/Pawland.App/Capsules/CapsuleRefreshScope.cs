namespace Pawland.App.Capsules;

/// <summary>
/// 设置变更后需要立即刷新的胶囊范围。
/// </summary>
/// <remarks>
/// 设置页每改一项都会落盘并通知组合根，但「改天气间隔」不该顺带连一次浏览器：
/// 只有确实影响某个胶囊的改动才刷新它，这也是默认关闭后避免误触采集的关键。
/// </remarks>
[Flags]
internal enum CapsuleRefreshScope
{
    /// <summary>只落盘，不触发刷新（例如关闭窗口时的补存）。</summary>
    None = 0,

    /// <summary>刷新天气胶囊。</summary>
    Weather = 1,

    /// <summary>刷新 AI 额度胶囊。</summary>
    AiQuota = 2,

    /// <summary>两个胶囊都刷新。</summary>
    All = Weather | AiQuota,
}
