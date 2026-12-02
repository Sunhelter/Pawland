using Pawland.Core.Settings;

namespace Pawland.Native.Browser;

/// <summary>
/// 一次 Chromium 远程调试探测的结果（ADR-0007）。无论成功还是失败都带清晰的中文提示，
/// 调用方可以直接展示，不需要再翻译状态码。
/// </summary>
public sealed class ChromiumDiscoveryResult
{
    private ChromiumDiscoveryResult(
        ChromiumDiscoveryStatus status,
        ChromiumDebugEndpoint? endpoint,
        string message,
        string[] checkedPaths)
    {
        Status = status;
        Endpoint = endpoint;
        Message = message;
        CheckedPaths = checkedPaths;
    }

    /// <summary>探测状态。</summary>
    public ChromiumDiscoveryStatus Status { get; }

    /// <summary>找到的调试端点；仅 <see cref="ChromiumDiscoveryStatus.Found"/> 时非空。</summary>
    public ChromiumDebugEndpoint? Endpoint { get; }

    /// <summary>面向用户的中文提示；成功时说明连接的是哪个浏览器。</summary>
    public string Message { get; }

    /// <summary>本次实际检查过的 <c>DevToolsActivePort</c> 路径，按优先级排列，便于排查配置问题。</summary>
    public IReadOnlyList<string> CheckedPaths { get; }

    /// <summary>是否已找到可用的调试端点。</summary>
    public bool IsFound => Status == ChromiumDiscoveryStatus.Found;

    /// <summary>构造成功结果。</summary>
    /// <param name="endpoint">命中的调试端点。</param>
    /// <param name="checkedPaths">已检查的候选路径。</param>
    internal static ChromiumDiscoveryResult Found(ChromiumDebugEndpoint endpoint, string[] checkedPaths)
    {
        string browserName = endpoint.Browser switch
        {
            ChromiumBrowserKind.Chrome => "Google Chrome",
            ChromiumBrowserKind.Custom => "自定义 Chromium 浏览器",
            _ => "Microsoft Edge",
        };

        return new ChromiumDiscoveryResult(
            ChromiumDiscoveryStatus.Found,
            endpoint,
            $"已发现 {browserName} 的远程调试端口 {endpoint.Port}。",
            checkedPaths);
    }

    /// <summary>构造「没有端口文件」结果。</summary>
    /// <param name="message">中文指引。</param>
    /// <param name="checkedPaths">已检查的候选路径。</param>
    internal static ChromiumDiscoveryResult PortFileMissing(string message, string[] checkedPaths)
    {
        return new ChromiumDiscoveryResult(ChromiumDiscoveryStatus.PortFileMissing, null, message, checkedPaths);
    }

    /// <summary>构造「端口文件内容无效」结果。</summary>
    /// <param name="message">中文指引。</param>
    /// <param name="checkedPaths">已检查的候选路径。</param>
    internal static ChromiumDiscoveryResult InvalidPortFile(string message, string[] checkedPaths)
    {
        return new ChromiumDiscoveryResult(ChromiumDiscoveryStatus.InvalidPortFile, null, message, checkedPaths);
    }

    /// <summary>构造「自定义目录不可用」结果。</summary>
    /// <param name="message">中文指引。</param>
    /// <param name="checkedPaths">已检查的候选路径。</param>
    internal static ChromiumDiscoveryResult CustomDirectoryUnavailable(string message, string[] checkedPaths)
    {
        return new ChromiumDiscoveryResult(ChromiumDiscoveryStatus.CustomDirectoryUnavailable, null, message, checkedPaths);
    }

    /// <summary>构造「端口文件无法读取」结果。</summary>
    /// <param name="message">中文指引。</param>
    /// <param name="checkedPaths">已检查的候选路径。</param>
    internal static ChromiumDiscoveryResult PortFileUnreadable(string message, string[] checkedPaths)
    {
        return new ChromiumDiscoveryResult(ChromiumDiscoveryStatus.PortFileUnreadable, null, message, checkedPaths);
    }
}
