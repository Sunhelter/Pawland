using System.IO;
using System.Net.Http;
using Pawland.Core.AiQuota;
using Pawland.Core.AiQuota.Cdp;
using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;
using Pawland.Core.Security;
using Pawland.Core.Settings;
using Pawland.Core.Weather;
using Pawland.Native.Browser;

namespace Pawland.App.Capsules;

/// <summary>
/// 信息胶囊的组合根（ADR-0001、ADR-0007）：装配凭据存储、共享 <see cref="HttpClient"/>、天气与额度服务，
/// 供轮询宿主与设置窗口共用同一套实例。
/// </summary>
/// <remarks>
/// <para>凭据只经 <see cref="DpapiSecretStore"/> 落在 <see cref="PawlandPaths.CredentialsDirectory"/>，
/// 本类不接触明文配置文件；缓存统一落在 <see cref="PawlandPaths.CacheDirectory"/>。</para>
/// <para>天气数据源可以在运行期切换，因此服务按需重建；额度来源固定四个，只受开关控制。</para>
/// </remarks>
internal sealed class CapsuleComposition : IDisposable
{
    private const string WeatherCacheFileName = "weather.json";
    private const string AiQuotaCacheFileName = "ai-quota.json";
    private const string QWeatherQuotaFileName = "qweather-quota.json";

    /// <summary>出站请求超时。天气与额度接口都是小请求，坏网络下不该一直挂着。</summary>
    private static readonly TimeSpan NetworkTimeout = TimeSpan.FromSeconds(30);

    private readonly PawlandSettings _settings;
    private readonly HttpClient _httpClient;

    /// <param name="settings">已加载的配置，运行期修改后按最新值装配服务。</param>
    /// <param name="secretStore">DPAPI 凭据存储。</param>
    public CapsuleComposition(PawlandSettings settings, ISecretStore secretStore)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(secretStore);

        _settings = settings;
        Secrets = secretStore;
        _httpClient = new HttpClient { Timeout = NetworkTimeout };

        Geocoding = new OpenMeteoGeocodingService(_httpClient);
        BrowserLocator = new ChromiumBrowserLocator();
        EndpointResolver = new NativeChromiumEndpointResolver(settings.Island.AiQuota, BrowserLocator);
    }

    /// <summary>凭据存储。</summary>
    public ISecretStore Secrets { get; }

    /// <summary>城市搜索与自动定位。</summary>
    public OpenMeteoGeocodingService Geocoding { get; }

    /// <summary>Chromium 端口定位器，设置页「测试连接」直接复用。</summary>
    public ChromiumBrowserLocator BrowserLocator { get; }

    /// <summary>额度采集用的端点解析器。</summary>
    public NativeChromiumEndpointResolver EndpointResolver { get; }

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

    /// <summary>创建额度服务，注册四个 Web 来源。</summary>
    /// <returns>新的额度服务实例。</returns>
    public AiQuotaCapsuleService CreateAiQuotaService()
    {
        var cache = new JsonFileCache<AiQuotaCacheState>(
            Path.Combine(PawlandPaths.CacheDirectory, AiQuotaCacheFileName),
            CapsulesJsonContext.Default.AiQuotaCacheState);

        IAiQuotaProvider[] providers =
        [
            new GeminiWebQuotaProvider(Secrets, _httpClient),
            new WorkBuddyQuotaProvider(Secrets, _httpClient),
            new OpenCodeGoQuotaProvider(Secrets, _httpClient),
            new AntigravityWebQuotaProvider(),
        ];

        return new AiQuotaCapsuleService(_settings.Island.AiQuota, providers, cache, EndpointResolver);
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

    /// <inheritdoc />
    public void Dispose() => _httpClient.Dispose();
}
