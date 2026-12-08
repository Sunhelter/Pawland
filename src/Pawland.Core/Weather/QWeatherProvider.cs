using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Pawland.Core.Capsules;
using Pawland.Core.Location;
using Pawland.Core.Security;
using Pawland.Core.Settings;

namespace Pawland.Core.Weather;

/// <summary>
/// 和风天气数据源与坐标反查，
/// 错误码文档 https://dev.qweather.com/docs/resource/error-code/
/// </summary>
public sealed class QWeatherProvider : IWeatherProvider, IPlaceWeatherLocationResolver
{
    public const string ApiKeyHeaderName = "X-QW-Api-Key";
    public const string LookupPath = "/geo/v2/city/lookup";
    public const string RequiredHostSuffix = ".qweatherapi.com";
    public const int MaxHostLength = 253;
    public const int MaxHostLabelLength = 63;

    public const string MissingHostMessage = "未填写专属 Host，和风天气暂不可用，当前将回退至 Open-Meteo。";
    public const string InvalidHostMessage = "专属 Host 格式不正确：须为 *.qweatherapi.com 子域名。";

    public static readonly TimeSpan UnauthorizedPause = TimeSpan.FromHours(1);
    public static readonly TimeSpan DefaultRateLimitPause = TimeSpan.FromHours(1);

    private readonly Lock _gate = new();
    private readonly HttpClient _httpClient;
    private readonly ISecretStore _secretStore;
    private readonly Func<DateTimeOffset> _clock;
    private readonly string _host;
    private readonly string _language;

    private DateTimeOffset? _pausedUntil;
    private string? _dailyCacheKey;
    private DailySummary? _dailyCache;

    public QWeatherProvider(HttpClient httpClient, ISecretStore secretStore, string host, Func<DateTimeOffset>? clock = null, ISystemLocaleProvider? locale = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(secretStore);

        if (!TryNormalizeHost(host, out string normalizedHost))
        {
            throw new ArgumentException(
                "和风天气专属 Host 必须为 *.qweatherapi.com 子域名，可带 https:// 前缀，不可包含路径、端口或查询参数。",
                nameof(host));
        }

        _httpClient = httpClient;
        _secretStore = secretStore;
        _host = normalizedHost;
        _clock = clock ?? (() => DateTimeOffset.Now);
        _language = locale?.QWeatherLanguage is { Length: > 0 } lang ? lang : "zh";
    }

    public WeatherProviderKind Kind => WeatherProviderKind.QWeather;

    public bool IsPaused => PausedUntil is not null;

    public DateTimeOffset? PausedUntil
    {
        get
        {
            lock (_gate)
            {
                return _pausedUntil is DateTimeOffset until && _clock() < until ? until : null;
            }
        }
    }

    /// <summary>
    /// 校验并标准化专属 Host，返回小写裸域名
    /// </summary>
    public static bool TryNormalizeHost(string? input, out string host)
    {
        host = string.Empty;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        string text = input.Trim();
        if (text.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            text = text["https://".Length..];
        }

        if (text.Length is 0 or > MaxHostLength)
        {
            return false;
        }

        string normalized = text.ToLowerInvariant();
        if (!normalized.EndsWith(RequiredHostSuffix, StringComparison.Ordinal)
            || !normalized.All(static c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '.' or '-'))
        {
            return false;
        }

        string prefix = normalized[..^RequiredHostSuffix.Length];
        if (prefix.Length == 0 || prefix.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (string label in prefix.Split('.'))
        {
            if (label.Length is 0 or > MaxHostLabelLength || label[0] == '-' || label[^1] == '-')
            {
                return false;
            }
        }

        host = normalized;
        return true;
    }

    /// <summary>
    /// 校验专属 Host 并生成设置页提示文案
    /// </summary>
    public static bool TryDescribeHost(string? input, out string host, out string message)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            host = string.Empty;
            message = MissingHostMessage;
            return false;
        }

        if (!TryNormalizeHost(input, out host))
        {
            host = string.Empty;
            message = InvalidHostMessage;
            return false;
        }

        message = $"已识别专属 Host：{host}。";
        return true;
    }

    /// <summary>
    /// 校验官方 LocationID（3–12 位 ASCII 字母数字，且至少含 1 位数字）
    /// </summary>
    internal static bool TryReadLocationId(string? value, out string locationId)
    {
        string text = value?.Trim() ?? string.Empty;
        if (text.Length is >= 3 and <= 12 && text.All(char.IsAsciiLetterOrDigit) && text.Any(char.IsAsciiDigit))
        {
            locationId = text;
            return true;
        }

        locationId = string.Empty;
        return false;
    }

    public async Task<WeatherFetchResult> FetchAsync(
        WeatherLocation location,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(location);

        if (PausedUntil is DateTimeOffset pausedUntil)
        {
            return WeatherFetchResult.Failure(
                WeatherFailureKind.Paused,
                string.Create(CultureInfo.InvariantCulture, $"和风天气已暂停自动刷新，{pausedUntil.ToLocalTime():MM-dd HH:mm} 后恢复；也可立即改用 Open-Meteo。"));
        }

        if (!TryReadApiKey(out string apiKey, out string keyError))
        {
            return WeatherFetchResult.Failure(WeatherFailureKind.MissingCredential, keyError);
        }

        string locationParam = BuildLocationParameter(location);
        (JsonObject? nowRoot, WeatherFetchResult? nowFailure) = await SendWeatherRequestAsync(
            BuildWeatherUri("now", locationParam), apiKey, cancellationToken).ConfigureAwait(false);

        if (nowFailure is not null || nowRoot is null)
        {
            return nowFailure!;
        }

        string dailyKey = string.Create(CultureInfo.InvariantCulture, $"{locationParam},{_clock():yyyy-MM-dd}");
        DailySummary? daily = ReadCachedDaily(dailyKey);

        if (daily is null)
        {
            (JsonObject? dailyRoot, WeatherFetchResult? dailyFailure) = await SendWeatherRequestAsync(
                BuildWeatherUri("3d", locationParam), apiKey, cancellationToken).ConfigureAwait(false);

            if (dailyRoot is not null)
            {
                daily = ParseDaily(dailyRoot);
                if (daily is not null)
                {
                    StoreDaily(dailyKey, daily.Value);
                }
            }
            else if (dailyFailure is not null && !CanDegrade(dailyFailure.FailureKind))
            {
                return dailyFailure;
            }
        }

        WeatherSnapshot? snapshot = ParseSnapshot(nowRoot, daily, location, _clock());
        if (snapshot is null)
        {
            return WeatherFetchResult.Failure(WeatherFailureKind.InvalidResponse, "和风天气返回的数据不完整。");
        }

        SetPause(null);
        return WeatherFetchResult.Success(snapshot);
    }

    public async Task<WeatherLocationResolution> ResolveAsync(
        LocationPlace place,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(place);

        if (!place.IsValid)
        {
            return WeatherLocationResolution.Failed("位置信息不完整，请重新选择所在地区。");
        }

        if (!TryReadApiKey(out string apiKey, out string keyError))
        {
            return WeatherLocationResolution.Failed(keyError);
        }

        Uri uri = new(string.Create(
            CultureInfo.InvariantCulture,
            $"https://{_host}{LookupPath}?location={place.Longitude:F2},{place.Latitude:F2}&lang={_language}&number=1"));

        HttpOutcome outcome = await SendHttpAsync(uri, apiKey, cancellationToken).ConfigureAwait(false);
        if (!outcome.IsSuccess)
        {
            // 官方文档：查无此地返回 HTTP 400 + #no-such-location，此时回退经纬度。
            if (outcome.StatusCode == (int)HttpStatusCode.BadRequest
                && string.Equals(ReadErrorType(outcome.Body), "no-such-location", StringComparison.OrdinalIgnoreCase))
            {
                return CoordinateFallback(place);
            }

            return WeatherLocationResolution.Failed(MapError(outcome, pauseOnFailure: false).ErrorMessage!);
        }

        JsonObject? root = ParseJsonObject(outcome.Body);
        if (root is null)
        {
            return WeatherLocationResolution.Failed("和风天气位置查询返回的数据无法解析。");
        }

        if (root["location"] is JsonArray locations)
        {
            foreach (JsonNode? node in locations)
            {
                if (node is not JsonObject item
                    || ReadNumber(item, "lat") is not double lat
                    || ReadNumber(item, "lon") is not double lon
                    || !WeatherLocation.IsValidCoordinate(lat, lon))
                {
                    continue;
                }

                if (!TryReadLocationId(ReadString(item, "id"), out string locationId))
                {
                    break;
                }

                string tz = ReadString(item, "tz");
                return WeatherLocationResolution.Resolved(new WeatherLocation(
                    place.ShortName, lat, lon, tz.Length > 0 ? tz : place.TimeZone, WeatherProviderKind.QWeather, locationId));
            }
        }

        return CoordinateFallback(place);
    }

    private async Task<(JsonObject? Root, WeatherFetchResult? Failure)> SendWeatherRequestAsync(
        Uri uri,
        string apiKey,
        CancellationToken cancellationToken)
    {
        HttpOutcome outcome = await SendHttpAsync(uri, apiKey, cancellationToken).ConfigureAwait(false);
        if (!outcome.IsSuccess)
        {
            return (null, MapError(outcome, pauseOnFailure: true));
        }

        JsonObject? root = ParseJsonObject(outcome.Body);
        if (root is null)
        {
            return (null, WeatherFetchResult.Failure(WeatherFailureKind.InvalidResponse, "和风天气返回的数据无法解析。"));
        }

        // 成功响应中的业务 code 仅在明确非 200 时视为异常（兼容 204 无数据等历史响应）。
        string code = ReadString(root, "code");
        if (code.Length > 0 && code != "200")
        {
            string safeCode = SanitizeCode(code);
            string message = safeCode.Length > 0
                ? $"和风天气返回异常（状态码 {safeCode}），请稍后重试。"
                : "和风天气返回异常，请稍后重试。";
            return (null, WeatherFetchResult.Failure(WeatherFailureKind.InvalidResponse, message));
        }

        return (root, null);
    }

    private async Task<HttpOutcome> SendHttpAsync(Uri uri, string apiKey, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.TryAddWithoutValidation(ApiKeyHeaderName, apiKey);
        return await WeatherHttp.SendAsync(_httpClient, request, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 按和风官方 HTTP 状态码与 RFC 7807 error.type 映射失败原因，并按需置位冷却。
    /// </summary>
    private WeatherFetchResult MapError(HttpOutcome outcome, bool pauseOnFailure)
    {
        if (outcome.StatusCode == 0)
        {
            return WeatherFetchResult.Failure(outcome.FailureKind, outcome.ErrorMessage ?? "和风天气请求失败，请稍后重试。");
        }

        string errorType = ReadErrorType(outcome.Body);

        return (HttpStatusCode)outcome.StatusCode switch
        {
            HttpStatusCode.BadRequest => errorType switch
            {
                "no-such-location" or "data-not-available" =>
                    WeatherFetchResult.Failure(WeatherFailureKind.InvalidResponse, "当前地区暂无和风天气数据，请更换地区或改用 Open-Meteo。"),
                _ =>
                    WeatherFetchResult.Failure(WeatherFailureKind.InvalidResponse, "和风天气请求参数无效，请检查设置或稍后重试。"),
            },

            HttpStatusCode.Unauthorized =>
                FailWithPause(pauseOnFailure, _clock() + UnauthorizedPause, WeatherFailureKind.Unauthorized,
                    "和风天气身份认证失败，请检查 API Key 是否正确。"),

            HttpStatusCode.Forbidden => errorType switch
            {
                "no-credit" => FailWithPause(pauseOnFailure, StartOfNextMonth(), WeatherFailureKind.QuotaExceeded,
                    "和风天气账号可用额度不足，已暂停自动刷新，请充值或改用 Open-Meteo。"),
                "overdue" => FailWithPause(pauseOnFailure, StartOfNextMonth(), WeatherFailureKind.QuotaExceeded,
                    "和风天气账号存在逾期未支付账单，已暂停自动刷新，请处理账单或改用 Open-Meteo。"),
                "invalid-host" => FailWithPause(pauseOnFailure, _clock() + UnauthorizedPause, WeatherFailureKind.Unauthorized,
                    "和风天气专属 Host 不正确，请在设置中核对控制台分配的专属 Host。"),
                "account-suspension" => FailWithPause(pauseOnFailure, _clock() + UnauthorizedPause, WeatherFailureKind.Unauthorized,
                    "和风天气账号已被冻结，已暂停自动刷新，请前往控制台查看。"),
                "security-restriction" => FailWithPause(pauseOnFailure, _clock() + UnauthorizedPause, WeatherFailureKind.Unauthorized,
                    "和风天气请求违反了安全限制，已暂停自动刷新，请检查控制台请求限制。"),
                _ => FailWithPause(pauseOnFailure, _clock() + UnauthorizedPause, WeatherFailureKind.Unauthorized,
                    "和风天气拒绝了访问，请检查 API Key、专属 Host 与账号权限。"),
            },

            HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed =>
                WeatherFetchResult.Failure(WeatherFailureKind.InvalidResponse, "和风天气接口地址异常，请检查专属 Host 配置。"),

            HttpStatusCode.TooManyRequests => errorType == "over-monthly-limit"
                ? FailWithPause(pauseOnFailure, StartOfNextMonth(), WeatherFailureKind.QuotaExceeded,
                    "和风天气本月订阅额度已用尽，已暂停自动刷新，可下月恢复或改用 Open-Meteo。")
                : FailWithPause(pauseOnFailure, ResolveRateLimitResume(outcome), WeatherFailureKind.RateLimited,
                    "和风天气请求过于频繁，已暂停自动刷新，请稍后手动重试。"),

            _ => WeatherFetchResult.Failure(
                WeatherFailureKind.Network,
                outcome.ErrorMessage ?? $"和风天气服务暂时不可用（HTTP {outcome.StatusCode}），请稍后重试。"),
        };
    }

    private WeatherFetchResult FailWithPause(bool shouldPause, DateTimeOffset until, WeatherFailureKind kind, string message)
    {
        if (shouldPause)
        {
            SetPause(until);
        }

        return WeatherFetchResult.Failure(kind, message);
    }

    private bool TryReadApiKey(out string apiKey, out string error)
    {
        try
        {
            string? key = _secretStore.ReadString(SecretSlots.QWeatherKey);
            if (!string.IsNullOrWhiteSpace(key))
            {
                apiKey = key;
                error = string.Empty;
                return true;
            }

            apiKey = string.Empty;
            error = "未配置和风天气 API Key，请在设置中填写后重试，或改用 Open-Meteo。";
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            apiKey = string.Empty;
            error = "读取和风天气 API Key 失败，请重新保存 API Key 后重试。";
            return false;
        }
    }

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

    private static WeatherLocationResolution CoordinateFallback(LocationPlace place)
    {
        WeatherLocation? location = WeatherLocation.TryCreate(
            place.ShortName, place.Latitude, place.Longitude, place.TimeZone, WeatherProviderKind.QWeather);

        return location is null
            ? WeatherLocationResolution.Failed("位置坐标不可用，请重新选择所在地区。")
            : WeatherLocationResolution.CoordinateFallback(location);
    }

    private static WeatherSnapshot? ParseSnapshot(
        JsonObject nowRoot,
        DailySummary? daily,
        WeatherLocation location,
        DateTimeOffset fetchedAt)
    {
        if (nowRoot["now"] is not JsonObject now || ReadNumber(now, "temp") is not double temp)
        {
            return null;
        }

        int icon = ReadNumber(now, "icon") is double rawIcon
            ? (int)Math.Round(rawIcon, MidpointRounding.AwayFromZero)
            : -1;

        WeatherCondition condition = MapIcon(icon);
        string text = ReadString(now, "text");
        double? windDir = ReadNumber(now, "wind360");

        return new WeatherSnapshot
        {
            Provider = WeatherProviderKind.QWeather,
            CityName = location.Name,
            TemperatureCelsius = temp,
            Condition = condition,
            ConditionText = text.Length > 0 ? text : WeatherConditionText.ToDisplayText(condition),
            FetchedAt = fetchedAt,
            WindDirectionDegrees = windDir,
            WindDirectionText = windDir is double deg ? WindDirection.ToText(deg) : ReadString(now, "windDir"),
            WindSpeedKilometersPerHour = ReadNumber(now, "windSpeed"),
            TodayHighCelsius = daily?.High,
            TodayLowCelsius = daily?.Low,
            PrecipitationMillimeters = daily?.Precip,
        };
    }

    private static DailySummary? ParseDaily(JsonObject dailyRoot)
    {
        if (dailyRoot["daily"] is not JsonArray days || days.Count == 0 || days[0] is not JsonObject today)
        {
            return null;
        }

        return new DailySummary(
            ReadNumber(today, "tempMax"),
            ReadNumber(today, "tempMin"),
            ReadNumber(today, "precip"));
    }

    private static WeatherCondition MapIcon(int icon) => icon switch
    {
        100 or 150 => WeatherCondition.Clear,
        101 or 102 or 103 or 151 or 152 or 153 => WeatherCondition.PartlyCloudy,
        104 or 154 => WeatherCondition.Cloudy,
        >= 200 and <= 213 => WeatherCondition.Windy,
        302 or 303 or 304 => WeatherCondition.Thunderstorm,
        309 => WeatherCondition.Drizzle,
        >= 300 and <= 399 => WeatherCondition.Rain,
        >= 400 and <= 499 => WeatherCondition.Snow,
        503 or 504 or 507 or 508 => WeatherCondition.Windy,
        >= 500 and <= 599 => WeatherCondition.Fog,
        _ => WeatherCondition.Unknown,
    };

    /// <summary>
    /// 提取 RFC 7807 错误体中 error.type 的锚点名（如 no-credit、no-such-location）
    /// </summary>
    private static string ReadErrorType(string? body)
    {
        if (ParseJsonObject(body)?["error"] is not JsonObject error)
        {
            return string.Empty;
        }

        string type = ReadString(error, "type");
        int hash = type.IndexOf('#', StringComparison.Ordinal);
        return hash >= 0 && hash + 1 < type.Length
            ? type[(hash + 1)..].Trim().ToLowerInvariant()
            : string.Empty;
    }

    private static JsonObject? ParseJsonObject(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(body) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string ReadString(JsonObject obj, string key)
        => obj[key] is JsonValue v && v.TryGetValue(out string? s) ? s.Trim() : string.Empty;

    private static double? ReadNumber(JsonObject obj, string key)
    {
        if (obj[key] is not JsonValue v)
        {
            return null;
        }

        if (v.TryGetValue(out double d))
        {
            return double.IsFinite(d) ? d : null;
        }

        return v.TryGetValue(out string? s)
            && double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed)
            && double.IsFinite(parsed)
            ? parsed
            : null;
    }

    private Uri BuildWeatherUri(string segment, string locationParam)
        => new(string.Create(
            CultureInfo.InvariantCulture,
            $"https://{_host}/v7/weather/{segment}?location={locationParam}&lang={_language}"));

    private static string BuildLocationParameter(WeatherLocation location)
        => location.Provider == WeatherProviderKind.QWeather && TryReadLocationId(location.ProviderRemark, out string id)
            ? id
            : string.Create(CultureInfo.InvariantCulture, $"{location.Longitude:F2},{location.Latitude:F2}");

    private DailySummary? ReadCachedDaily(string key)
    {
        lock (_gate)
        {
            return string.Equals(_dailyCacheKey, key, StringComparison.Ordinal) ? _dailyCache : null;
        }
    }

    private void StoreDaily(string key, DailySummary summary)
    {
        lock (_gate)
        {
            _dailyCacheKey = key;
            _dailyCache = summary;
        }
    }

    private void SetPause(DateTimeOffset? until)
    {
        lock (_gate)
        {
            _pausedUntil = until;
        }
    }

    private DateTimeOffset StartOfNextMonth()
    {
        DateTimeOffset now = _clock();
        return new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, now.Offset).AddMonths(1);
    }

    private static bool CanDegrade(WeatherFailureKind kind)
        => kind is WeatherFailureKind.Network or WeatherFailureKind.Timeout or WeatherFailureKind.InvalidResponse;

    /// <summary>清洗远端返回的业务状态码：剔除控制字符并限制最大长度，避免异常响应破坏界面布局。</summary>
    private static string SanitizeCode(string code)
    {
        const int maxLength = 16;
        Span<char> buffer = stackalloc char[maxLength];
        int count = 0;

        foreach (char ch in code)
        {
            if (char.IsControl(ch))
            {
                continue;
            }

            if (count >= maxLength)
            {
                break;
            }

            buffer[count++] = ch;
        }

        return new string(buffer[..count]).Trim();
    }

    private readonly record struct DailySummary(double? High, double? Low, double? Precip);
}
