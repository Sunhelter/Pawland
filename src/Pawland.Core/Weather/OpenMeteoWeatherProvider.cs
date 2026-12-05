using System.Globalization;
using System.Text.Json;
using Pawland.Core.Capsules;
using Pawland.Core.Settings;

namespace Pawland.Core.Weather;

/// <summary>
/// Open-Meteo 天气实现（ADR-0007 默认数据源，免 Key）。一次请求同时取回实况与当日预报，
/// 因此每个刷新周期只消耗一次配额。
/// </summary>
public sealed class OpenMeteoWeatherProvider : IWeatherProvider
{
    /// <summary>预报接口地址。固定为官方域名，不接受用户配置，避免把请求引到任意主机。</summary>
    public const string ForecastEndpoint = "https://api.open-meteo.com/v1/forecast";

    /// <summary>实况字段：温度、天气码、降水量、风速与风向。</summary>
    private const string CurrentFields =
        "&current=temperature_2m,weather_code,precipitation,wind_speed_10m,wind_direction_10m";

    /// <summary>当日预报字段：高低温、降水概率与降水量。</summary>
    private const string DailyFields =
        "&daily=temperature_2m_max,temperature_2m_min,precipitation_probability_max,precipitation_sum&forecast_days=1";

    private readonly HttpClient _httpClient;
    private readonly Func<DateTimeOffset> _clock;

    /// <summary>初始化 Open-Meteo 天气数据提供方。</summary>
    /// <param name="httpClient">注入的 HTTP 客户端，本类不负责释放。</param>
    /// <param name="clock">取当前时间的委托，便于测试固定拉取时间。</param>
    public OpenMeteoWeatherProvider(HttpClient httpClient, Func<DateTimeOffset>? clock = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);

        _httpClient = httpClient;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    /// <inheritdoc />
    public WeatherProviderKind Kind => WeatherProviderKind.OpenMeteo;

    /// <inheritdoc />
    /// <remarks>Open-Meteo 无需凭据，也不会因限流熔断，始终为 <see langword="false"/>。</remarks>
    public bool IsPaused => false;

    /// <inheritdoc />
    public DateTimeOffset? PausedUntil => null;

    /// <inheritdoc />
    public async Task<WeatherFetchResult> FetchAsync(
        WeatherLocation location,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(location);

        using var request = new HttpRequestMessage(HttpMethod.Get, BuildUri(location));
        HttpOutcome outcome = await WeatherHttp.SendAsync(_httpClient, request, cancellationToken).ConfigureAwait(false);

        if (!outcome.IsSuccess)
        {
            return WeatherFetchResult.Failure(
                outcome.FailureKind,
                outcome.ErrorMessage ?? "天气数据拉取失败，请稍后重试。");
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(outcome.Body ?? string.Empty);
            WeatherSnapshot? snapshot = Parse(document.RootElement, location, _clock());
            return snapshot is null
                ? WeatherFetchResult.Failure(WeatherFailureKind.InvalidResponse, "天气服务返回的数据不完整。")
                : WeatherFetchResult.Success(snapshot);
        }
        catch (JsonException)
        {
            return WeatherFetchResult.Failure(WeatherFailureKind.InvalidResponse, "天气服务返回的数据无法解析。");
        }
    }

    /// <summary>构造 Open-Meteo 天气预报请求地址。</summary>
    /// <param name="location">目标位置，时区随位置一起传入。</param>
    private static Uri BuildUri(WeatherLocation location)
    {
        string url = string.Create(
            CultureInfo.InvariantCulture,
            $"{ForecastEndpoint}?latitude={location.Latitude:F4}&longitude={location.Longitude:F4}{CurrentFields}{DailyFields}&timezone={Uri.EscapeDataString(location.TimeZone)}");

        return new Uri(url);
    }

    /// <summary>将响应正文解析为天气快照。</summary>
    /// <param name="root">响应根对象。</param>
    /// <param name="location">本次请求的位置，用于补齐城市名。</param>
    /// <param name="fetchedAt">拉取时间。</param>
    /// <returns>快照；缺少实况温度这类必要字段时返回 <see langword="null"/>。</returns>
    private static WeatherSnapshot? Parse(JsonElement root, WeatherLocation location, DateTimeOffset fetchedAt)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("current", out JsonElement current)
            || !WeatherJson.TryReadNumber(current, "temperature_2m", out double temperature))
        {
            return null;
        }

        int code = WeatherJson.TryReadNumber(current, "weather_code", out double rawCode)
            ? (int)Math.Round(rawCode, MidpointRounding.AwayFromZero)
            : -1;

        WeatherCondition condition = WmoWeatherCode.ToCondition(code);
        var snapshot = new WeatherSnapshot
        {
            Provider = WeatherProviderKind.OpenMeteo,
            CityName = location.Name,
            TemperatureCelsius = temperature,
            Condition = condition,
            ConditionText = WeatherConditionText.ToDisplayText(condition),
            FetchedAt = fetchedAt,
        };

        double? windDirection = WeatherJson.ReadNumberOrNull(current, "wind_direction_10m");
        snapshot.WindDirectionDegrees = windDirection;
        snapshot.WindDirectionText = windDirection is double degrees ? WindDirection.ToText(degrees) : string.Empty;
        snapshot.WindSpeedKilometersPerHour = WeatherJson.ReadNumberOrNull(current, "wind_speed_10m");

        if (root.TryGetProperty("daily", out JsonElement daily) && daily.ValueKind == JsonValueKind.Object)
        {
            snapshot.TodayHighCelsius = WeatherJson.ReadDailyValue(daily, "temperature_2m_max", 0);
            snapshot.TodayLowCelsius = WeatherJson.ReadDailyValue(daily, "temperature_2m_min", 0);
            snapshot.PrecipitationProbabilityPercent =
                WeatherJson.ClampPercent(WeatherJson.ReadDailyValue(daily, "precipitation_probability_max", 0));
            snapshot.PrecipitationMillimeters = WeatherJson.ReadDailyValue(daily, "precipitation_sum", 0);
        }

        snapshot.PrecipitationMillimeters ??= WeatherJson.ReadNumberOrNull(current, "precipitation");
        return snapshot;
    }
}
