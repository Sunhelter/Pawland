using System.IO;
using Pawland.Core.AiQuota.Cdp;
using Pawland.Core.Settings;
using Pawland.Native.Browser;

namespace Pawland.App.Capsules;

/// <summary>
/// 把 <see cref="ChromiumBrowserLocator"/> 桥接成 Core 侧的 <see cref="IChromiumEndpointResolver"/>（ADR-0007）。
/// </summary>
/// <remarks>
/// 只读探测：不启动、不关闭浏览器，也不改任何浏览器配置。端点始终是本机回环的 <c>ws</c> 地址，
/// 由 <see cref="ChromiumDebugEndpoint.WebSocketUri"/> 统一拼装，避免这里再手写一遍地址格式。
/// </remarks>
internal sealed class NativeChromiumEndpointResolver : IChromiumEndpointResolver
{
    private readonly AiQuotaSettings _settings;
    private readonly ChromiumBrowserLocator _locator;

    /// <param name="settings">AI 额度配置，浏览器类型与自定义目录实时取值，设置改完立即生效。</param>
    /// <param name="locator">浏览器端口定位器。</param>
    public NativeChromiumEndpointResolver(AiQuotaSettings settings, ChromiumBrowserLocator locator)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(locator);

        _settings = settings;
        _locator = locator;
    }

    /// <inheritdoc />
    public ChromiumEndpointResult Resolve()
    {
        ChromiumDiscoveryResult? discovery = Probe();

        if (discovery is null)
        {
            return ChromiumEndpointResult.Failure("探测浏览器远程调试端口时出错，请确认浏览器仍在运行后重试。");
        }

        return discovery.Endpoint is ChromiumDebugEndpoint endpoint
            ? ChromiumEndpointResult.Found(endpoint.WebSocketUri)
            : ChromiumEndpointResult.Failure(discovery.Message);
    }

    /// <summary>探测一次端口文件，供设置页的「测试连接」展示中文引导。</summary>
    /// <returns>探测结果；读取过程中出现异常时返回 <see langword="null"/>，由调用方给通用提示。</returns>
    public ChromiumDiscoveryResult? Probe()
    {
        try
        {
            return _locator.Locate(_settings.Browser, _settings.UserDataDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        {
            // 定位器内部已处理端口文件的常见错误，这里兜住路径非法等边界情况。
            return null;
        }
    }
}
