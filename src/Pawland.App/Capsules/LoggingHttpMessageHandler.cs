using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using Pawland.Core.Diagnostics;

namespace Pawland.App.Capsules;

/// <summary>
/// HTTP 调试日志装饰器：Debug 级别下为每次请求记一行方法、目标、结果与耗时。
/// </summary>
/// <remarks>
/// <para>只记协议、主机与路径，不带查询串与请求头，避免把 API Key、Cookie 或会话写入日志。</para>
/// <para>关闭 Debug 级别时直接透传，不产生额外记录。</para>
/// </remarks>
internal sealed class LoggingHttpMessageHandler : DelegatingHandler
{
    private readonly Log _log;

    /// <summary>初始化 HTTP 请求日志处理器。</summary>
    /// <param name="log">目标日志。</param>
    /// <param name="innerHandler">真正发请求的处理器，随本类一起释放。</param>
    public LoggingHttpMessageHandler(Log log, HttpMessageHandler innerHandler)
        : base(innerHandler)
    {
        ArgumentNullException.ThrowIfNull(log);

        _log = log;
    }

    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        if (!_log.IsEnabled(LogLevel.Debug))
        {
            return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }

        long started = Stopwatch.GetTimestamp();

        try
        {
            HttpResponseMessage response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);

            Write(request, string.Create(
                CultureInfo.InvariantCulture,
                $"-> {(int)response.StatusCode} · {ElapsedMilliseconds(started)} ms"));

            return response;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Write(request, string.Create(
                CultureInfo.InvariantCulture,
                $"-> {ex.GetType().Name}: {ex.Message} · {ElapsedMilliseconds(started)} ms"));

            throw;
        }
    }

    private void Write(HttpRequestMessage request, string outcome)
    {
        string target = string.Concat(request.Method.Method, " ", Describe(request.RequestUri));
        _log.Write(DateTimeOffset.Now, LogLevel.Debug, "http", string.Concat(target, " ", outcome));
    }

    /// <summary>只保留协议、主机与路径：查询串可能带凭据，不落盘。</summary>
    /// <param name="uri">请求地址，可能为 <see langword="null"/>。</param>
    private static string Describe(Uri? uri)
        => uri is null ? "(null)" : string.Concat(uri.Scheme, "://", uri.Authority, uri.AbsolutePath);

    private static long ElapsedMilliseconds(long started)
        => (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
}
