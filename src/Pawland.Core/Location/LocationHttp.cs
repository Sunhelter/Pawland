namespace Pawland.Core.Location;

/// <summary>
/// 定位模块共用的只读 HTTP 发送：非 2xx、网络失败与超时一律返回 <see langword="null"/>，
/// 调用方只需判断是否拿到正文。
/// </summary>
/// <remarks>调用方主动取消时 <see cref="OperationCanceledException"/> 照常向外抛出，不在此吞掉。</remarks>
internal static class LocationHttp
{
    /// <summary>发送 GET 请求并读取响应正文。</summary>
    /// <param name="client">注入的 <see cref="HttpClient"/>，本方法不负责释放。</param>
    /// <param name="uri">请求地址。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>2xx 响应的正文；其他情况为 <see langword="null"/>。</returns>
    internal static async Task<string?> GetAsync(HttpClient client, Uri uri, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        return await SendAsync(client, request, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>发送请求并读取响应正文。</summary>
    /// <param name="client">注入的 <see cref="HttpClient"/>，本方法不负责释放。</param>
    /// <param name="request">已构造好的请求，由调用方释放。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>2xx 响应的正文；其他情况为 <see langword="null"/>。</returns>
    private static async Task<string?> SendAsync(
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
                return null;
            }

            return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // 调用方未主动取消却抛出取消异常时，仅可能由 HttpClient.Timeout 触发。
            return null;
        }
    }
}
