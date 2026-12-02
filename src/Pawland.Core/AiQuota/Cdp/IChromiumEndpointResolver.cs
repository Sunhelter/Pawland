namespace Pawland.Core.AiQuota.Cdp;

/// <summary>
/// 解析 Chromium 浏览器远程调试端点（ADR-0007）。实现留在宿主层，由 <c>Pawland.App</c>
/// 桥接 <c>Pawland.Native.Browser.ChromiumBrowserLocator</c>，Core 不接触文件系统与注册表。
/// </summary>
/// <remarks>
/// 解析只读：不得启动或关闭浏览器进程，也不得为了「连上」而修改任何浏览器配置。
/// </remarks>
public interface IChromiumEndpointResolver
{
    /// <summary>探测当前可用的调试端点。</summary>
    /// <returns>成功时带 WebSocket 地址；失败时带中文原因，调用方直接展示即可。</returns>
    ChromiumEndpointResult Resolve();
}
