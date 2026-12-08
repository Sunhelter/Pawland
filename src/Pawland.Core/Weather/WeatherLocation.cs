using Pawland.Core.Capsules;
using Pawland.Core.Location;
using Pawland.Core.Settings;

namespace Pawland.Core.Weather;

/// <summary>一次天气请求的目标位置（含数据源专用参数，如和风 LocationID）。</summary>
public sealed class WeatherLocation
{
    public const string DefaultName = "当前位置";
    public const string AutomaticTimeZone = "auto";

    public WeatherLocation(
        string? name,
        double latitude,
        double longitude,
        string? timeZone = null,
        WeatherProviderKind provider = WeatherProviderKind.OpenMeteo,
        string? providerRemark = null)
    {
        if (!IsValidCoordinate(latitude, longitude))
        {
            throw new ArgumentOutOfRangeException(
                nameof(latitude),
                latitude,
                "经纬度必须是有限数，纬度落在 [-90, 90]、经度落在 [-180, 180]。");
        }

        Name = string.IsNullOrWhiteSpace(name) ? DefaultName : name.Trim();
        Latitude = latitude;
        Longitude = longitude;
        TimeZone = string.IsNullOrWhiteSpace(timeZone) ? AutomaticTimeZone : timeZone.Trim();
        Provider = provider;
        ProviderRemark = string.IsNullOrWhiteSpace(providerRemark) ? string.Empty : providerRemark.Trim();
    }

    public string Name { get; }
    public double Latitude { get; }
    public double Longitude { get; }
    public string TimeZone { get; }
    public WeatherProviderKind Provider { get; }
    public string ProviderRemark { get; }

    public static bool IsValidCoordinate(double latitude, double longitude)
        => double.IsFinite(latitude)
            && double.IsFinite(longitude)
            && latitude is >= -90.0 and <= 90.0
            && longitude is >= -180.0 and <= 180.0;

    public static WeatherLocation? TryCreate(
        string? name,
        double latitude,
        double longitude,
        string? timeZone = null,
        WeatherProviderKind provider = WeatherProviderKind.OpenMeteo,
        string? providerRemark = null)
        => IsValidCoordinate(latitude, longitude)
            ? new WeatherLocation(name, latitude, longitude, timeZone, provider, providerRemark)
            : null;
}

/// <summary>位置转换结果：区分成功、回退经纬度与硬失败。</summary>
public sealed class WeatherLocationResolution
{
    private WeatherLocationResolution(WeatherLocation? location, bool isFallback, string? errorMessage)
    {
        Location = location;
        IsFallback = isFallback;
        ErrorMessage = errorMessage;
    }

    public WeatherLocation? Location { get; }
    public bool IsFallback { get; }
    public string? ErrorMessage { get; }
    public bool Succeeded => Location is not null;

    public static WeatherLocationResolution Resolved(WeatherLocation location)
    {
        ArgumentNullException.ThrowIfNull(location);
        return new WeatherLocationResolution(location, isFallback: false, errorMessage: null);
    }

    public static WeatherLocationResolution CoordinateFallback(WeatherLocation location)
    {
        ArgumentNullException.ThrowIfNull(location);
        return new WeatherLocationResolution(location, isFallback: true, errorMessage: null);
    }

    public static WeatherLocationResolution Failed(string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        return new WeatherLocationResolution(location: null, isFallback: false, errorMessage: message);
    }
}

/// <summary>数据源专用位置转换契约（仅需反查专用 ID 的数据源实现）。</summary>
public interface IPlaceWeatherLocationResolver
{
    WeatherProviderKind Kind { get; }
    Task<WeatherLocationResolution> ResolveAsync(LocationPlace place, CancellationToken cancellationToken = default);
}

/// <summary>位置转换磁盘缓存根对象。</summary>
public sealed class WeatherLocationMapState
{
    public List<WeatherLocationMapping> Mappings { get; set; } = [];
}

/// <summary>单条「(LocationKey, Provider) → 数据源位置」缓存项。</summary>
public sealed class WeatherLocationMapping
{
    public string LocationKey { get; set; } = string.Empty;
    public WeatherProviderKind Provider { get; set; }
    public string ProviderRemark { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public string TimeZone { get; set; } = string.Empty;
    public DateTimeOffset ResolvedAt { get; set; }

    internal string MatchKey => LocationKey?.Trim() ?? string.Empty;

    public WeatherLocation? ToLocation()
        => WeatherLocation.TryCreate(Name, Latitude, Longitude, TimeZone, Provider, ProviderRemark);

    public static WeatherLocationMapping FromLocation(
        LocationPlace place,
        WeatherProviderKind provider,
        WeatherLocation location,
        DateTimeOffset resolvedAt)
        => new()
        {
            LocationKey = place.LocationKey,
            Provider = provider,
            ProviderRemark = location.ProviderRemark,
            Name = location.Name,
            Latitude = location.Latitude,
            Longitude = location.Longitude,
            TimeZone = location.TimeZone,
            ResolvedAt = resolvedAt,
        };
}

/// <summary>按 (LocationKey, Provider) 调度并缓存位置转换；Open-Meteo 直接复用坐标。</summary>
public sealed class WeatherLocationResolver
{
    public const string CacheFileName = "weather-location-map.json";

    private readonly Lock _gate = new();
    private readonly Dictionary<WeatherProviderKind, IPlaceWeatherLocationResolver> _resolvers = [];
    private readonly JsonFileCache<WeatherLocationMapState>? _cache;
    private readonly Func<DateTimeOffset> _clock;

    private WeatherLocationMapState _state = new();
    private bool _loaded;
    private int _generation;

    public WeatherLocationResolver(
        IEnumerable<IPlaceWeatherLocationResolver> resolvers,
        JsonFileCache<WeatherLocationMapState>? cache = null,
        Func<DateTimeOffset>? clock = null)
    {
        ArgumentNullException.ThrowIfNull(resolvers);

        foreach (IPlaceWeatherLocationResolver resolver in resolvers)
        {
            ArgumentNullException.ThrowIfNull(resolver);
            _resolvers[resolver.Kind] = resolver;
        }

        _cache = cache;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    public async Task<WeatherLocationResolution> ResolveAsync(
        LocationPlace place,
        WeatherProviderKind provider,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(place);

        if (!place.IsValid)
        {
            return WeatherLocationResolution.Failed("位置信息不完整，请重新选择所在地区。");
        }

        if (provider == WeatherProviderKind.OpenMeteo)
        {
            WeatherLocation? direct = WeatherLocation.TryCreate(
                place.ShortName, place.Latitude, place.Longitude, place.TimeZone, provider);

            return direct is null
                ? WeatherLocationResolution.Failed("位置坐标不可用，请重新选择所在地区。")
                : WeatherLocationResolution.Resolved(direct);
        }

        if (FindCached(place.LocationKey, provider) is WeatherLocation cached && IsReusable(cached, provider))
        {
            return WeatherLocationResolution.Resolved(cached);
        }

        if (!_resolvers.TryGetValue(provider, out IPlaceWeatherLocationResolver? resolver))
        {
            return WeatherLocationResolution.Failed("当前天气数据来源不支持该位置，请在设置中更换数据来源。");
        }

        int generation;
        lock (_gate)
        {
            generation = _generation;
        }

        WeatherLocationResolution resolution = await resolver
            .ResolveAsync(place, cancellationToken)
            .ConfigureAwait(false);

        if (resolution.Location is WeatherLocation resolved && !resolution.IsFallback)
        {
            Store(WeatherLocationMapping.FromLocation(place, provider, resolved, _clock()), generation);
        }

        return resolution;
    }

    public void ClearCache()
    {
        lock (_gate)
        {
            _state = new WeatherLocationMapState();
            _loaded = true;
            _generation++;
            _cache?.Delete();
        }
    }

    private static bool IsReusable(WeatherLocation cached, WeatherProviderKind provider)
        => provider != WeatherProviderKind.QWeather
            || QWeatherProvider.TryReadLocationId(cached.ProviderRemark, out _);

    private WeatherLocation? FindCached(string locationKey, WeatherProviderKind provider)
    {
        lock (_gate)
        {
            EnsureLoaded();

            foreach (WeatherLocationMapping mapping in _state.Mappings)
            {
                if (mapping is not null
                    && string.Equals(mapping.MatchKey, locationKey, StringComparison.Ordinal)
                    && mapping.Provider == provider
                    && mapping.ToLocation() is WeatherLocation location)
                {
                    return location;
                }
            }

            return null;
        }
    }

    private void Store(WeatherLocationMapping mapping, int generation)
    {
        lock (_gate)
        {
            if (generation != _generation)
            {
                return;
            }

            EnsureLoaded();

            _state.Mappings.RemoveAll(existing => existing is null
                || (string.Equals(existing.MatchKey, mapping.MatchKey, StringComparison.Ordinal)
                    && existing.Provider == mapping.Provider));

            _state.Mappings.Add(mapping);

            try
            {
                _cache?.Save(_state);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 缓存写盘失败不影响本次会话。
            }
        }
    }

    private void EnsureLoaded()
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        if (_cache?.Load() is WeatherLocationMapState state)
        {
            _state = state;
        }
    }
}
