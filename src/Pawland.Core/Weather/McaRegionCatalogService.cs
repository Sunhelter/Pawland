using System.Globalization;
using System.Text.Json;
using Pawland.Core.Capsules;
using Pawland.Core.Diagnostics;

namespace Pawland.Core.Weather;

/// <summary>
/// 民政部「中国·国家地名信息库」行政区划目录的拉取、归一化与本地缓存（ADR-0007）。
/// 目录只覆盖到区县级，1 天有效期，有效期内只读本地缓存；接口不可用时继续使用过期缓存。
/// </summary>
/// <remarks>
/// <para>目录接口免 API Key，默认地址见 <see cref="DefaultEndpoint"/>，构造时可替换以支持离线测试。</para>
/// <para>并发触发刷新时共用同一个拉取任务，避免首次加载或过期瞬间重复请求。</para>
/// <para>接口返回的区划代码为 12 位（六位代码补零），解析时归一化为六位；直辖市与省直辖县级行政区的
/// 区县直接挂在省级节点下，没有地级市层。</para>
/// </remarks>
public sealed class McaRegionCatalogService : IRegionCatalogService
{
    /// <summary>民政部行政区划目录接口的默认地址。</summary>
    public const string DefaultEndpoint = "https://dmfw.mca.gov.cn/9095/xzqh/getList?code=&maxLevel=3";

    /// <summary>目录缓存的默认文件名，位于应用缓存目录。</summary>
    public const string CacheFileName = "regions.json";

    /// <summary>目录缓存的有效期。</summary>
    public static readonly TimeSpan CacheLifetime = TimeSpan.FromDays(1);

    /// <summary>检索关键词的分隔符：空格、各类空白与中英文逗号。</summary>
    private static readonly char[] TokenSeparators = [' ', '\t', '\r', '\n', '\u3000', ',', '，'];

    /// <summary>直辖市与省直辖行政单位下不属于真实区划的归集层名称。</summary>
    private static readonly string[] VirtualAggregationNames = ["市辖区", "县"];

    /// <summary>归集层名称的固定后缀，如「省直辖县级行政区划」「自治区直辖县级行政区划」。</summary>
    private const string VirtualAggregationSuffix = "直辖县级行政区划";

    /// <summary>自动定位匹配时的层级优先顺序：先市名，再区县，最后按省名回退。</summary>
    private static readonly RegionMatchLevel[] MatchLevels =
    [
        RegionMatchLevel.City,
        RegionMatchLevel.District,
        RegionMatchLevel.Province,
    ];

    private readonly Lock _gate = new();
    private readonly HttpClient _httpClient;
    private readonly JsonFileCache<RegionCatalogCacheState>? _cache;
    private readonly string _endpoint;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Log? _log;

    private IReadOnlyList<AdministrativeRegion> _regions = [];
    private DateTimeOffset? _fetchedAt;
    private bool _loaded;
    private Task<IReadOnlyList<AdministrativeRegion>>? _pending;

    /// <summary>构造民政部区划目录服务。</summary>
    /// <param name="httpClient">注入的 HTTP 客户端，本类不负责释放。</param>
    /// <param name="cache">目录磁盘缓存；不传时只使用内存中的目录。</param>
    /// <param name="endpoint">目录接口地址，默认 <see cref="DefaultEndpoint"/>。</param>
    /// <param name="clock">取当前时间的委托，便于测试缓存有效期。</param>
    /// <param name="log">诊断日志；不传时拉取结果只体现在返回值上。</param>
    /// <exception cref="ArgumentException"><paramref name="endpoint"/> 为空或仅含空白。</exception>
    public McaRegionCatalogService(
        HttpClient httpClient,
        JsonFileCache<RegionCatalogCacheState>? cache = null,
        string endpoint = DefaultEndpoint,
        Func<DateTimeOffset>? clock = null,
        Log? log = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentException.ThrowIfNullOrWhiteSpace(endpoint);

        _httpClient = httpClient;
        _cache = cache;
        _endpoint = endpoint;
        _clock = clock ?? (() => DateTimeOffset.Now);
        _log = log;
    }

    /// <inheritdoc />
    public IReadOnlyList<AdministrativeRegion> Regions
    {
        get
        {
            lock (_gate)
            {
                EnsureLoaded();
                return _regions;
            }
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<AdministrativeRegion>> GetRegionsAsync(CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<IReadOnlyList<AdministrativeRegion>>(cancellationToken);
        }

        Task<IReadOnlyList<AdministrativeRegion>> pending;
        lock (_gate)
        {
            EnsureLoaded();

            if (IsFresh())
            {
                return Task.FromResult(_regions);
            }

            pending = _pending ??= RefreshAsync();
        }

        return AwaitAsync(pending, cancellationToken);
    }

    /// <inheritdoc />
    public IReadOnlyList<AdministrativeRegion> Search(
        string query,
        int maxResults = IRegionCatalogService.DefaultSearchResults)
    {
        if (maxResults <= 0 || string.IsNullOrWhiteSpace(query))
        {
            return [];
        }

        string[] tokens = query.Split(
            TokenSeparators,
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0)
        {
            return [];
        }

        IReadOnlyList<AdministrativeRegion> regions = Regions;
        if (regions.Count == 0)
        {
            return [];
        }

        var matches = new List<RegionMatch>(regions.Count);
        for (int index = 0; index < regions.Count; index++)
        {
            int score = ScoreRegion(regions[index], tokens);
            if (score >= 0)
            {
                matches.Add(new RegionMatch(regions[index], score, index));
            }
        }

        // 匹配程度优先，同分保持官方区划代码顺序，保证同一关键词的结果稳定。
        matches.Sort(static (left, right) => left.Score != right.Score
            ? left.Score.CompareTo(right.Score)
            : left.Index.CompareTo(right.Index));

        int count = Math.Min(maxResults, matches.Count);
        var results = new List<AdministrativeRegion>(count);
        for (int i = 0; i < count; i++)
        {
            results.Add(matches[i].Region);
        }

        return results;
    }

    /// <inheritdoc />
    public AdministrativeRegion? MatchCity(string city, string? province)
    {
        if (string.IsNullOrWhiteSpace(city))
        {
            return null;
        }

        IReadOnlyList<AdministrativeRegion> regions = Regions;
        if (regions.Count == 0)
        {
            return null;
        }

        string cityText = city.Trim();

        // 存在省名时先在全层级内限定同省，避免跨省同名地区产生误匹配；
        // 同省无匹配时再放开省名重试，覆盖 IP 归属省与目录省名写法不一致的情形。
        if (!string.IsNullOrWhiteSpace(province))
        {
            AdministrativeRegion? scoped = FindByLevel(regions, cityText, province.Trim());
            if (scoped is not null)
            {
                return scoped;
            }
        }

        return FindByLevel(regions, cityText, null);
    }

    /// <summary>解析民政部区划目录响应，按官方顺序扁平化为区划条目。</summary>
    /// <param name="body">响应正文。</param>
    /// <returns>区划条目；状态码异常、结构缺失或内容不可解析时返回空集合。</returns>
    public static IReadOnlyList<AdministrativeRegion> ParseCatalog(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return [];
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !WeatherJson.TryReadNumber(root, "status", out double status)
                || (int)Math.Round(status, MidpointRounding.AwayFromZero) != 200
                || !root.TryGetProperty("data", out JsonElement data)
                || data.ValueKind != JsonValueKind.Object
                || !data.TryGetProperty("children", out JsonElement provinces)
                || provinces.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var regions = new List<AdministrativeRegion>();
            var codes = new HashSet<string>(StringComparer.Ordinal);

            foreach (JsonElement province in provinces.EnumerateArray())
            {
                CollectProvince(province, regions, codes);
            }

            return regions;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>拉取目录并更新内存与磁盘缓存，失败时保留既有目录。</summary>
    /// <returns>刷新后的目录快照。</returns>
    private async Task<IReadOnlyList<AdministrativeRegion>> RefreshAsync()
    {
        // 先让出执行：调用方在持有状态锁时创建本任务，锁不可重入，不能在其同步路径上继续运行。
        await Task.Yield();

        IReadOnlyList<AdministrativeRegion>? parsed = null;

        try
        {
            parsed = await FetchAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 网络、超时与解析异常一律降级为使用既有缓存，不阻塞本地检索与自动定位匹配。
            _log?.Write(DateTimeOffset.Now, LogLevel.Warning, "catalog/fetch", ex);
            parsed = null;
        }

        lock (_gate)
        {
            if (parsed is { Count: > 0 })
            {
                _regions = parsed;
                _fetchedAt = _clock();
                TrySaveCache(parsed);
            }

            _pending = null;
            return _regions;
        }
    }

    /// <summary>请求目录接口并解析响应正文。</summary>
    /// <returns>区划条目；请求失败、响应结构无效或无可用条目时为 <see langword="null"/>。</returns>
    private async Task<IReadOnlyList<AdministrativeRegion>?> FetchAsync()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(_endpoint));
        HttpOutcome outcome = await WeatherHttp
            .SendAsync(_httpClient, request, CancellationToken.None)
            .ConfigureAwait(false);

        if (!outcome.IsSuccess)
        {
            _log?.Write(
                DateTimeOffset.Now,
                LogLevel.Warning,
                "catalog/fetch",
                string.Concat(
                    "区划目录接口返回 ",
                    outcome.StatusCode.ToString(CultureInfo.InvariantCulture),
                    "，沿用本地缓存。"));

            return null;
        }

        IReadOnlyList<AdministrativeRegion> regions = ParseCatalog(outcome.Body);
        if (regions.Count == 0)
        {
            _log?.Write(DateTimeOffset.Now, LogLevel.Warning, "catalog/parse", "区划目录响应没有可用条目，沿用本地缓存。");
            return null;
        }

        _log?.Write(
            DateTimeOffset.Now,
            LogLevel.Information,
            "catalog/fetch",
            string.Concat("区划目录已更新，共 ", regions.Count.ToString(CultureInfo.InvariantCulture), " 条。"));

        return regions;
    }

    /// <summary>等待共享拉取任务，仅按当前调用方的令牌取消等待。</summary>
    /// <param name="pending">共享的拉取任务。</param>
    /// <param name="cancellationToken">当前调用方的取消令牌。</param>
    /// <returns>目录快照。</returns>
    private static async Task<IReadOnlyList<AdministrativeRegion>> AwaitAsync(
        Task<IReadOnlyList<AdministrativeRegion>> pending,
        CancellationToken cancellationToken)
        => cancellationToken.CanBeCanceled
            ? await pending.WaitAsync(cancellationToken).ConfigureAwait(false)
            : await pending.ConfigureAwait(false);

    /// <summary>判断内存目录是否仍在有效期内；时钟回拨或未来时间戳按过期处理。</summary>
    /// <returns>目录非空且拉取时刻落在 <c>[0, 1 天)</c> 内时为 <see langword="true"/>。</returns>
    private bool IsFresh()
    {
        if (_regions.Count == 0 || _fetchedAt is not DateTimeOffset fetchedAt)
        {
            return false;
        }

        TimeSpan age = _clock() - fetchedAt;
        return age >= TimeSpan.Zero && age < CacheLifetime;
    }

    /// <summary>首次访问时载入磁盘缓存，失效条目直接丢弃。</summary>
    private void EnsureLoaded()
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;

        RegionCatalogCacheState? state = _cache?.Load();
        if (state is null)
        {
            return;
        }

        var regions = new List<AdministrativeRegion>(state.Regions.Count);
        foreach (AdministrativeRegion region in state.Regions)
        {
            if (region is not null && region.IsValid)
            {
                regions.Add(region);
            }
        }

        if (regions.Count == 0)
        {
            return;
        }

        _regions = regions;
        _fetchedAt = state.FetchedAt;
    }

    /// <summary>把最新目录写入磁盘，写入失败只影响下次启动的离线回退。</summary>
    /// <param name="regions">最新拉取到的目录。</param>
    private void TrySaveCache(IReadOnlyList<AdministrativeRegion> regions)
    {
        if (_cache is null)
        {
            return;
        }

        var state = new RegionCatalogCacheState
        {
            FetchedAt = _fetchedAt ?? _clock(),
            Regions = [.. regions],
        };

        try
        {
            _cache.Save(state);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 缓存仅用于减少目录请求，写盘失败时保持内存目录即可。
        }
    }

    /// <summary>收集一个省级节点下的条目。</summary>
    /// <param name="node">省级节点。</param>
    /// <param name="regions">条目的收集目标。</param>
    /// <param name="codes">已收集的区划代码，用于去重。</param>
    private static void CollectProvince(
        JsonElement node,
        List<AdministrativeRegion> regions,
        HashSet<string> codes)
    {
        if (ReadLevel(node) != 1)
        {
            return;
        }

        string provinceName = WeatherJson.ReadString(node, "name");
        if (provinceName.Length == 0)
        {
            return;
        }

        bool collected = false;
        if (node.TryGetProperty("children", out JsonElement array) && array.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement child in array.EnumerateArray())
            {
                switch (ReadLevel(child))
                {
                    case 2:
                        CollectCity(child, provinceName, regions, codes);
                        collected = true;
                        break;

                    // 直辖市与省直辖县级行政区没有地级市层，区县直接挂在省级节点下。
                    case 3:
                        AddRegion(
                            regions,
                            codes,
                            ReadCode(child),
                            provinceName,
                            string.Empty,
                            WeatherJson.ReadString(child, "name"));

                        collected = true;
                        break;
                }
            }
        }

        if (!collected)
        {
            // 没有下级区划的省级节点（如香港特别行政区）以自身作为条目。
            AddRegion(regions, codes, ReadCode(node), provinceName, string.Empty, string.Empty);
        }
    }

    /// <summary>收集一个地级市节点下的条目，归集层在此提升一级。</summary>
    /// <param name="node">地级市节点。</param>
    /// <param name="provinceName">所属省级名称。</param>
    /// <param name="regions">条目的收集目标。</param>
    /// <param name="codes">已收集的区划代码，用于去重。</param>
    private static void CollectCity(
        JsonElement node,
        string provinceName,
        List<AdministrativeRegion> regions,
        HashSet<string> codes)
    {
        string cityName = WeatherJson.ReadString(node, "name");
        if (cityName.Length == 0)
        {
            return;
        }

        List<JsonElement> districts = ReadChildren(node, 3);
        if (IsVirtualAggregation(cityName) || string.Equals(cityName, provinceName, StringComparison.Ordinal))
        {
            // 「市辖区」「县」「省直辖县级行政区划」及与直辖市同名的中间层仅作归集，其区县直接挂在省下，不补空占位层。
            foreach (JsonElement district in districts)
            {
                AddRegion(
                    regions,
                    codes,
                    ReadCode(district),
                    provinceName,
                    string.Empty,
                    WeatherJson.ReadString(district, "name"));
            }

            if (districts.Count == 0 && string.Equals(cityName, provinceName, StringComparison.Ordinal))
            {
                AddRegion(regions, codes, ReadCode(node), provinceName, string.Empty, string.Empty);
            }

            return;
        }

        if (districts.Count == 0)
        {
            // 不设区的地级市：街道与镇级不下钻，以市本身作为条目。
            AddRegion(regions, codes, ReadCode(node), provinceName, cityName, string.Empty);
            return;
        }

        foreach (JsonElement district in districts)
        {
            AddRegion(
                regions,
                codes,
                ReadCode(district),
                provinceName,
                cityName,
                WeatherJson.ReadString(district, "name"));
        }
    }

    /// <summary>追加一个区划条目，代码重复或条目不可用时跳过。</summary>
    /// <param name="regions">条目的收集目标。</param>
    /// <param name="codes">已收集的区划代码。</param>
    /// <param name="code">行政区划代码。</param>
    /// <param name="province">省级名称。</param>
    /// <param name="city">地级市名称。</param>
    /// <param name="district">区县名称。</param>
    private static void AddRegion(
        List<AdministrativeRegion> regions,
        HashSet<string> codes,
        string code,
        string province,
        string city,
        string district)
    {
        AdministrativeRegion? region = AdministrativeRegion.TryCreate(code, province, city, district);
        if (region is null || !codes.Add(region.Code))
        {
            return;
        }

        regions.Add(region);
    }

    /// <summary>读取指定层级的子节点，其他层级一律忽略。</summary>
    /// <param name="node">父节点。</param>
    /// <param name="level">目标层级。</param>
    /// <returns>该层级的子节点；缺失时为空的列表。</returns>
    private static List<JsonElement> ReadChildren(JsonElement node, int level)
    {
        var children = new List<JsonElement>();
        if (!node.TryGetProperty("children", out JsonElement array) || array.ValueKind != JsonValueKind.Array)
        {
            return children;
        }

        foreach (JsonElement child in array.EnumerateArray())
        {
            if (ReadLevel(child) == level)
            {
                children.Add(child);
            }
        }

        return children;
    }

    /// <summary>读取节点的层级，缺失或不可解析时返回 -1。</summary>
    /// <param name="node">区划节点。</param>
    /// <returns>层级序号。</returns>
    private static int ReadLevel(JsonElement node)
        => WeatherJson.TryReadNumber(node, "level", out double level)
            ? (int)Math.Round(level, MidpointRounding.AwayFromZero)
            : -1;

    /// <summary>读取节点的行政区划代码，超过六位时取前六位。</summary>
    /// <param name="node">区划节点。</param>
    /// <returns>六位代码文本；缺失或不足六位时原样返回。</returns>
    private static string ReadCode(JsonElement node)
    {
        string code = WeatherJson.ReadString(node, "code");

        return code.Length > AdministrativeRegion.CodeLength
            ? code[..AdministrativeRegion.CodeLength]
            : code;
    }

    /// <summary>判断名称是否为虚拟归集层。</summary>
    /// <param name="name">节点名称。</param>
    /// <returns>属于「市辖区」「县」或「…直辖县级行政区划」时为 <see langword="true"/>。</returns>
    private static bool IsVirtualAggregation(string name)
    {
        foreach (string candidate in VirtualAggregationNames)
        {
            if (string.Equals(name, candidate, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return name.EndsWith(VirtualAggregationSuffix, StringComparison.Ordinal);
    }

    /// <summary>在目录中找第一条按指定层级匹配 IP 城市名的条目。</summary>
    /// <param name="regions">区划目录。</param>
    /// <param name="city">IP 归属城市名。</param>
    /// <param name="province">限定省份；为 <see langword="null"/> 时不限定。</param>
    /// <param name="level">参与比较的层级。</param>
    /// <returns>匹配到的条目；无匹配时为 <see langword="null"/>。</returns>
    private static AdministrativeRegion? FindFirst(
        IReadOnlyList<AdministrativeRegion> regions,
        string city,
        string? province,
        RegionMatchLevel level)
    {
        foreach (AdministrativeRegion region in regions)
        {
            if (province is not null && !RegionName.Matches(region.Province, province))
            {
                continue;
            }

            if (MatchesCityName(region, city, level))
            {
                return region;
            }
        }

        return null;
    }

    /// <summary>按「市 → 区县 → 省」的优先级逐层匹配，省名已给出时先限定同省。</summary>
    /// <param name="regions">区划目录。</param>
    /// <param name="city">IP 归属城市名。</param>
    /// <param name="province">限定省份；为 <see langword="null"/> 时不限定。</param>
    /// <returns>匹配到的条目；无匹配时为 <see langword="null"/>。</returns>
    private static AdministrativeRegion? FindByLevel(
        IReadOnlyList<AdministrativeRegion> regions,
        string city,
        string? province)
    {
        foreach (RegionMatchLevel level in MatchLevels)
        {
            AdministrativeRegion? found = FindFirst(regions, city, province, level);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>判断条目的指定层级名称是否与 IP 城市名指向同一地区。</summary>
    /// <param name="region">区划条目。</param>
    /// <param name="city">IP 归属城市名。</param>
    /// <param name="level">参与比较的层级。</param>
    /// <returns>该层级名称归一化后与城市名相同时为 <see langword="true"/>。</returns>
    private static bool MatchesCityName(AdministrativeRegion region, string city, RegionMatchLevel level)
        => level switch
        {
            RegionMatchLevel.City => RegionName.Matches(region.City, city),
            RegionMatchLevel.District => RegionName.Matches(region.District, city),

            // 直辖市与特别行政区的条目没有市级段，只有这类条目才允许按省名回退，
            // 避免「吉林省 吉林市」被省内的长春市抢先命中。
            _ => region.City.Length == 0 && RegionName.Matches(region.Province, city),
        };

    /// <summary>计算条目对所有关键词的匹配总分，任一词不匹配即淘汰。</summary>
    /// <param name="region">区划条目。</param>
    /// <param name="tokens">查询关键词。</param>
    /// <returns>总分，越小越相关；不匹配时为 -1。</returns>
    private static int ScoreRegion(AdministrativeRegion region, string[] tokens)
    {
        int total = 0;
        foreach (string token in tokens)
        {
            int rank = ScoreToken(region, token);
            if (rank < 0)
            {
                return -1;
            }

            total += rank;
        }

        return total;
    }

    /// <summary>计算条目对单个关键词的匹配档次。</summary>
    /// <param name="region">区划条目。</param>
    /// <param name="token">查询关键词。</param>
    /// <returns>0 至 5 为相关度档次，-1 表示不匹配。</returns>
    private static int ScoreToken(AdministrativeRegion region, string token)
    {
        if (string.Equals(region.ShortName, token, StringComparison.Ordinal))
        {
            return 0;
        }

        if (string.Equals(region.Province, token, StringComparison.Ordinal)
            || string.Equals(region.City, token, StringComparison.Ordinal)
            || string.Equals(region.District, token, StringComparison.Ordinal))
        {
            return 1;
        }

        if (IsAllDigits(token) && region.Code.StartsWith(token, StringComparison.Ordinal))
        {
            return 1;
        }

        if (region.Province.StartsWith(token, StringComparison.Ordinal)
            || region.City.StartsWith(token, StringComparison.Ordinal)
            || region.District.StartsWith(token, StringComparison.Ordinal))
        {
            return 2;
        }

        if (region.FullName.Contains(token, StringComparison.Ordinal))
        {
            return 3;
        }

        // 不带空格的完整名（如「浙江省杭州市西湖区」）同样可以命中。
        if (string.Concat(region.Province, region.City, region.District)
            .Contains(token, StringComparison.Ordinal))
        {
            return 4;
        }

        return ContainsNormalized(region, token) ? 5 : -1;
    }

    /// <summary>按剥离行政级别后缀后的名称判断关键词是否命中。</summary>
    /// <param name="region">区划条目。</param>
    /// <param name="token">查询关键词。</param>
    /// <returns>任一级名称去后缀后包含该关键词时为 <see langword="true"/>。</returns>
    private static bool ContainsNormalized(AdministrativeRegion region, string token)
    {
        string normalizedToken = RegionName.Normalize(token);
        if (normalizedToken.Length == 0)
        {
            return false;
        }

        return Contains(region.Province, normalizedToken)
            || Contains(region.City, normalizedToken)
            || Contains(region.District, normalizedToken);

        static bool Contains(string value, string keyword)
            => value.Length > 0
                && RegionName.Normalize(value).Contains(keyword, StringComparison.Ordinal);
    }

    /// <summary>判断文本是否全部由阿拉伯数字组成。</summary>
    /// <param name="value">待判断的文本。</param>
    /// <returns>非空且每个字符都是阿拉伯数字时为 <see langword="true"/>。</returns>
    private static bool IsAllDigits(string value)
    {
        if (value.Length == 0)
        {
            return false;
        }

        foreach (char ch in value)
        {
            if (!char.IsAsciiDigit(ch))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>检索结果与排序依据。</summary>
    /// <param name="Region">命中的区划条目。</param>
    /// <param name="Score">匹配总分，越小越相关。</param>
    /// <param name="Index">在目录中的原始序号，用于同分时保持官方顺序。</param>
    private readonly record struct RegionMatch(AdministrativeRegion Region, int Score, int Index);

    /// <summary>自动定位匹配时参与比较的层级。</summary>
    private enum RegionMatchLevel
    {
        /// <summary>地级市名称。</summary>
        City,

        /// <summary>区县名称，覆盖普通区县与省直辖县级行政区。</summary>
        District,

        /// <summary>省级名称，只用于没有市级段的直辖市、特别行政区与省直辖行政单位的条目。</summary>
        Province,
    }
}
