using Pawland.Core.Capsules;

namespace Pawland.Core.Weather;

/// <summary>一次天气拉取的结果：成功带快照，失败带归类与可直接展示的中文原因。</summary>
public sealed class WeatherFetchResult
{
    private WeatherFetchResult(bool succeeded, WeatherSnapshot? snapshot, WeatherFailureKind failureKind, string? errorMessage)
    {
        Succeeded = succeeded;
        Snapshot = snapshot;
        FailureKind = failureKind;
        ErrorMessage = errorMessage;
    }

    /// <summary>是否拉取成功。</summary>
    public bool Succeeded { get; }

    /// <summary>成功时的快照；失败时为 <see langword="null"/>。</summary>
    public WeatherSnapshot? Snapshot { get; }

    /// <summary>失败归类；成功时为 <see cref="WeatherFailureKind.None"/>。</summary>
    public WeatherFailureKind FailureKind { get; }

    /// <summary>可直接展示给用户的中文失败原因；成功时为 <see langword="null"/>。</summary>
    public string? ErrorMessage { get; }

    /// <summary>
    /// 是否应当停止自动重试。凭据失效、被限流、本地配额耗尽与已熔断这几种情况
    /// 继续按间隔重试只会更快地失败，必须等用户处理或冷却结束。
    /// </summary>
    public bool PausesAutoRetry => FailureKind is WeatherFailureKind.Unauthorized
        or WeatherFailureKind.RateLimited
        or WeatherFailureKind.QuotaExceeded
        or WeatherFailureKind.Paused;

    /// <summary>构造一个成功结果。</summary>
    /// <param name="snapshot">本次拉取到的快照。</param>
    /// <returns>成功结果。</returns>
    public static WeatherFetchResult Success(WeatherSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return new WeatherFetchResult(true, snapshot, WeatherFailureKind.None, null);
    }

    /// <summary>构造一个失败结果。</summary>
    /// <param name="failureKind">失败归类，不能是 <see cref="WeatherFailureKind.None"/>。</param>
    /// <param name="errorMessage">中文失败原因。</param>
    /// <returns>失败结果。</returns>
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
