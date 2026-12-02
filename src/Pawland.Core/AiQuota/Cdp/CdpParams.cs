using System.Buffers;
using System.Text;
using System.Text.Json;

namespace Pawland.Core.AiQuota.Cdp;

/// <summary>
/// 用 <see cref="Utf8JsonWriter"/> 拼装 CDP 指令参数，避免反射序列化，
/// 也不会把外部字符串拼进 JSON 导致转义漏洞。
/// </summary>
internal static class CdpParams
{
    /// <summary>构造 <c>Target.attachToTarget</c> 的参数。</summary>
    /// <param name="targetId">目标标识。</param>
    /// <returns>参数 JSON 文本。</returns>
    internal static string AttachToTarget(string targetId) => Build(writer =>
    {
        writer.WriteString("targetId", targetId);
        writer.WriteBoolean("flatten", true);
    });

    /// <summary>构造 <c>Target.detachFromTarget</c> 的参数。</summary>
    /// <param name="sessionId">会话标识。</param>
    /// <returns>参数 JSON 文本。</returns>
    internal static string DetachFromTarget(string sessionId) => Build(writer =>
    {
        writer.WriteString("sessionId", sessionId);
    });

    /// <summary>构造 <c>Network.getCookies</c> 的参数。</summary>
    /// <param name="urls">限定地址；为空时不写 <c>urls</c>，表示读取会话内全部 Cookie。</param>
    /// <returns>参数 JSON 文本。</returns>
    internal static string GetCookies(IReadOnlyList<string>? urls) => Build(writer =>
    {
        if (urls is null || urls.Count == 0)
        {
            return;
        }

        writer.WriteStartArray("urls");
        foreach (string url in urls)
        {
            writer.WriteStringValue(url);
        }

        writer.WriteEndArray();
    });

    /// <summary>构造只读、按值返回、等待 Promise 的 <c>Runtime.evaluate</c> 参数。</summary>
    /// <param name="expression">页面脚本表达式。</param>
    /// <returns>参数 JSON 文本。</returns>
    internal static string Evaluate(string expression) => Build(writer =>
    {
        writer.WriteString("expression", expression);
        writer.WriteBoolean("returnByValue", true);
        writer.WriteBoolean("awaitPromise", true);
        writer.WriteBoolean("userGesture", false);
    });

    /// <summary>按回调写入一个 JSON 对象。</summary>
    /// <param name="write">写入字段的回调。</param>
    private static string Build(Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>(256);

        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            write(writer);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
