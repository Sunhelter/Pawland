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
using Pawland.Native.Browser;
using Pawland.Native.Security;

namespace Pawland.App.Capsules;

/// <summary>
/// 信息胶囊的组合根（ADR-0001、ADR-0007）：装配凭据存储、共享 <see cref="HttpClient"/>、
/// Chromium 端点解析器，以及天气与 AI 额度两个服务。
/// </summary>
/// <remarks>
/// <para>凭据只经 <see cref="DpapiSecretStore"/> 落在 <see cref="PawlandPaths.CredentialsDirectory"/>，
/// 本类不接触明文配置文件；缓存统一落在 <see cref="PawlandPaths.CacheDirectory"/>。</para>
/// <para>天气数据源可以在运行期切换，因此服务按需重建；AI 额度来源固定五个，只受开关控制。</para>
/// <para>本类由 <see cref="App"/> 持有，Phase 2C 的设置窗口复用同一组实例与端点解析器。</para>
/// </remarks>
internal sealed class CapsuleComposition : IDisposable
{
    private const string WeatherCacheFileName = "weather.json";

    private const string AiQuotaCacheFileName = "ai-quota.json";

    /// <summary>和风天气月度请求计数文件名。</summary>
    private const string QWeatherQuotaFileName = "qweather-quota.json";

    /// <summary>出站请求超时。天气与额度接口都是小请求，坏网络下不该一直挂着。</summary>
    private static readonly TimeSpan NetworkTimeout = TimeSpan.FromSeconds(30);

    private readonly PawlandSettings _settings;
    private readonly HttpClient _httpClient;
    private readonly HttpClient _apiHttpClient;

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

        // 两个客户端都套一层调试日志：Debug 级别下每次请求记一条，凭据与查询串不落盘。
        _httpClient = new HttpClient(new LoggingHttpMessageHandler(Diagnostics, new HttpClientHandler()))
        {
            Timeout = NetworkTimeout,
        };

        // WorkBuddy、Gemini、Antigravity 都自己往请求头里写 Cookie：必须关掉 Cookie 容器与自动重定向，
        // 否则容器可能混入同名 Cookie / 覆盖整条头（表现为接口 401），跳转也可能把凭据带到别的站点。
        _apiHttpClient = QuotaHttpClientFactory.CreateCookieClient(
            NetworkTimeout,
            inner => new LoggingHttpMessageHandler(Diagnostics, inner));

        Geocoding = new OpenMeteoGeocodingService(_httpClient);
        IpCity = new ItdogIpCityLookup(_httpClient);
        BrowserLocator = new ChromiumBrowserLocator();
        EndpointResolver = new NativeChromiumEndpointResolver(settings.Island.AiQuota, BrowserLocator);

        // 桥接的配对状态机与分发器与胶囊服务共用同一份 DPAPI 凭据存储（ADR-0008）。
        BridgeAuth = new QuotaBridgeAuth(Secrets);
        BridgeIngestor = new UserscriptQuotaIngestor();
    }

    public ISecretStore Secrets { get; }

    /// <summary>城市搜索与自动定位。</summary>
    public OpenMeteoGeocodingService Geocoding { get; }

    /// <summary>按出口 IP 取城市；只取城市名，坐标与天气匹配留待后续接入。</summary>
    public IIpCityLookup IpCity { get; }

    /// <summary>Chromium 端口定位器，Phase 2C 设置页的「测试连接」直接复用。</summary>
    public ChromiumBrowserLocator BrowserLocator { get; }

    public NativeChromiumEndpointResolver EndpointResolver { get; }

    public QuotaBridgeAuth BridgeAuth { get; }

    /// <summary>脚本原始响应到快照的分发器；四个来源共用同一份纯函数解析（ADR-0008）。</summary>
    public UserscriptQuotaIngestor BridgeIngestor { get; }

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

    /// <summary>按当前配置创建天气服务（含磁盘缓存）。</summary>
    /// <returns>新的天气服务实例；切换数据源后旧实例应整体丢弃。</returns>
    public WeatherCapsuleService CreateWeatherService()
    {
        var cache = new JsonFileCache<WeatherSnapshot>(
            Path.Combine(PawlandPaths.CacheDirectory, WeatherCacheFileName),
            CapsulesJsonContext.Default.WeatherSnapshot);

        return new WeatherCapsuleService(_settings.Island.Weather, CreateWeatherProvider(), cache, Geocoding);
    }

    public AiQuotaCapsuleService CreateAiQuotaService()
    {
        var cache = new JsonFileCache<AiQuotaCacheState>(
            Path.Combine(PawlandPaths.CacheDirectory, AiQuotaCacheFileName),
            CapsulesJsonContext.Default.AiQuotaCacheState);

        return new AiQuotaCapsuleService(_settings.Island.AiQuota, CreateAiQuotaProviders(), cache);
    }

    /// <summary>
    /// 创建「添加账号」专用的一次性连接器：只有它会探测调试端口并连浏览器，
    /// 额度刷新本身一律走已保存的会话（ADR-0007）。
    /// </summary>
    public AiQuotaSessionConnector CreateSessionConnector()
        => new(_settings.Island.AiQuota, CreateAiQuotaProviders(), EndpointResolver, diagnostics: Diagnostics);

    /// <summary>
    /// 创建本地回环桥接服务（ADR-0008）。端口取自当前配置，运行期改端口由协调器重建本服务。
    /// </summary>
    /// <param name="quota">胶囊服务，脚本推来的快照写进它的内存与磁盘缓存。</param>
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

    private IAiQuotaProvider[] CreateAiQuotaProviders() =>
    [
        new GeminiWebQuotaProvider(Secrets, _apiHttpClient),
        new WorkBuddyQuotaProvider(Secrets, _apiHttpClient, Diagnostics),
        new OpenCodeGoQuotaProvider(Secrets, _httpClient),
        new AntigravityWebQuotaProvider(Secrets, _apiHttpClient),
        new DeepSeekWebQuotaProvider(Secrets, _httpClient),
    ];

    /// <inheritdoc />
    public void Dispose()
    {
        _apiHttpClient.Dispose();
        _httpClient.Dispose();
    }

    /// <summary>
    /// 按当前配置选择天气数据源。和风天气缺少合法 Host 时退回 Open-Meteo：
    /// <see cref="QWeatherProvider"/> 构造即校验 Host，退回比抛异常更适合「运行期改配置」这条路径。
    /// </summary>
    private IWeatherProvider CreateWeatherProvider()
    {
        WeatherSettings weather = _settings.Island.Weather;

        if (weather.Provider == WeatherProviderKind.QWeather
            && QWeatherHostValidator.TryNormalize(weather.QWeatherHost, out string host))
        {
            var quotaTracker = new MonthlyQuotaTracker(
                Path.Combine(PawlandPaths.CacheDirectory, QWeatherQuotaFileName));

            return new QWeatherProvider(_httpClient, Secrets, quotaTracker, host);
        }

        return new OpenMeteoWeatherProvider(_httpClient);
    }
}
