using System.Globalization;
using System.Net;
using System.Net.Http.Headers;

namespace Pawland.Core.Weather;

/// <summary>天气服务共用的 HTTP 发送与失败归类，避免每个数据源重复一遍异常映射。</summary>
internal static class WeatherHttp
{
    /// <summary>发送请求并读取响应正文。</summary>
    /// <param name="client">注入的 <see cref="HttpClient"/>，本方法不负责释放。</param>
    /// <param name="request">已构造好的请求，由调用方释放。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>成功时带正文，失败时带归类与中文原因。</returns>
    internal static async Task<HttpOutcome> SendAsync(
        HttpClient client,
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        try
        {
            using HttpResponseMessage response = await client
                .SendAsync(request, cancellationToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return FromStatus(response);
            }

            string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return new HttpOutcome(true, (int)response.StatusCode, body, WeatherFailureKind.None, null, null, null);
        }
        catch (HttpRequestException)
        {
            return new HttpOutcome(
                false,
                0,
                null,
                WeatherFailureKind.Network,
                "无法连接天气服务，请检查网络后重试。",
                null,
                null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // 调用方没取消却抛了取消异常，只可能是 HttpClient.Timeout 触发的。
            return new HttpOutcome(
                false,
                0,
                null,
                WeatherFailureKind.Timeout,
                "请求天气数据超时，请检查网络后重试。",
                null,
                null);
        }
    }

    /// <summary>把非成功状态码映射成失败归类。</summary>
    /// <param name="response">服务端响应。</param>
    private static HttpOutcome FromStatus(HttpResponseMessage response)
    {
        int status = (int)response.StatusCode;

        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            return new HttpOutcome(
                false,
                status,
                null,
                WeatherFailureKind.Unauthorized,
                "天气服务拒绝了访问，请检查凭据后重试。",
                null,
                null);
        }

        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            // Retry-After 可能是秒数，也可能是 HTTP-date，两种都原样带出去交给调用方按时钟换算。
            RetryConditionHeaderValue? retryAfter = response.Headers.RetryAfter;

            return new HttpOutcome(
                false,
                status,
                null,
                WeatherFailureKind.RateLimited,
                "天气服务请求过于频繁，已暂停自动刷新。",
                retryAfter?.Delta,
                retryAfter?.Date);
        }

        return new HttpOutcome(
            false,
            status,
            null,
            WeatherFailureKind.Network,
            string.Create(CultureInfo.InvariantCulture, $"天气服务返回了 HTTP {status}，请稍后重试。"),
            null,
            null);
    }
}

/// <summary>一次 HTTP 往返的结果。</summary>
/// <param name="IsSuccess">HTTP 状态码是否在 2xx。</param>
/// <param name="StatusCode">HTTP 状态码，未拿到响应时为 0。</param>
/// <param name="Body">响应正文，失败时为 <see langword="null"/>。</param>
/// <param name="FailureKind">失败归类，成功时为 <see cref="WeatherFailureKind.None"/>。</param>
/// <param name="ErrorMessage">中文失败原因，成功时为 <see langword="null"/>。</param>
/// <param name="RetryAfter">服务端以秒数形式给出的重试间隔。</param>
/// <param name="RetryAfterDate">服务端以 HTTP-date 形式给出的重试时刻。</param>
internal readonly record struct HttpOutcome(
    bool IsSuccess,
    int StatusCode,
    string? Body,
    WeatherFailureKind FailureKind,
    string? ErrorMessage,
    TimeSpan? RetryAfter,
    DateTimeOffset? RetryAfterDate);
