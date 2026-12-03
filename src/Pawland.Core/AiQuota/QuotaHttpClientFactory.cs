using System.Net.Http;

namespace Pawland.Core.AiQuota;

/// <summary>
/// 带凭据的额度请求专用 <see cref="HttpClient"/> 工厂。凡是自己往请求头里写 <c>Cookie</c>
/// 的来源（WorkBuddy、Gemini、Antigravity）都必须用这里的处理器。
/// </summary>
/// <remarks>
/// <para><c>UseCookies = false</c>：手工写的 <c>Cookie</c> 头与 <see cref="System.Net.CookieContainer"/>
/// 是两套机制，容器一旦生效就可能往里混入同名 Cookie 或把整条头覆盖掉，
/// 服务端读到的会话与浏览器不一致，表现为莫名其妙的 401。</para>
/// <para><c>AllowAutoRedirect = false</c>：携带会话凭据的请求不能被底层自动带去别的站点，
/// 是否跟随、跟到哪一跳必须由来源自己逐跳校验。</para>
/// </remarks>
public static class QuotaHttpClientFactory
{
    /// <summary>默认出站超时。</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    /// <summary>创建「手工 Cookie 头」专用的处理器。</summary>
    /// <returns>关闭 Cookie 容器与自动重定向的处理器；由调用方转交 <see cref="HttpClient"/> 或自行释放。</returns>
    public static HttpClientHandler CreateCookielessHandler() => new()
    {
        UseCookies = false,
        AllowAutoRedirect = false,

        // 浏览器一定会带 Accept-Encoding 并接受压缩响应；缺这一项时部分网关会把请求判成非浏览器流量。
        // 打开自动解压后由 .NET 自行解 gzip/deflate/br。
        AutomaticDecompression = System.Net.DecompressionMethods.All,
    };

    /// <summary>创建带凭据的额度请求客户端。</summary>
    /// <param name="timeout">出站超时，传 <see langword="null"/> 时用 <see cref="DefaultTimeout"/>。</param>
    /// <param name="decorate">可选：在原生处理器外再套一层（例如调试日志），传 <see langword="null"/> 时不套。</param>
    /// <returns>调用方负责释放的客户端。</returns>
    public static HttpClient CreateCookieClient(
        TimeSpan? timeout = null,
        Func<HttpMessageHandler, HttpMessageHandler>? decorate = null)
    {
        HttpMessageHandler handler = CreateCookielessHandler();

        return new HttpClient(decorate is null ? handler : decorate(handler))
        {
            Timeout = timeout ?? DefaultTimeout,
        };
    }
}
