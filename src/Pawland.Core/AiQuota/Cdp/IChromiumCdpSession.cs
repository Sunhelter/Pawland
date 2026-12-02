namespace Pawland.Core.AiQuota.Cdp;

/// <summary>
/// 一个已附加的调试会话（<c>Target.attachToTarget</c> 的产物）。会话标识用于把后续指令
/// 路由到该标签页，所有指令都在这个标签页的上下文里执行。
/// </summary>
public interface IChromiumCdpSession
{
    /// <summary>会话标识，对应 CDP 指令里的 <c>sessionId</c>。</summary>
    string SessionId { get; }

    /// <summary>被附加的目标标识。</summary>
    string TargetId { get; }

    /// <summary>附加时该目标的地址，便于日志与错误提示。</summary>
    string Url { get; }
}

/// <summary>默认的会话实现，只承载三个标识字段。</summary>
/// <param name="SessionId">会话标识。</param>
/// <param name="TargetId">目标标识。</param>
/// <param name="Url">目标地址。</param>
public sealed record ChromiumCdpSession(string SessionId, string TargetId, string Url) : IChromiumCdpSession;
