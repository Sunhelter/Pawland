using System.IO;
using System.Net.Http;
using Pawland.Core.AiQuota;
using Pawland.Core.AiQuota.Bridge;
using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;
using Pawland.Core.Diagnostics;
using Pawland.Core.Security;
using Pawland.Core.Settings;
using Pawland.Core.Weather;
using Pawland.Native.Security;

namespace Pawland.App.Capsules;

/// <summary>
/// 信息胶囊的组合根（ADR-0001、ADR-0007、ADR-0008）：装配凭据存储、共享 <see cref="HttpClient"/>、
/// 篡改猴桥接状态与协议分发器，以及天气与模型用量两个服务。
/// </summary>
/// <remarks>
/// <para>凭据只经 <see cref="DpapiSecretStore"/> 落在 <see cref="PawlandPaths.CredentialsDirectory"/>，
/// 本类不接触明文配置文件；缓存统一落在 <see cref="PawlandPaths.CacheDirectory"/>。</para>
/// <para>天气数据源可以在运行期切换，因此服务按需重建；模型用量来源只受各自开关控制。</para>
/// <para>本类由 <see cref="App"/> 持有，设置窗口复用同一组服务实例与桥接状态。</para>
/// </remarks>
internal sealed class CapsuleComposition : IDisposable
{
    private const string WeatherCacheFileName = "weather.json";

    /// <summary>自动定位结果的缓存文件名。</summary>
    private const string AutoLocationCacheFileName = "autolocation.json";

    private const string AiQuotaCacheFileName = "ai-quota.json";

    /// <summary>和风天气月度请求计数文件名。</summary>
    private const string QWeatherQuotaFileName = "qweather-quota.json";

    /// <summary>出站请求超时。天气与额度接口均为轻量请求，弱网下不长时间阻塞。</summary>
    private static readonly TimeSpan NetworkTimeout = TimeSpan.FromSeconds(30);

    private readonly PawlandSettings _settings;
    private readonly HttpClient _httpClient;

    /// <summary>和风天气的月度请求计数：天气请求与位置转换共用同一实例，重建服务不会出现两份计数。</summary>
    private MonthlyQuotaTracker? _qweatherQuota;

    /// <summary>初始化胶囊服务组合根并创建共享安全存储、日志与 HTTP 客户端。</summary>
    /// <param name="settings">已加载的配置，运行期修改后按最新值装配服务。</param>
    public CapsuleComposition(PawlandSettings settings)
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

        // 第一层：自有行政区划目录（1 天缓存）；自动定位只把 IP 归属城市匹配到该目录。
        RegionCatalog = new McaRegionCatalogService(
            _httpClient,
            new JsonFileCache<RegionCatalogCacheState>(
                Path.Combine(PawlandPaths.CacheDirectory, McaRegionCatalogService.CacheFileName),
                CapsulesJsonContext.Default.RegionCatalogCacheState),
            log: Diagnostics);

        IpCity = new ItdogIpCityLookup(_httpClient);

        // 桥接配对状态与脚本分发器与胶囊服务共用同一份加密安全存储（ADR-0008）。
        BridgeAuth = new QuotaBridgeAuth(Secrets);
        BridgeIngestor = new UserscriptQuotaIngestor();
    }

    /// <summary>本地加密安全存储，用于保存和风天气与模型用量 API Key。</summary>
    public ISecretStore Secrets { get; }

    /// <summary>第一层自有行政区划目录，供设置页检索与自动定位匹配。</summary>
    public McaRegionCatalogService RegionCatalog { get; }

    /// <summary>按公网 IP 解析当前城市名称；仅返回城市名，不直接请求天气数据。</summary>
    public IIpCityLookup IpCity { get; }

    /// <summary>篡改猴桥接配对认证管理器。</summary>
    public QuotaBridgeAuth BridgeAuth { get; }

    /// <summary>脚本原始响应到快照的分发器；网页源共用同一份纯函数解析（ADR-0008）。</summary>
    public UserscriptQuotaIngestor BridgeIngestor { get; }

    /// <summary>应用级按天诊断日志实例。</summary>
    public Log Diagnostics { get; }

    /// <summary>共享的 HTTP 客户端，随应用退出统一释放。</summary>
    public HttpClient HttpClient => _httpClient;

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

    /// <summary>按当前配置创建天气服务（含快照、自动定位与位置转换缓存）。</summary>
    /// <returns>新的天气服务实例；切换数据源后旧实例应整体丢弃。</returns>
    public WeatherCapsuleService CreateWeatherService()
    {
        var cache = new JsonFileCache<WeatherSnapshot>(
            Path.Combine(PawlandPaths.CacheDirectory, WeatherCacheFileName),
            CapsulesJsonContext.Default.WeatherSnapshot);
        var autoLocationCache = new JsonFileCache<AutoLocationCacheState>(
            Path.Combine(PawlandPaths.CacheDirectory, AutoLocationCacheFileName),
            CapsulesJsonContext.Default.AutoLocationCacheState);

        // 天气请求与位置转换共用同一月度配额计数，避免两条路径各自记账。
        MonthlyQuotaTracker? quotaTracker = GetQWeatherQuotaTracker();

        return new WeatherCapsuleService(
            _settings.Island.Weather,
            CreateWeatherProvider(quotaTracker),
            cache,
            RegionCatalog,
            CreateWeatherLocationResolver(quotaTracker),
            IpCity,
            autoLocationCache);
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
            return new QWeatherProvider(_httpClient, Secrets, quotaTracker, host);
        }

        return new OpenMeteoWeatherProvider(_httpClient);
    }

    /// <summary>创建第二层位置转换器，按数据源分派并复用 <c>weather-location-map.json</c> 缓存。</summary>
    /// <param name="quotaTracker">和风天气月度请求计数；未启用和风天气时不注册和风转换器。</param>
    /// <returns>可同时服务两个数据源的位置转换器。</returns>
    private WeatherLocationResolver CreateWeatherLocationResolver(MonthlyQuotaTracker? quotaTracker)
    {
        WeatherSettings weather = _settings.Island.Weather;
        var resolvers = new List<IWeatherLocationResolver>
        {
            new OpenMeteoGeocodingService(_httpClient),
        };

        if (quotaTracker is not null
            && weather.Provider == WeatherProviderKind.QWeather
            && QWeatherHostValidator.TryNormalize(weather.QWeatherHost, out string host))
        {
            resolvers.Add(new QWeatherGeocodingService(_httpClient, Secrets, quotaTracker, host));
        }

        var cache = new JsonFileCache<WeatherLocationMapState>(
            Path.Combine(PawlandPaths.CacheDirectory, WeatherLocationResolver.CacheFileName),
            CapsulesJsonContext.Default.WeatherLocationMapState);

        return new WeatherLocationResolver(resolvers, cache);
    }

    /// <summary>
    /// 取和风天气的月度请求计数实例，配置不完整时返回 <see langword="null"/>。
    /// 同一进程内只保留一份：天气服务重建时沿用原实例，计数文件不会被两个实例各自累加。
    /// </summary>
    /// <returns>共用的计数实例；未选择和风天气或专属 Host 不合法时为 <see langword="null"/>。</returns>
    private MonthlyQuotaTracker? GetQWeatherQuotaTracker()
    {
        WeatherSettings weather = _settings.Island.Weather;

        if (weather.Provider != WeatherProviderKind.QWeather
            || !QWeatherHostValidator.TryNormalize(weather.QWeatherHost, out _))
        {
            return null;
        }

        return _qweatherQuota ??= new MonthlyQuotaTracker(
            Path.Combine(PawlandPaths.CacheDirectory, QWeatherQuotaFileName));
    }
}
