using Pawland.Core.Capsules;
using Pawland.Core.Settings;

namespace Pawland.Core.Weather;

/// <summary>
/// 第二层位置转换的调度与持久化缓存（ADR-0007）：按 <c>(区划代码, 数据源)</c> 复用转换结果，
/// 未命中时交给对应数据源的 <see cref="IWeatherLocationResolver"/> 转换并落盘。
/// </summary>
/// <remarks>
/// <para>缓存命中不发起任何第三方请求；不同数据源使用各自的槽位，某个数据源的转换失败
/// 不会写入其他数据源的缓存。</para>
/// <para>缓存只保存坐标、时区与数据源位置参数，不含任何凭据；写盘失败仅影响下次启动能否复用。</para>
/// </remarks>
public sealed class WeatherLocationResolver
{
    /// <summary>位置转换缓存的默认文件名，位于应用缓存目录。</summary>
    public const string CacheFileName = "weather-location-map.json";

    private readonly Lock _gate = new();
    private readonly Dictionary<WeatherProviderKind, IWeatherLocationResolver> _resolvers = [];
    private readonly JsonFileCache<WeatherLocationMapState>? _cache;
    private readonly Func<DateTimeOffset> _clock;

    private WeatherLocationMapState _state = new();
    private bool _loaded;
    private int _generation;

    /// <summary>构造位置转换调度器。</summary>
    /// <param name="resolvers">各数据源的位置转换实现，同一数据源只保留最后一个。</param>
    /// <param name="cache">转换结果磁盘缓存；不传时只使用内存缓存。</param>
    /// <param name="clock">取当前时间的委托，便于测试。</param>
    public WeatherLocationResolver(
        IEnumerable<IWeatherLocationResolver> resolvers,
        JsonFileCache<WeatherLocationMapState>? cache = null,
        Func<DateTimeOffset>? clock = null)
    {
        ArgumentNullException.ThrowIfNull(resolvers);

        foreach (IWeatherLocationResolver resolver in resolvers)
        {
            ArgumentNullException.ThrowIfNull(resolver);
            _resolvers[resolver.Kind] = resolver;
        }

        _cache = cache;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    /// <summary>把区划条目转换为指定数据源的位置。</summary>
    /// <param name="region">第一层的区划条目。</param>
    /// <param name="provider">目标天气数据源。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>转换得到的位置；区划不可用、缺少对应数据源的实现或转换失败时为 <see langword="null"/>。</returns>
    public async Task<WeatherLocation?> ResolveAsync(
        AdministrativeRegion region,
        WeatherProviderKind provider,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(region);

        if (!region.IsValid)
        {
            return null;
        }

        if (FindCached(region.Code, provider) is WeatherLocation cached)
        {
            return cached;
        }

        if (!_resolvers.TryGetValue(provider, out IWeatherLocationResolver? resolver))
        {
            return null;
        }

        int generation;
        lock (_gate)
        {
            generation = _generation;
        }

        WeatherLocation? resolved = await resolver.ResolveAsync(region, cancellationToken).ConfigureAwait(false);
        if (resolved is null)
        {
            return null;
        }

        Store(WeatherLocationMapping.FromLocation(region, provider, resolved, _clock()), generation);
        return resolved;
    }

    /// <summary>丢弃内存与磁盘中的转换缓存，使下一次转换重新查询数据源。</summary>
    public void ClearCache()
    {
        lock (_gate)
        {
            _state = new WeatherLocationMapState();
            _loaded = true;

            // 代际加一：让仍在途的转换结果在返回时识别到清除，不再回写缓存。
            _generation++;
        }

        _cache?.Delete();
    }

    /// <summary>按区划代码与数据源查找可复用的位置。</summary>
    /// <param name="regionCode">行政区划代码。</param>
    /// <param name="provider">目标天气数据源。</param>
    /// <returns>缓存中的位置；未命中或坐标不可用时为 <see langword="null"/>。</returns>
    private WeatherLocation? FindCached(string regionCode, WeatherProviderKind provider)
    {
        lock (_gate)
        {
            EnsureLoaded();

            foreach (WeatherLocationMapping mapping in _state.Mappings)
            {
                if (mapping is null
                    || !string.Equals(mapping.RegionCode, regionCode, StringComparison.Ordinal)
                    || mapping.Provider != provider)
                {
                    continue;
                }

                if (mapping.ToLocation() is WeatherLocation location)
                {
                    return location;
                }
            }

            return null;
        }
    }

    /// <summary>写入一条转换结果并尝试落盘；同一键始终只保留最新一条。</summary>
    /// <param name="mapping">本次转换得到的结果。</param>
    /// <param name="generation">转换开始时代际版本号，与当前值不一致说明期间已清除缓存。</param>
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
                || (string.Equals(existing.RegionCode, mapping.RegionCode, StringComparison.Ordinal)
                    && existing.Provider == mapping.Provider));

            _state.Mappings.Add(mapping);

            if (_cache is null)
            {
                return;
            }

            try
            {
                _cache.Save(_state);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 缓存仅用于减少重复转换请求，写盘失败时保持内存结果即可。
            }
        }
    }

    /// <summary>首次访问时载入磁盘缓存。</summary>
    private void EnsureLoaded()
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;

        WeatherLocationMapState? state = _cache?.Load();
        if (state is not null)
        {
            _state = state;
        }
    }
}
