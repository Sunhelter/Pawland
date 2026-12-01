using System.Globalization;
using System.Text.Json;
using Pawland.Core.Capsules;
using Pawland.Core.Security;
using Pawland.Core.Settings;

namespace Pawland.Core.Weather;

/// <summary>
/// 和风天气实现（ADR-0007，自备 Key）。API Key 只从 <see cref="ISecretStore"/> 读取，
/// 通过请求头传递而不拼进 URL；每次出站请求先过 <see cref="MonthlyQuotaTracker"/>。
/// </summary>
/// <remarks>
/// <para>遇到 401/403 或 429 时置位熔断，冷却期内不再发请求，只返回带明确原因的结果；
/// 本地配额用尽则熔断到下月 1 日。熔断状态不落盘，重启后重新判断即可。</para>
/// <para>逐日预报按「地点 + 日期」在内存里复用，稳态下每次刷新只发一次实况请求，
/// 与 ADR-0007「实况与逐日预报分层缓存」的要求一致；预报请求偶发失败时保留已拿到的实况。</para>
/// </remarks>
public sealed class QWeatherProvider : IWeatherProvider
{
    /// <summary>API Key 的请求头名，避免把 Key 写进 URL 被日志或代理记录。</summary>
    public const string ApiKeyHeaderName = "X-QW-Api-Key";

    /// <summary>实况接口的路径片段。</summary>
    public const string NowSegment = "now";

    /// <summary>逐日预报接口的路径片段。</summary>
    public const string ForecastSegment = "3d";

    /// <summary>凭据被拒后的熔断时长。</summary>
    public static readonly TimeSpan UnauthorizedPause = TimeSpan.FromHours(1);

    /// <summary>被限流且服务端未给出有效 Retry-After 时的默认熔断时长。</summary>
    public static readonly TimeSpan DefaultRateLimitPause = TimeSpan.FromHours(1);

    private readonly Lock _stateGate = new();
    private readonly HttpClient _httpClient;
    private readonly ISecretStore _secretStore;
    private readonly MonthlyQuotaTracker _quotaTracker;
    private readonly Func<DateTimeOffset> _clock;
    private readonly string _host;

    private DateTimeOffset? _pausedUntil;
    private string? _dailyCacheKey;
    private string? _dailyCacheBody;

    /// <param name="httpClient">注入的 HTTP 客户端，本类不负责释放。</param>
    /// <param name="secretStore">凭据存储，API Key 取自 <see cref="SecretSlots.QWeatherKey"/>。</param>
    /// <param name="quotaTracker">月度请求计数保护器。</param>
    /// <param name="host">官方专属 Host，可带 <c>https://</c> 前缀，构造时会被标准化。</param>
    /// <param name="clock">取当前时间的委托，便于测试熔断与冷却。</param>
    /// <exception cref="ArgumentException"><paramref name="host"/> 不是官方 <c>*.qweatherapi.com</c> 主机。</exception>
    public QWeatherProvider(
        HttpClient httpClient,
        ISecretStore secretStore,
        MonthlyQuotaTracker quotaTracker,
        string host,
        Func<DateTimeOffset>? clock = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(secretStore);
        ArgumentNullException.ThrowIfNull(quotaTracker);

        if (!QWeatherHostValidator.TryNormalize(host, out string normalizedHost))
        {
            throw new ArgumentException(
                "和风天气 Host 必须是官方分配的 *.qweatherapi.com 域名，可带 https:// 前缀，不能带路径、端口或查询参数。",
                nameof(host));
        }

        _httpClient = httpClient;
        _secretStore = secretStore;
        _quotaTracker = quotaTracker;
        _host = normalizedHost;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    /// <inheritdoc />
    public WeatherProviderKind Kind => WeatherProviderKind.QWeather;

    /// <inheritdoc />
    public bool IsPaused => PausedUntil is not null;

    /// <inheritdoc />
    public DateTimeOffset? PausedUntil
    {
        get
        {
            lock (_stateGate)
            {
                if (_pausedUntil is not DateTimeOffset until || _clock() >= until)
                {
                    return null;
                }

                return until;
            }
        }
    }

    /// <inheritdoc />
    public async Task<WeatherFetchResult> FetchAsync(
        WeatherLocation location,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(location);

        if (PausedUntil is DateTimeOffset pausedUntil)
        {
            return WeatherFetchResult.Failure(WeatherFailureKind.Paused, FormatPauseMessage(pausedUntil));
        }

        string? apiKey = _secretStore.ReadString(SecretSlots.QWeatherKey);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return WeatherFetchResult.Failure(
                WeatherFailureKind.MissingCredential,
                "未配置和风天气 API Key，请在设置中填写后重试，或改用 Open-Meteo。");
        }

        (string? nowBody, WeatherFetchResult? nowFailure) = await SendRequestAsync(
            NowSegment,
            location,
            apiKey,
            cancellationToken).ConfigureAwait(false);

        if (nowFailure is not null)
        {
            return nowFailure;
        }

        string dailyCacheKey = BuildDailyCacheKey(location);
        string? dailyBody = ReadCachedDaily(dailyCacheKey);

        if (dailyBody is null)
        {
            (string? fetchedBody, WeatherFetchResult? dailyFailure) = await SendRequestAsync(
                ForecastSegment,
                location,
                apiKey,
                cancellationToken).ConfigureAwait(false);

            if (fetchedBody is not null)
            {
                dailyBody = fetchedBody;
                StoreDaily(dailyCacheKey, fetchedBody);
            }
            else if (dailyFailure is not null && !CanDegrade(dailyFailure.FailureKind))
            {
                // 鉴权、限流、配额这类失败会同时影响实况，直接返回；网络类失败则保留实况数据。
                return dailyFailure;
            }
        }

        try
        {
            using JsonDocument nowDocument = JsonDocument.Parse(nowBody ?? string.Empty);

            WeatherSnapshot? snapshot;
            if (dailyBody is null)
            {
                snapshot = Parse(nowDocument.RootElement, null, location, _clock());
            }
            else
            {
                using JsonDocument dailyDocument = JsonDocument.Parse(dailyBody);
                snapshot = Parse(nowDocument.RootElement, dailyDocument.RootElement, location, _clock());
            }

            if (snapshot is null)
            {
                return WeatherFetchResult.Failure(WeatherFailureKind.InvalidResponse, "和风天气返回的数据不完整。");
            }

            ClearPause();
            return WeatherFetchResult.Success(snapshot);
        }
        catch (JsonException)
        {
            return WeatherFetchResult.Failure(WeatherFailureKind.InvalidResponse, "和风天气返回的数据无法解析。");
        }
    }

    /// <summary>发一次带配额计数的请求，并把 HTTP 层与业务层错误翻译成中文结果。</summary>
    /// <param name="segment">接口路径片段，见 <see cref="NowSegment"/> 与 <see cref="ForecastSegment"/>。</param>
    /// <param name="location">目标位置。</param>
    /// <param name="apiKey">明文 API Key。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>成功时给出正文，失败时给出可直接返回的结果。</returns>
    private async Task<(string? Body, WeatherFetchResult? Failure)> SendRequestAsync(
        string segment,
        WeatherLocation location,
        string apiKey,
        CancellationToken cancellationToken)
    {
        if (!_quotaTracker.TryConsume())
        {
            Pause(StartOfNextMonth());
            return (null, WeatherFetchResult.Failure(
                WeatherFailureKind.QuotaExceeded,
                "和风天气本月请求次数已达上限，已停止自动刷新；可下月恢复，或改用 Open-Meteo。"));
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, BuildUri(segment, location));
        request.Headers.TryAddWithoutValidation(ApiKeyHeaderName, apiKey);

        HttpOutcome outcome = await WeatherHttp.SendAsync(_httpClient, request, cancellationToken).ConfigureAwait(false);
        if (!outcome.IsSuccess)
        {
            return (null, MapHttpFailure(outcome));
        }

        string? code = ReadCode(outcome.Body);
        if (!string.Equals(code, "200", StringComparison.Ordinal))
        {
            return (null, MapApiCode(code));
        }

        return (outcome.Body, null);
    }

    /// <summary>把 HTTP 层失败翻译成结果，必要时置位熔断。</summary>
    /// <param name="outcome">本次 HTTP 往返结果。</param>
    private WeatherFetchResult MapHttpFailure(HttpOutcome outcome)
    {
        switch (outcome.FailureKind)
        {
            case WeatherFailureKind.Unauthorized:
                Pause(_clock() + UnauthorizedPause);
                return WeatherFetchResult.Failure(
                    WeatherFailureKind.Unauthorized,
                    "和风天气拒绝了访问，请确认 API Key 与专属 Host 匹配。已暂停自动刷新。");

            case WeatherFailureKind.RateLimited:
                Pause(ResolveRateLimitResume(outcome));
                return WeatherFetchResult.Failure(
                    WeatherFailureKind.RateLimited,
                    "和风天气请求过于频繁，已暂停自动刷新，请稍后手动重试。");

            default:
                return WeatherFetchResult.Failure(
                    outcome.FailureKind,
                    outcome.ErrorMessage ?? "和风天气请求失败，请稍后重试。");
        }
    }

    /// <summary>把和风业务码翻译成结果，必要时置位熔断。</summary>
    /// <param name="code">响应里的 <c>code</c> 字段。</param>
    private WeatherFetchResult MapApiCode(string? code)
    {
        switch (code)
        {
            case "401":
            case "403":
                Pause(_clock() + UnauthorizedPause);
                return WeatherFetchResult.Failure(
                    WeatherFailureKind.Unauthorized,
                    "和风天气返回鉴权失败，请检查 API Key 是否有效、是否与专属 Host 匹配。已暂停自动刷新。");

            case "402":
                Pause(StartOfNextMonth());
                return WeatherFetchResult.Failure(
                    WeatherFailureKind.QuotaExceeded,
                    "和风天气账户调用次数或余额已用尽，已停止自动刷新，请充值或改用 Open-Meteo。");

            case "429":
                Pause(_clock() + DefaultRateLimitPause);
                return WeatherFetchResult.Failure(
                    WeatherFailureKind.RateLimited,
                    "和风天气触发频率限制，已暂停自动刷新，请稍后手动重试。");

            case null:
                return WeatherFetchResult.Failure(WeatherFailureKind.InvalidResponse, "和风天气返回的数据缺少状态码。");

            default:
                return WeatherFetchResult.Failure(
                    WeatherFailureKind.InvalidResponse,
                    string.Create(CultureInfo.InvariantCulture, $"和风天气返回错误码 {code}，请稍后重试。"));
        }
    }

    /// <summary>
    /// 计算限流后的恢复时刻：优先用 Retry-After 秒数，其次用 HTTP-date，
    /// 两种都缺失或已过期时退回默认冷却，避免 <c>Retry-After: 0</c> 让熔断形同虚设。
    /// </summary>
    /// <param name="outcome">本次 HTTP 往返结果。</param>
    private DateTimeOffset ResolveRateLimitResume(HttpOutcome outcome)
    {
        DateTimeOffset now = _clock();

        if (outcome.RetryAfter is TimeSpan delta && delta > TimeSpan.Zero)
        {
            return now + delta;
        }

        if (outcome.RetryAfterDate is DateTimeOffset date && date > now)
        {
            return date;
        }

        return now + DefaultRateLimitPause;
    }

    /// <summary>读取响应里的业务状态码。</summary>
    /// <param name="body">响应正文。</param>
    /// <returns>状态码字符串；正文不是合法 JSON 或没有该字段时为 <see langword="null"/>。</returns>
    private static string? ReadCode(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("code", out JsonElement element)
                && element.ValueKind == JsonValueKind.String
                ? element.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>解析实况与逐日预报。</summary>
    /// <param name="nowRoot">实况响应根对象。</param>
    /// <param name="dailyRoot">逐日预报响应根对象；没有可用预报时为 <see langword="null"/>。</param>
    /// <param name="location">本次请求的位置，用于补齐城市名。</param>
    /// <param name="fetchedAt">拉取时间。</param>
    /// <returns>快照；缺少实况温度这类必要字段时返回 <see langword="null"/>。</returns>
    private static WeatherSnapshot? Parse(
        JsonElement nowRoot,
        JsonElement? dailyRoot,
        WeatherLocation location,
        DateTimeOffset fetchedAt)
    {
        if (nowRoot.ValueKind != JsonValueKind.Object
            || !nowRoot.TryGetProperty("now", out JsonElement now)
            || !WeatherJson.TryReadNumber(now, "temp", out double temperature))
        {
            return null;
        }

        int icon = WeatherJson.TryReadNumber(now, "icon", out double rawIcon)
            ? (int)Math.Round(rawIcon, MidpointRounding.AwayFromZero)
            : -1;

        WeatherCondition condition = QWeatherIcon.ToCondition(icon);
        string text = WeatherJson.ReadString(now, "text");

        var snapshot = new WeatherSnapshot
        {
            Provider = WeatherProviderKind.QWeather,
            CityName = location.Name,
            TemperatureCelsius = temperature,
            Condition = condition,
            ConditionText = string.IsNullOrWhiteSpace(text)
                ? WeatherConditionText.ToDisplayText(condition)
                : text,
            FetchedAt = fetchedAt,
        };

        double? windDirection = WeatherJson.ReadNumberOrNull(now, "wind360");
        snapshot.WindDirectionDegrees = windDirection;
        snapshot.WindDirectionText = windDirection is double degrees
            ? WindDirection.ToText(degrees)
            : WeatherJson.ReadString(now, "windDir");
        snapshot.WindSpeedKilometersPerHour = WeatherJson.ReadNumberOrNull(now, "windSpeed");

        if (dailyRoot is JsonElement dailyRootValue
            && dailyRootValue.ValueKind == JsonValueKind.Object
            && dailyRootValue.TryGetProperty("daily", out JsonElement daily)
            && daily.ValueKind == JsonValueKind.Array
            && daily.GetArrayLength() > 0)
        {
            // 和风天气的 3d 接口第一项就是今天。
            JsonElement today = daily[0];
            snapshot.TodayHighCelsius = WeatherJson.ReadNumberOrNull(today, "tempMax");
            snapshot.TodayLowCelsius = WeatherJson.ReadNumberOrNull(today, "tempMin");
            snapshot.PrecipitationMillimeters = WeatherJson.ReadNumberOrNull(today, "precip");
        }

        return snapshot;
    }

    /// <summary>拼装请求地址，Key 只放请求头。</summary>
    /// <param name="segment">接口路径片段。</param>
    /// <param name="location">目标位置。</param>
    private Uri BuildUri(string segment, WeatherLocation location)
    {
        // 和风天气的位置参数是「经度,纬度」，官方建议保留两位小数。
        string url = string.Create(
            CultureInfo.InvariantCulture,
            $"https://{_host}/v7/weather/{segment}?location={location.Longitude:F2},{location.Latitude:F2}&lang=zh");

        return new Uri(url);
    }

    /// <summary>逐日预报的缓存键：同一地点同一天复用，跨天自动失效。</summary>
    /// <param name="location">目标位置。</param>
    private string BuildDailyCacheKey(WeatherLocation location)
        => string.Create(
            CultureInfo.InvariantCulture,
            $"{location.Latitude:F4},{location.Longitude:F4},{_clock():yyyy-MM-dd}");

    /// <summary>取当天缓存的逐日预报正文。</summary>
    /// <param name="key">缓存键。</param>
    /// <returns>缓存的正文；没有命中时为 <see langword="null"/>。</returns>
    private string? ReadCachedDaily(string key)
    {
        lock (_stateGate)
        {
            return string.Equals(_dailyCacheKey, key, StringComparison.Ordinal) ? _dailyCacheBody : null;
        }
    }

    /// <summary>缓存当天拿到的逐日预报正文。</summary>
    /// <param name="key">缓存键。</param>
    /// <param name="body">响应正文。</param>
    private void StoreDaily(string key, string body)
    {
        lock (_stateGate)
        {
            _dailyCacheKey = key;
            _dailyCacheBody = body;
        }
    }

    /// <summary>判断预报请求的失败是否能在缺少高低温的情况下继续展示实况。</summary>
    /// <param name="failureKind">失败归类。</param>
    private static bool CanDegrade(WeatherFailureKind failureKind)
        => failureKind is WeatherFailureKind.Network
            or WeatherFailureKind.Timeout
            or WeatherFailureKind.InvalidResponse;

    /// <summary>置位熔断。</summary>
    /// <param name="until">熔断结束时刻。</param>
    private void Pause(DateTimeOffset until)
    {
        lock (_stateGate)
        {
            _pausedUntil = until;
        }
    }

    /// <summary>解除熔断。</summary>
    private void ClearPause()
    {
        lock (_stateGate)
        {
            _pausedUntil = null;
        }
    }

    /// <summary>计算下月 1 日零点，用于配额耗尽后的冷却。</summary>
    private DateTimeOffset StartOfNextMonth()
    {
        DateTimeOffset now = _clock();
        var firstOfMonth = new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, now.Offset);
        return firstOfMonth.AddMonths(1);
    }

    /// <summary>生成熔断提示文案。</summary>
    /// <param name="pausedUntil">熔断结束时刻。</param>
    private static string FormatPauseMessage(DateTimeOffset pausedUntil)
        => string.Create(
            CultureInfo.InvariantCulture,
            $"和风天气已暂停自动刷新，{pausedUntil:MM-dd HH:mm} 后恢复；也可立即改用 Open-Meteo。");
}
