namespace Pawland.Core.AiQuota.Cdp;

/// <summary>
/// CDP 协议层错误：帧格式不合法、消息超过体积上限、连接被对端关闭等。
/// </summary>
/// <remarks>采集方一律按「本次来源失败」处理并给出中文提示，不向上抛未捕获异常。</remarks>
public class CdpProtocolException : Exception
{
    /// <summary>构造协议错误。</summary>
    /// <param name="message">中文错误说明。</param>
    public CdpProtocolException(string message)
        : base(message)
    {
    }

    /// <summary>构造带内部异常原因的协议错误。</summary>
    /// <param name="message">中文错误说明。</param>
    /// <param name="innerException">触发本次错误的底层异常。</param>
    public CdpProtocolException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// 浏览器返回的 JSON-RPC 错误响应（含 <c>error</c> 字段）。例如目标已关闭、指令不支持、
/// 会话失效等，都属于「本次采集失败」而不是程序缺陷。
/// </summary>
public sealed class CdpCommandException : CdpProtocolException
{
    /// <summary>构造指令错误。</summary>
    /// <param name="method">出错的 CDP 方法名，例如 <c>Runtime.evaluate</c>。</param>
    /// <param name="code">浏览器给出的错误码。</param>
    /// <param name="message">浏览器给出的错误描述。</param>
    /// <param name="data">错误附带的原始数据；没有时为空串。</param>
    public CdpCommandException(string method, int code, string message, string data)
        : base($"CDP 指令 {method} 失败（错误码 {code}）：{message}")
    {
        Method = method;
        Code = code;
        ErrorData = data;
    }

    /// <summary>出错的 CDP 方法名。</summary>
    public string Method { get; }

    /// <summary>浏览器给出的错误码。</summary>
    public int Code { get; }

    /// <summary>错误附带的原始数据（对应 CDP 的 <c>error.data</c>）；没有时为空串。</summary>
    public string ErrorData { get; }
}
