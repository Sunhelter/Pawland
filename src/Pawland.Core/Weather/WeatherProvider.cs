using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Pawland.Core.Capsules;
using Pawland.Core.Settings;

namespace Pawland.Core.Weather;

/// <summary>天气请求失败归类，决定上层退避、暂停或提示改配置。</summary>
public enum WeatherFailureKind
{
    None = 0,
    Network = 1,
    Timeout = 2,
    InvalidResponse = 3,
    MissingCredential = 4,
    Unauthorized = 5,
    RateLimited = 6,
    QuotaExceeded = 7,
    Paused = 8,
    LocationUnavailable = 9,
}

/// <summary>一次天气拉取结果：成功带快照，失败带归类与中文原因。</summary>
public sealed class WeatherFetchResult
{
    private WeatherFetchResult(bool succeeded, WeatherSnapshot? snapshot, WeatherFailureKind failureKind, string? errorMessage)
    {
        Succeeded = succeeded;
        Snapshot = snapshot;
        FailureKind = failureKind;
        ErrorMessage = errorMessage;
    }

    public bool Succeeded { get; }
    public WeatherSnapshot? Snapshot { get; }
    public WeatherFailureKind FailureKind { get; }
    public string? ErrorMessage { get; }

    /// <summary>凭据失效、限流、配额耗尽或已熔断时暂停自动重试，避免无效请求。</summary>
    public bool PausesAutoRetry => FailureKind is WeatherFailureKind.Unauthorized
        or WeatherFailureKind.RateLimited
        or WeatherFailureKind.QuotaExceeded
        or WeatherFailureKind.Paused;

    public static WeatherFetchResult Success(WeatherSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return new WeatherFetchResult(true, snapshot, WeatherFailureKind.None, null);
    }

    public static WeatherFetchResult Failure(WeatherFailureKind failureKind, string errorMessage)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(errorMessage);

        if (failureKind == WeatherFailureKind.None)
        {
            throw new ArgumentOutOfRangeException(nameof(failureKind), failureKind, "失败结果必须给出具体归类。");
        }

        return new WeatherFetchResult(false, null, failureKind, errorMessage);
    }
}

/// <summary>天气数据源契约（ADR-0007）：所有网络、解析与限流错误须收敛为 <see cref="WeatherFetchResult"/>。</summary>
public interface IWeatherProvider
{
    WeatherProviderKind Kind { get; }
    bool IsPaused { get; }
    DateTimeOffset? PausedUntil { get; }

    Task<WeatherFetchResult> FetchAsync(WeatherLocation location, CancellationToken cancellationToken = default);
}

/// <summary>天气服务共用 HTTP 发送与状态码归类。</summary>
internal static class WeatherHttp
{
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

            string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return response.IsSuccessStatusCode
                ? new HttpOutcome(true, (int)response.StatusCode, body, WeatherFailureKind.None, null, null, null)
                : FromStatus(response, body);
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
            // 调用方未取消时抛出该异常仅可能源于 HttpClient.Timeout。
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

    private static HttpOutcome FromStatus(HttpResponseMessage response, string? body)
    {
        int status = (int)response.StatusCode;

        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            return new HttpOutcome(
                false,
                status,
                body,
                WeatherFailureKind.Unauthorized,
                "天气服务拒绝了访问，请检查凭据后重试。",
                null,
                null);
        }

        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            RetryConditionHeaderValue? retryAfter = response.Headers.RetryAfter;

            return new HttpOutcome(
                false,
                status,
                body,
                WeatherFailureKind.RateLimited,
                "天气服务请求过于频繁，已暂停自动刷新。",
                retryAfter?.Delta,
                retryAfter?.Date);
        }

        return new HttpOutcome(
            false,
            status,
            body,
            WeatherFailureKind.Network,
            string.Create(CultureInfo.InvariantCulture, $"天气服务返回 HTTP {status}，请稍后重试。"),
            null,
            null);
    }
}

internal readonly record struct HttpOutcome(
    bool IsSuccess,
    int StatusCode,
    string? Body,
    WeatherFailureKind FailureKind,
    string? ErrorMessage,
    TimeSpan? RetryAfter,
    DateTimeOffset? RetryAfterDate);

/// <summary>天气响应 JSON 取值助手：兼容数字与数字字符串并拒绝非有限值。</summary>
internal static class WeatherJson
{
    internal static bool TryReadNumber(JsonElement parent, string propertyName, out double value)
    {
        value = 0.0;

        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(propertyName, out JsonElement element))
        {
            return false;
        }

        string? raw = element.ValueKind switch
        {
            JsonValueKind.Number => element.GetRawText(),
            JsonValueKind.String => element.GetString(),
            _ => null,
        };

        return raw is not null
            && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && double.IsFinite(value);
    }

    internal static double? ReadNumberOrNull(JsonElement parent, string propertyName)
        => TryReadNumber(parent, propertyName, out double value) ? value : null;

    internal static string ReadString(JsonElement parent, string propertyName)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(propertyName, out JsonElement element))
        {
            return string.Empty;
        }

        return element.ValueKind == JsonValueKind.String ? element.GetString() ?? string.Empty : string.Empty;
    }

    internal static double? ClampPercent(double? value)
        => value is double percent && double.IsFinite(percent) ? Math.Clamp(percent, 0.0, 100.0) : null;

    internal static double? ReadDailyValue(JsonElement daily, string propertyName, int index)
    {
        if (daily.ValueKind != JsonValueKind.Object
            || !daily.TryGetProperty(propertyName, out JsonElement array)
            || array.ValueKind != JsonValueKind.Array
            || index < 0
            || index >= array.GetArrayLength())
        {
            return null;
        }

        JsonElement element = array[index];
        return element.ValueKind switch
        {
            JsonValueKind.Number when element.TryGetDouble(out double number) && double.IsFinite(number) => number,
            JsonValueKind.String when double.TryParse(
                element.GetString(),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out double parsed) && double.IsFinite(parsed) => parsed,
            _ => null,
        };
    }
}
