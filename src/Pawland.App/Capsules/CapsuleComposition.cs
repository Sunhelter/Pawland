using System.IO;
using System.Net.Http;
using Pawland.Core.AiQuota;
using Pawland.Core.AiQuota.Bridge;
using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;
using Pawland.Core.Diagnostics;
using Pawland.Core.Location;
using Pawland.Core.Security;
using Pawland.Core.Settings;
using Pawland.Core.Weather;
using Pawland.Native.Security;

namespace Pawland.App.Capsules;

/// <summary>
/// 信息胶囊的组合根（ADR-0001、ADR-0007、ADR-0008）：装配凭据存储、共享 <see cref="HttpClient"/>、
/// 篡改猴桥接状态与协议分发器，以及当前城市、自动定位、天气与模型用量服务。
/// </summary>
/// <remarks>
/// <para>凭据只经 <see cref="DpapiSecretStore"/> 落在 <see cref="PawlandPaths.CredentialsDirectory"/>，
/// 本类不接触明文配置文件；缓存统一落在 <see cref="PawlandPaths.CacheDirectory"/>。</para>
/// <para>当前城市只保留一份：自动定位把探测结果写进去，设置页把手动选择写进去，天气胶囊从中读取，
/// 三者不再各自维护一份位置。</para>
/// <para>天气数据源可以在运行期切换，因此服务按需重建；模型用量来源只受各自开关控制。</para>
/// <para>本类由 <see cref="App"/> 持有，设置窗口复用同一组服务实例与桥接状态。</para>
/// </remarks>
internal sealed class CapsuleComposition : IDisposable
{
    private const string WeatherCacheFileName = "weather.json";

    private const string AiQuotaCacheFileName = "ai-quota.json";

    /// <summary>和风天气月度请求计数文件名。</summary>
    private const string QWeatherQuotaFileName = "qweather-quota.json";

    /// <summary>出站请求超时。天气与额度接口均为轻量请求，弱网下不长时间阻塞。</summary>
    private static readonly TimeSpan NetworkTimeout = TimeSpan.FromSeconds(30);

    private readonly PawlandSettings _settings;
    private readonly HttpClient _httpClient;
    private readonly ISystemLocaleProvider _locale;
    private readonly IMainlandRegionCatalog _regionCatalog;
    private readonly ILocationSearchService _locationSearch;
    private readonly CurrentPlaceService _currentPlace;
    private readonly IAutoLocationService _autoLocation;

    /// <summary>初始化胶囊服务组合根并创建共享安全存储、日志与 HTTP 客户端。</summary>
    /// <param name="settings">已加载的配置，运行期修改后按最新值装配服务。</param>
    /// <param name="persistPlace">当前城市变化时写回配置的回调；为 <see langword="null"/> 时只在本次进程内生效。</param>
    public CapsuleComposition(
        PawlandSettings settings,
        Action<LocationPlace, PlaceOrigin, DateTimeOffset?>? persistPlace = null)
    {
        ArgumentNullException.ThrowIfNull(settings);

        _settings = settings;
        Secrets = new DpapiSecretStore(PawlandPaths.CredentialsDirectory);

        // 级别与保留策略都取自配置：构造即按策略清理一次日志目录，超期或超量的历史文件当场处理。
        Diagnostics = new Log(
            PawlandPaths.LogsDirectory,
            settings.Diagnostics.MinimumLevel,
            settings.Diagnostics.ToRetentionPolicy());

        // 客户端套一层调试日志：Debug 级别下每次请求记一条，凭据与查询串不落盘。
        _httpClient = new HttpClient(new LoggingHttpMessageHandler(Diagnostics, new HttpClientHandler()))
        {
            Timeout = NetworkTimeout,
        };

        // 系统区域与显示语言只读一次，天气、地理编码与自动定位共用同一份信号（ADR-0007）。
        _locale = new SystemLocaleProvider();
        _regionCatalog = new MainlandRegionCatalog();
        _locationSearch = new LocationSearchService(_regionCatalog, new OpenMeteoPlaceSearchService(_httpClient, _locale));

        // 当前城市从配置恢复：上次是手动选择的就继续用手动城市，是自动探测的就按有效期判断是否重测。
        WeatherSettings weather = settings.Island.Weather;
        _currentPlace = new CurrentPlaceService(
            weather.ToPlace(),
            weather.PlaceOrigin,
            weather.PlaceResolvedAt,
            persistPlace);

        // 自动定位不再自己存城市：方向由当前城市所在地区决定，结果写回同一份真源。
        _autoLocation = new AutoLocationService(
            _currentPlace,
            _locale,
            new ItdogIpCityLookup(_httpClient),
            _regionCatalog,
            new IpWhoisLocationLookup(_httpClient, _locale),
            new GeoJsLocationLookup(_httpClient));

        // 桥接配对状态与脚本分发器与胶囊服务共用同一份加密安全存储（ADR-0008）。
        BridgeAuth = new QuotaBridgeAuth(Secrets);
        BridgeIngestor = new UserscriptQuotaIngestor();
    }

    /// <summary>本地加密安全存储，用于保存和风天气与模型用量 API Key。</summary>
    public ISecretStore Secrets { get; }

    /// <summary>篡改猴桥接配对认证管理器。</summary>
    public QuotaBridgeAuth BridgeAuth { get; }

    /// <summary>脚本原始响应到快照的分发器；网页源共用同一份纯函数解析（ADR-0008）。</summary>
    public UserscriptQuotaIngestor BridgeIngestor { get; }

    /// <summary>应用级按天诊断日志实例。</summary>
    public Log Diagnostics { get; }

    /// <summary>共享的 HTTP 客户端，随应用退出统一释放。</summary>
    public HttpClient HttpClient => _httpClient;

    /// <summary>系统区域与显示语言信号，天气数据源、地理编码与自动定位共用同一份。</summary>
    public ISystemLocaleProvider Locale => _locale;

    /// <summary>内置中国大陆区划目录，手动检索与自动定位匹配共用同一份内存索引。</summary>
    public IMainlandRegionCatalog RegionCatalog => _regionCatalog;

    /// <summary>手动地点检索服务：内置目录优先，本地无命中时才查询其他地区接口。</summary>
    public ILocationSearchService LocationSearch => _locationSearch;

    /// <summary>当前城市的唯一真源，设置页展示与自动定位方向判定都读它。</summary>
    public ICurrentPlaceService CurrentPlace => _currentPlace;

    /// <summary>应用级共享的自动定位服务，设置页据此展示探测状态并触发重新定位。</summary>
    public IAutoLocationService AutoLocation => _autoLocation;

    /// <summary>
    /// 用户选了和风天气但没有可用的专属 Host 时，服务会退回 Open-Meteo。
    /// 设置页据此提示「当前实际使用的是 Open-Meteo」，避免界面与实际数据源不一致。
    /// </summary>
    public bool WeatherFallsBackToOpenMeteo
    {
        get
        {
            WeatherSettings weather = _settings.Island.Weather;

            return weather.Provider == WeatherProviderKind.QWeather
                && !QWeatherHostValidator.TryNormalize(weather.QWeatherHost, out _);
        }
    }

    /// <summary>按当前配置创建天气服务（含快照与位置转换缓存）。</summary>
    /// <returns>新的天气服务实例；切换数据源后旧实例应整体丢弃。</returns>
    public WeatherCapsuleService CreateWeatherService()
    {
        var cache = new JsonFileCache<WeatherSnapshot>(
            Path.Combine(PawlandPaths.CacheDirectory, WeatherCacheFileName),
            CapsulesJsonContext.Default.WeatherSnapshot);

        // 天气请求与位置转换共用同一月度配额计数，避免两条路径各自记账。
        MonthlyQuotaTracker? quotaTracker = CreateQWeatherQuotaTracker();

        return new WeatherCapsuleService(
            _settings.Island.Weather,
            CreateWeatherProvider(quotaTracker),
            cache,
            _currentPlace,
            CreateWeatherLocationResolver(quotaTracker));
    }

    /// <summary>按当前配置创建模型用量服务（含磁盘缓存）。</summary>
    /// <returns>新的模型用量服务实例。</returns>
    public AiQuotaCapsuleService CreateAiQuotaService()
    {
        var cache = new JsonFileCache<AiQuotaCacheState>(
            Path.Combine(PawlandPaths.CacheDirectory, AiQuotaCacheFileName),
            CapsulesJsonContext.Default.AiQuotaCacheState);

        return new AiQuotaCapsuleService(_settings.Island.AiQuota, CreateAiQuotaProviders(), cache);
    }

    /// <summary>
    /// 创建本地回环桥接服务（ADR-0008）。端口取自当前配置，运行期改端口由协调器重建本服务。
    /// </summary>
    /// <param name="quota">胶囊服务，脚本推送的快照写入它的内存与磁盘缓存。</param>
    /// <returns>尚未启动的服务实例，调用方负责 <c>Start()</c> 与释放。</returns>
    public QuotaBridgeServer CreateBridgeServer(AiQuotaCapsuleService quota)
    {
        ArgumentNullException.ThrowIfNull(quota);

        return new QuotaBridgeServer(
            BridgeAuth,
            BridgeIngestor,
            quota,
            _settings.Island.AiQuota.BridgePort,
            Diagnostics);
    }

    /// <remarks>
    /// 网页源不持有凭据与 HttpClient：数据由篡改猴脚本推送，实例只承载纯函数解析与来源元信息。
    /// </remarks>
    private IAiQuotaProvider[] CreateAiQuotaProviders() =>
    [
        new GeminiWebQuotaProvider(),
        new WorkBuddyQuotaProvider(),
        new OpenCodeGoQuotaProvider(Secrets, _httpClient),
        new AntigravityWebQuotaProvider(),
        new StitchWebQuotaProvider(),
        new DeepSeekWebQuotaProvider(),
    ];

    /// <inheritdoc />
    public void Dispose() => _httpClient.Dispose();

    /// <summary>
    /// 按当前配置选择天气数据源。和风天气缺少合法 Host 时退回 Open-Meteo：
    /// <see cref="QWeatherProvider"/> 构造即校验 Host，退回比抛异常更适合「运行期改配置」这条路径。
    /// </summary>
    /// <param name="quotaTracker">和风天气月度请求计数；未启用和风天气时为 <see langword="null"/>。</param>
    private IWeatherProvider CreateWeatherProvider(MonthlyQuotaTracker? quotaTracker)
    {
        WeatherSettings weather = _settings.Island.Weather;

        if (quotaTracker is not null
            && weather.Provider == WeatherProviderKind.QWeather
            && QWeatherHostValidator.TryNormalize(weather.QWeatherHost, out string host))
        {
            return new QWeatherProvider(_httpClient, Secrets, quotaTracker, host, locale: _locale);
        }

        return new OpenMeteoWeatherProvider(_httpClient);
    }

    /// <summary>创建第二层位置转换器，按数据源分派并复用 <c>weather-location-map.json</c> 缓存。</summary>
    /// <param name="quotaTracker">和风天气月度请求计数；未启用和风天气时不注册和风转换器。</param>
    /// <returns>按需服务各数据源的位置转换器。</returns>
    private WeatherLocationResolver CreateWeatherLocationResolver(MonthlyQuotaTracker? quotaTracker)
    {
        WeatherSettings weather = _settings.Island.Weather;
        var resolvers = new List<IPlaceWeatherLocationResolver>();

        // Open-Meteo 直接使用位置自带的坐标与时区，不需要位置转换实现。
        if (quotaTracker is not null
            && weather.Provider == WeatherProviderKind.QWeather
            && QWeatherHostValidator.TryNormalize(weather.QWeatherHost, out string host))
        {
            resolvers.Add(new QWeatherGeocodingService(_httpClient, Secrets, quotaTracker, host, _locale));
        }

        var cache = new JsonFileCache<WeatherLocationMapState>(
            Path.Combine(PawlandPaths.CacheDirectory, WeatherLocationResolver.CacheFileName),
            CapsulesJsonContext.Default.WeatherLocationMapState);

        return new WeatherLocationResolver(resolvers, cache);
    }

    /// <summary>按当前配置创建和风天气的月度请求计数，配置不完整时返回 <see langword="null"/>。</summary>
    /// <returns>共用的计数实例；未选择和风天气或专属 Host 不合法时为 <see langword="null"/>。</returns>
    private MonthlyQuotaTracker? CreateQWeatherQuotaTracker()
    {
        WeatherSettings weather = _settings.Island.Weather;

        return weather.Provider == WeatherProviderKind.QWeather
            && QWeatherHostValidator.TryNormalize(weather.QWeatherHost, out _)
            ? new MonthlyQuotaTracker(Path.Combine(PawlandPaths.CacheDirectory, QWeatherQuotaFileName))
            : null;
    }
}
