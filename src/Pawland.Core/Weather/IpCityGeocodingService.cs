using Pawland.Core.Capsules;

namespace Pawland.Core.Weather;

/// <summary>
/// 基于出口 IP 城市名的组合定位服务（ADR-0007）：先取 IP 归属城市，再交给地理编码搜索器
/// 换算成坐标，并把结果按城市与有效期缓存，减少重复的地理编码请求。
/// </summary>
/// <remarks>
/// <para>手动搜索优先走主搜索器，主搜索器返回空集合时回退到备用搜索器；自动定位按「主搜索器 →
/// 备用搜索器」解析城市，全部失败时回退最近一次有效定位（内存优先，其次磁盘缓存），仍无数据才返回
/// <see langword="null"/>，由上层提示用户手动选择城市。</para>
/// <para>缓存只写入定位元信息与坐标，不含任何凭据；写入失败仅表现为下次启动无缓存可用。</para>
/// </remarks>
public sealed class IpCityGeocodingService : IGeocodingService, IAutoLocationState
{
    private readonly Lock _gate = new();
    private readonly IIpCityLookup _ipCityLookup;
    private readonly ICityGeocodingService _primary;
    private readonly ICityGeocodingService? _fallback;
    private readonly JsonFileCache<AutoLocationCacheState>? _cache;
    private readonly Func<DateTimeOffset> _clock;

    private AutoLocationCacheState? _cached;
    private bool _cacheLoaded;
    private bool _lastLocateFailed;
    private int _generation;

    /// <summary>构造基于出口 IP 的组合定位服务。</summary>
    /// <param name="ipCityLookup">出口 IP 归属地查询。</param>
    /// <param name="primary">主地理编码搜索器，例如和风天气。</param>
    /// <param name="fallback">备用地理编码搜索器，主搜索器不可用或返回空结果时使用，例如 Open-Meteo。</param>
    /// <param name="cache">自动定位磁盘缓存；不传时只使用内存缓存。</param>
    /// <param name="clock">取当前时间的委托，便于测试缓存有效期。</param>
    public IpCityGeocodingService(
        IIpCityLookup ipCityLookup,
        ICityGeocodingService primary,
        ICityGeocodingService? fallback = null,
        JsonFileCache<AutoLocationCacheState>? cache = null,
        Func<DateTimeOffset>? clock = null)
    {
        ArgumentNullException.ThrowIfNull(ipCityLookup);
        ArgumentNullException.ThrowIfNull(primary);

        _ipCityLookup = ipCityLookup;
        _primary = primary;
        _fallback = fallback;
        _cache = cache;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    /// <inheritdoc />
    /// <remarks>首次读取时会惰性载入磁盘缓存，因此即使尚未发起定位也能拿到上次有效的城市。</remarks>
    public WeatherLocation? AutoLocation => ReadCached()?.ToLocation();

    /// <inheritdoc />
    public bool LastLocateFailed
    {
        get
        {
            lock (_gate)
            {
                return _lastLocateFailed;
            }
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<WeatherLocation>> SearchAsync(
        string query,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return [];
        }

        IReadOnlyList<WeatherLocation> results = await _primary
            .SearchAsync(query, cancellationToken)
            .ConfigureAwait(false);

        if (results.Count > 0 || _fallback is null)
        {
            return results;
        }

        return await _fallback.SearchAsync(query, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<WeatherLocation?> LocateAsync(CancellationToken cancellationToken = default)
    {
        int generation;
        lock (_gate)
        {
            generation = _generation;
        }

        IpCityResult? ipCity = await _ipCityLookup.LookupAsync(cancellationToken).ConfigureAwait(false);

        // 定位途中发生重置（切换城市或定位方式）时，本次结果已不属于当前配置，不再继续消耗地理编码请求。
        if (IsStale(generation))
        {
            return null;
        }

        DateTimeOffset now = _clock();

        if (ipCity is not null && !string.IsNullOrWhiteSpace(ipCity.City))
        {
            AutoLocationCacheState? cached = ReadCached();
            if (cached is not null && IsReusable(cached, ipCity, now))
            {
                SetFailure(false);
                return cached.ToLocation();
            }

            WeatherLocation? resolved = await ResolveAsync(ipCity.City, ipCity.Region, cancellationToken)
                .ConfigureAwait(false);

            if (IsStale(generation))
            {
                return null;
            }

            if (resolved is not null)
            {
                AutoLocationCacheState state = CreateState(ipCity, resolved, now);
                Store(state);
                SetFailure(false);
                return state.ToLocation();
            }
        }

        // IP 查询失败或全部地理编码未命中：改用上次有效定位，坐标本身仍可能是旧城市。
        AutoLocationCacheState? previous = ReadCached();
        SetFailure(true);

        return previous?.ToLocation();
    }

    /// <inheritdoc />
    public void Reset()
    {
        lock (_gate)
        {
            _cached = null;
            _cacheLoaded = true;
            _lastLocateFailed = false;
            _generation++;
        }

        _cache?.Delete();
    }

    /// <summary>判断缓存能否直接复用：城市一致且未超过有效期。</summary>
    /// <param name="cached">磁盘或内存中的缓存。</param>
    /// <param name="ipCity">本次 IP 查询结果。</param>
    /// <param name="now">当前时刻。</param>
    /// <returns>城市一致、坐标合法且定位时间落在有效期内时为 <see langword="true"/>。</returns>
    private static bool IsReusable(AutoLocationCacheState cached, IpCityResult ipCity, DateTimeOffset now)
    {
        if (cached.ToLocation() is null || !cached.MatchesCity(ipCity.City, ipCity.Region))
        {
            return false;
        }

        TimeSpan age = now - cached.ResolvedAt;
        return age >= TimeSpan.Zero && age < WeatherCapsuleService.LocationLifetime;
    }

    /// <summary>按主搜索器、备用搜索器的顺序解析城市坐标。</summary>
    /// <param name="city">IP 归属城市名。</param>
    /// <param name="region">IP 归属省级行政区名。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>解析出的位置；两个搜索器都没有结果时为 <see langword="null"/>。</returns>
    private async Task<WeatherLocation?> ResolveAsync(
        string city,
        string region,
        CancellationToken cancellationToken)
    {
        WeatherLocation? primary = await _primary
            .ResolveCityAsync(city, region, cancellationToken)
            .ConfigureAwait(false);

        if (primary is not null || _fallback is null)
        {
            return primary;
        }

        return await _fallback.ResolveCityAsync(city, region, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>把本次定位结果整理成缓存内容。</summary>
    /// <param name="ipCity">IP 查询结果。</param>
    /// <param name="resolved">地理编码得到的位置。</param>
    /// <param name="now">本次定位完成的时刻。</param>
    /// <returns>可直接写入磁盘的缓存内容。</returns>
    private static AutoLocationCacheState CreateState(
        IpCityResult ipCity,
        WeatherLocation resolved,
        DateTimeOffset now)
        => new()
        {
            Ip = ipCity.Ip,
            City = ipCity.City.Trim(),
            Region = ipCity.Region.Trim(),
            LocationName = BuildLocationName(ipCity.City),
            Latitude = resolved.Latitude,
            Longitude = resolved.Longitude,
            TimeZone = resolved.TimeZone,
            ResolvedAt = now,
        };

    /// <summary>去掉城市名尾部冗余的行政级别后缀，保留清晰的展示名。</summary>
    /// <param name="city">IP 归属地给出的城市名。</param>
    /// <returns>
    /// 展示用城市名，如「北京市」转为「北京」、「香港特别行政区」转为「香港」；
    /// 两个字的名称原样保留，避免误伤「沙市」这类本身以「市」结尾的地名。
    /// </returns>
    private static string BuildLocationName(string city)
    {
        string text = city.Trim();
        return text.Length > 2 ? RegionName.Normalize(text) : text;
    }

    /// <summary>读取缓存：首次访问时载入磁盘内容，坐标非法视为无缓存。</summary>
    /// <returns>可用的缓存内容；从未定位或内容不可用时为 <see langword="null"/>。</returns>
    private AutoLocationCacheState? ReadCached()
    {
        lock (_gate)
        {
            if (!_cacheLoaded)
            {
                AutoLocationCacheState? fromDisk = _cache?.Load();
                if (fromDisk is not null && fromDisk.ToLocation() is not null)
                {
                    _cached = fromDisk;
                }

                _cacheLoaded = true;
            }

            return _cached;
        }
    }

    /// <summary>先更新内存缓存，再尝试写盘；写盘失败不影响本次定位结果。</summary>
    /// <param name="state">本次定位得到的缓存内容。</param>
    private void Store(AutoLocationCacheState state)
    {
        lock (_gate)
        {
            _cached = state;
            _cacheLoaded = true;
        }

        if (_cache is null)
        {
            return;
        }

        try
        {
            _cache.Save(state);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 缓存仅用于减少重复地理编码请求，写盘失败时保持内存结果即可。
        }
    }

    /// <summary>判断定位过程中是否发生过重置。</summary>
    /// <param name="generation">定位开始时记录的代际版本号。</param>
    /// <returns>已发生重置时为 <see langword="true"/>，此时不得回写内存或磁盘缓存。</returns>
    private bool IsStale(int generation)
    {
        lock (_gate)
        {
            return generation != _generation;
        }
    }

    /// <summary>记录最近一次定位是否失败。</summary>
    /// <param name="failed">未能取得新的有效坐标时为 <see langword="true"/>。</param>
    private void SetFailure(bool failed)
    {
        lock (_gate)
        {
            _lastLocateFailed = failed;
        }
    }
}
