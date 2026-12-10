using System.Globalization;
using System.Text.Json;
using Pawland.Core.Capsules;
using Pawland.Core.Settings;

namespace Pawland.Core.Weather;

/// <summary>
/// Open-Meteo 天气数据源
/// </summary>
public sealed class OpenMeteoWeatherProvider : IWeatherProvider
{
    public const string ForecastEndpoint = "https://api.open-meteo.com/v1/forecast";

    private const string CurrentFields =
        "&current=temperature_2m,weather_code,precipitation,relative_humidity_2m,wind_speed_10m,wind_direction_10m";

    private const string DailyFields =
        "&daily=temperature_2m_max,temperature_2m_min,precipitation_probability_max,precipitation_sum&forecast_days=1";

    private readonly HttpClient _httpClient;
    private readonly Func<DateTimeOffset> _clock;

    public OpenMeteoWeatherProvider(HttpClient httpClient, Func<DateTimeOffset>? clock = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);

        _httpClient = httpClient;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    public WeatherProviderKind Kind => WeatherProviderKind.OpenMeteo;
    public bool IsPaused => false;
    public DateTimeOffset? PausedUntil => null;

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

    private static Uri BuildUri(WeatherLocation location)
        => new(string.Create(
            CultureInfo.InvariantCulture,
            $"{ForecastEndpoint}?latitude={location.Latitude:F4}&longitude={location.Longitude:F4}{CurrentFields}{DailyFields}&timezone={Uri.EscapeDataString(location.TimeZone)}"));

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
        snapshot.RelativeHumidityPercent =
            WeatherJson.ClampPercent(WeatherJson.ReadNumberOrNull(current, "relative_humidity_2m"));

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

/// <summary>
/// WMO 天气代码映射
/// </summary>
internal static class WmoWeatherCode
{
    internal static WeatherCondition ToCondition(int code) => code switch
    {
        0 => WeatherCondition.Clear,
        1 or 2 => WeatherCondition.PartlyCloudy,
        3 => WeatherCondition.Cloudy,
        45 or 48 => WeatherCondition.Fog,
        51 or 53 or 55 or 56 or 57 => WeatherCondition.Drizzle,
        61 or 63 or 65 or 66 or 67 or 80 or 81 or 82 => WeatherCondition.Rain,
        71 or 73 or 75 or 77 or 85 or 86 => WeatherCondition.Snow,
        95 or 96 or 99 => WeatherCondition.Thunderstorm,
        _ => WeatherCondition.Unknown,
    };
}
