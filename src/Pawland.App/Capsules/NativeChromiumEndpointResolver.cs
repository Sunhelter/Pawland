using Pawland.Core.AiQuota.Cdp;
using Pawland.Core.Settings;
using Pawland.Native.Browser;

namespace Pawland.App.Capsules;

/// <summary>
/// 把 <see cref="ChromiumBrowserLocator"/> 的探测结果桥接成 Core 需要的端点解析器（ADR-0007）。
/// </summary>
/// <remarks>
/// 只做只读探测：不启动、不关闭浏览器，也不改动任何浏览器配置；配置每次解析时实时读取，
/// 设置页切换浏览器或自定义目录后无需重建实例。
/// </remarks>
internal sealed class NativeChromiumEndpointResolver : IChromiumEndpointResolver
{
    private readonly AiQuotaSettings _settings;
    private readonly ChromiumBrowserLocator _locator;

    /// <param name="settings">AI 额度配置，提供浏览器类型与自定义目录。</param>
    /// <param name="locator">端口文件定位器。</param>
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
        ChromiumDiscoveryResult discovery = _locator.Locate(_settings.Browser, _settings.UserDataDirectory);

        return discovery.IsFound && discovery.Endpoint is ChromiumDebugEndpoint endpoint
            ? ChromiumEndpointResult.Found(endpoint.WebSocketUri)
            : ChromiumEndpointResult.Failure(discovery.Message);
    }
}
