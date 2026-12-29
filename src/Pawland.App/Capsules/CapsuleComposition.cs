using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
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
/// 胶囊服务组合根
/// </summary>
internal sealed class CapsuleComposition : IDisposable
{
    private const string WeatherCacheFileName = "weather.json";

    private const string AiQuotaCacheFileName = "ai-quota.json";

    // 轻量请求，弱网下不长时间阻塞。
    private static readonly TimeSpan NetworkTimeout = TimeSpan.FromSeconds(30);

    private readonly PawlandSettings _settings;
    private readonly HttpClient _httpClient;
    private readonly HttpClient _avatarHttpClient;
    private readonly ISystemLocaleProvider _locale;
    private readonly IMainlandRegionCatalog _regionCatalog;
    private readonly ILocationSearchService _locationSearch;
    private readonly CurrentPlaceService _currentPlace;
    private readonly IAutoLocationService _autoLocation;

    public CapsuleComposition(
        PawlandSettings settings,
        Action<LocationPlace, PlaceOrigin, DateTimeOffset?>? persistPlace = null,
        Action? persistSettings = null)
    {
        ArgumentNullException.ThrowIfNull(settings);

        _settings = settings;
        PersistSettings = persistSettings;

        // 凭据经 DpapiSecretStore 写入磁盘，本类不接触明文配置。
        Secrets = new DpapiSecretStore(PawlandPaths.CredentialsDirectory);

        // 构造时按策略清理一次日志目录。
        Diagnostics = new Log(
            PawlandPaths.LogsDirectory,
            settings.Diagnostics.MinimumLevel,
            settings.Diagnostics.ToRetentionPolicy());

        // Debug 级别按请求记一条日志。
        // 和风天气按 gzip 返回，需在处理器层解压。
        _httpClient = new HttpClient(
            new LoggingHttpMessageHandler(
                Diagnostics,
                new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All }))
        {
            Timeout = NetworkTimeout,
        };

        // 区域与语言信号只读一次，三个服务共用。
        _locale = new SystemLocaleProvider();
        _regionCatalog = new MainlandRegionCatalog();
        _locationSearch = new LocationSearchService(_regionCatalog, new OpenMeteoPlaceSearchService(_httpClient, _locale));

        // 城市只保留一份，按配置恢复。
        WeatherSettings weather = settings.Island.Weather;
        _currentPlace = new CurrentPlaceService(
            weather.ToPlace(),
            weather.PlaceOrigin,
            weather.PlaceResolvedAt,
            persistPlace);

        // 探测结果写回同一份城市真源。
        _autoLocation = new AutoLocationService(
            _currentPlace,
            _locale,
            new ItdogIpCityLookup(_httpClient),
            _regionCatalog,
            new IpWhoisLocationLookup(_httpClient, _locale),
            new GeoJsLocationLookup(_httpClient));

        // 头像请求禁用自动重定向与 Cookie，防止 3xx 跳转绕过官方域名白名单。
        _avatarHttpClient = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.All,
        })
        {
            Timeout = NetworkTimeout,
        };

        // 与胶囊服务共用同一份加密存储。
        BridgeAuth = new QuotaBridgeAuth(Secrets);
        BridgeIngestor = new UserscriptQuotaIngestor();
        Avatars = new AvatarCacheService(_avatarHttpClient, Path.Combine(PawlandPaths.CacheDirectory, "avatars"));
    }

    public Action? PersistSettings { get; }

    public ISecretStore Secrets { get; }

    public QuotaBridgeAuth BridgeAuth { get; }

    public UserscriptQuotaIngestor BridgeIngestor { get; }

    public AvatarCacheService Avatars { get; }

    public Log Diagnostics { get; }

    public HttpClient HttpClient => _httpClient;

    public ISystemLocaleProvider Locale => _locale;

    public IMainlandRegionCatalog RegionCatalog => _regionCatalog;

    public ILocationSearchService LocationSearch => _locationSearch;

    public ICurrentPlaceService CurrentPlace => _currentPlace;

    public IAutoLocationService AutoLocation => _autoLocation;

    /// <summary>
    /// 和风天气是否回退 Open-Meteo
    /// </summary>
    public bool WeatherFallsBackToOpenMeteo
    {
        get
        {
            WeatherSettings weather = _settings.Island.Weather;

            return weather.Provider == WeatherProviderKind.QWeather
                && !QWeatherProvider.TryNormalizeHost(weather.QWeatherHost, out _);
        }
    }

    public WeatherCapsuleService CreateWeatherService()
    {
        WeatherSettings weather = _settings.Island.Weather;

        QWeatherProvider? qweather = weather.Provider == WeatherProviderKind.QWeather
            && QWeatherProvider.TryNormalizeHost(weather.QWeatherHost, out string host)
                ? new QWeatherProvider(_httpClient, Secrets, host, locale: _locale)
                : null;

        IWeatherProvider provider = (IWeatherProvider?)qweather ?? new OpenMeteoWeatherProvider(_httpClient);

        IPlaceWeatherLocationResolver[] resolvers = qweather is not null ? [qweather] : [];

        var locationCache = new JsonFileCache<WeatherLocationMapState>(
            Path.Combine(PawlandPaths.CacheDirectory, WeatherLocationResolver.CacheFileName),
            CapsulesJsonContext.Default.WeatherLocationMapState);

        var weatherCache = new JsonFileCache<WeatherSnapshot>(
            Path.Combine(PawlandPaths.CacheDirectory, WeatherCacheFileName),
            CapsulesJsonContext.Default.WeatherSnapshot);

        return new WeatherCapsuleService(
            weather,
            provider,
            weatherCache,
            _currentPlace,
            new WeatherLocationResolver(resolvers, locationCache));
    }

    public AiQuotaCapsuleService CreateAiQuotaService()
    {
        var cache = new JsonFileCache<AiQuotaCacheState>(
            Path.Combine(PawlandPaths.CacheDirectory, AiQuotaCacheFileName),
            CapsulesJsonContext.Default.AiQuotaCacheState);

        return new AiQuotaCapsuleService(_settings.Island.AiQuota, CreateAiQuotaProviders(), cache, log: Diagnostics);
    }

    /// <summary>
    /// 创建本地回环桥接服务
    /// </summary>
    public QuotaBridgeServer CreateBridgeServer(
        AiQuotaCapsuleService quota,
        Func<IReadOnlyList<QuotaAccountConfig>, QuotaBridgeAccountsSyncSummary>? syncBridgeAccounts = null,
        Func<bool>? shouldYieldToHttpPull = null)
    {
        ArgumentNullException.ThrowIfNull(quota);

        return new QuotaBridgeServer(
            BridgeAuth,
            BridgeIngestor,
            quota,
            _settings.Island.AiQuota.BridgePort,
            Diagnostics,
            syncBridgeAccounts: syncBridgeAccounts,
            shouldYieldToHttpPull: shouldYieldToHttpPull);
    }

    // 网页源只承载纯函数解析与来源元信息。
    private IAiQuotaProvider[] CreateAiQuotaProviders() =>
    [
        new GeminiWebQuotaProvider(),
        new WorkBuddyQuotaProvider(),
        new OpenCodeGoQuotaProvider(Secrets, _httpClient),
        new AntigravityWebQuotaProvider(),
        new StitchWebQuotaProvider(),
        new DeepSeekWebQuotaProvider(),
        new GoogleFlowWebQuotaProvider(),
        new AiStudioBillingWebQuotaProvider(),
    ];

    public void Dispose()
    {
        _avatarHttpClient.Dispose();
        _httpClient.Dispose();
    }
}

/// <summary>
/// HTTP 调试日志装饰器
/// </summary>
internal sealed class LoggingHttpMessageHandler : DelegatingHandler
{
    private const int MaxErrorSummaryLength = 200;

    private readonly Log _log;

    public LoggingHttpMessageHandler(Log log, HttpMessageHandler innerHandler)
        : base(innerHandler)
    {
        ArgumentNullException.ThrowIfNull(log);

        _log = log;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        bool logging = _log.IsEnabled(LogLevel.Debug);
        long started = 0L;
        string method = string.Empty;
        string target = string.Empty;

        if (logging)
        {
            started = Stopwatch.GetTimestamp();
            method = request.Method.Method;
            string formatted = LogRedactor.FormatHttpTarget(request.RequestUri);
            target = formatted.Length > 0 ? formatted : "(null)";

            _log.Write(DateTimeOffset.Now, LogLevel.Debug, "http", string.Concat("-> ", method, " ", target));
        }

        try
        {
            HttpResponseMessage response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);

            if (logging)
            {
                long elapsedMs = ElapsedMilliseconds(started);
                string errorSummary = !response.IsSuccessStatusCode
                    && response.Content is { } errorContent
                    && IsTextLikeMediaType(errorContent.Headers.ContentType?.MediaType)
                        ? await TryReadErrorSummaryAsync(errorContent, cancellationToken).ConfigureAwait(false)
                        : string.Empty;

                long? contentLength = response.Content?.Headers.ContentLength;
                string bytesText = contentLength is long length
                    ? length.ToString(CultureInfo.InvariantCulture)
                    : response.Content is null ? "0" : "?";

                string message = string.Create(
                    CultureInfo.InvariantCulture,
                    $"<- {method} {target} status={(int)response.StatusCode} ({elapsedMs} ms, {bytesText} B)");

                if (errorSummary.Length > 0)
                {
                    message = string.Concat(message, " err=", errorSummary);
                }

                _log.Write(DateTimeOffset.Now, LogLevel.Debug, "http", message);
            }

            return response;
        }
        catch (OperationCanceledException ex) when (logging)
        {
            string reason = cancellationToken.IsCancellationRequested ? "canceled" : "timeout";
            string detail = LogRedactor.RedactSensitiveText(ex.Message, MaxErrorSummaryLength);
            string message = detail.Length > 0
                ? string.Create(
                    CultureInfo.InvariantCulture,
                    $"<- {method} {target} {reason} ({ElapsedMilliseconds(started)} ms) {detail}")
                : string.Create(
                    CultureInfo.InvariantCulture,
                    $"<- {method} {target} {reason} ({ElapsedMilliseconds(started)} ms)");

            _log.Write(DateTimeOffset.Now, LogLevel.Debug, "http", message);
            throw;
        }
        catch (Exception ex) when (logging && ex is not OutOfMemoryException)
        {
            string detail = LogRedactor.RedactSensitiveText(ex.Message, MaxErrorSummaryLength);
            string message = detail.Length > 0
                ? string.Create(
                    CultureInfo.InvariantCulture,
                    $"<- {method} {target} {ex.GetType().Name} ({ElapsedMilliseconds(started)} ms) {detail}")
                : string.Create(
                    CultureInfo.InvariantCulture,
                    $"<- {method} {target} {ex.GetType().Name} ({ElapsedMilliseconds(started)} ms)");

            _log.Write(DateTimeOffset.Now, LogLevel.Debug, "http", message);
            throw;
        }
    }

    private static async Task<string> TryReadErrorSummaryAsync(HttpContent content, CancellationToken cancellationToken)
    {
        try
        {
            // 先缓冲内容，避免下游调用方再次读取响应流时内容已耗尽。
            await content.LoadIntoBufferAsync(cancellationToken).ConfigureAwait(false);
            string body = await content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return LogRedactor.SummarizeErrorBody(body, MaxErrorSummaryLength);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return string.Empty;
        }
    }

    private static bool IsTextLikeMediaType(string? mediaType)
    {
        if (string.IsNullOrWhiteSpace(mediaType))
        {
            return false;
        }

        return mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase)
            || string.Equals(mediaType, "application/json", StringComparison.OrdinalIgnoreCase)
            || string.Equals(mediaType, "application/xml", StringComparison.OrdinalIgnoreCase)
            || mediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase)
            || mediaType.EndsWith("+xml", StringComparison.OrdinalIgnoreCase);
    }

    private static long ElapsedMilliseconds(long started)
        => (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
}
