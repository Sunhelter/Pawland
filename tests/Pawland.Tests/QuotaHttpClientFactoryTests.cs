using Pawland.Core.AiQuota;
using Pawland.Core.AiQuota.Providers;

namespace Pawland.Tests;

/// <summary>
/// 带凭据的额度请求客户端配置：手工写 <c>Cookie</c> 头的来源不能开 Cookie 容器，也不能自动跟随重定向。
/// </summary>
public sealed class QuotaHttpClientFactoryTests
{
    [Fact]
    public void CreateCookielessHandler_DisablesCookieContainerAndAutoRedirect()
    {
        using HttpClientHandler handler = QuotaHttpClientFactory.CreateCookielessHandler();

        // UseCookies 为 true 时容器会与手工 Cookie 头抢同一个头，可能导致整条会话被覆盖。
        Assert.False(handler.UseCookies);
        Assert.False(handler.AllowAutoRedirect);
    }

    [Fact]
    public void CreateCookieClient_UsesDefaultTimeout()
    {
        using HttpClient client = QuotaHttpClientFactory.CreateCookieClient();

        Assert.Equal(QuotaHttpClientFactory.DefaultTimeout, client.Timeout);
    }

    [Fact]
    public void CreateCookieClient_AppliesDecoratorOverCookielessHandler()
    {
        var decorator = new RecordingHandlerDecorator();

        using HttpClient client = QuotaHttpClientFactory.CreateCookieClient(TimeSpan.FromSeconds(7), decorator.Decorate);

        Assert.Equal(TimeSpan.FromSeconds(7), client.Timeout);
        Assert.Equal(1, decorator.CallCount);

        // 被套住的必须是已关闭 Cookie 容器与自动重定向的处理器。
        var inner = Assert.IsType<HttpClientHandler>(decorator.Inner);
        Assert.False(inner.UseCookies);
        Assert.False(inner.AllowAutoRedirect);
    }

    [Fact]
    public void GeminiCreateHttpClient_SharesCookielessConfiguration()
    {
        using HttpClientHandler handler = QuotaHttpClientFactory.CreateCookielessHandler();
        using HttpClient client = GeminiWebQuotaProvider.CreateHttpClient(TimeSpan.FromSeconds(5));

        Assert.Equal(TimeSpan.FromSeconds(5), client.Timeout);
        Assert.False(handler.UseCookies);
        Assert.False(handler.AllowAutoRedirect);
    }

    /// <summary>记录被套住的处理器，本身不参与请求。</summary>
    private sealed class RecordingHandlerDecorator
    {
        /// <summary>套壳次数。</summary>
        public int CallCount { get; private set; }

        /// <summary>被套住的处理器。</summary>
        public HttpMessageHandler? Inner { get; private set; }

        /// <summary>套一层透传处理器。</summary>
        /// <param name="inner">原生处理器。</param>
        public PassThroughHandler Decorate(HttpMessageHandler inner)
        {
            CallCount++;
            Inner = inner;
            return new PassThroughHandler(inner);
        }
    }

    /// <summary>原样转发的处理器，用于验证套壳顺序。</summary>
    private sealed class PassThroughHandler : DelegatingHandler
    {
        /// <param name="inner">内层处理器。</param>
        public PassThroughHandler(HttpMessageHandler inner)
            : base(inner)
        {
        }
    }
}
