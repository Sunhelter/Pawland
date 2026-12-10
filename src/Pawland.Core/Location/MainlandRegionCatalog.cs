using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using Pawland.Core.Weather;

namespace Pawland.Core.Location;

/// <summary>中国大陆内置区划目录契约（ADR-0007）：数据随程序集嵌入，全程离线检索。</summary>
public interface IMainlandRegionCatalog
{
    const int DefaultSearchResults = 8;

    int Count { get; }
    IReadOnlyList<MainlandRegion> Regions { get; }

    IReadOnlyList<MainlandRegion> Search(string query, int maxResults = DefaultSearchResults);
    MainlandRegion? FindByCode(string? code);
    MainlandRegion? MatchCity(string city, string? province);
}

/// <summary>内置对照表中的单条中国大陆区划条目（区县级封顶，坐标采用 <c>WGS-84</c>）。</summary>
public sealed class MainlandRegion
{
    public string Code { get; set; } = string.Empty;
    public string Province { get; set; } = string.Empty;
    public string City { get; set; } = string.Empty;
    public string District { get; set; } = string.Empty;

    /// <summary>逐级全拼（小写且以 <c>|</c> 分隔，如 <c>zhejiang|hangzhou|xihu</c>）。</summary>
    public string Pinyin { get; set; } = string.Empty;

    /// <summary>逐级简拼（首字母且以 <c>|</c> 分隔，如 <c>zj|hz|xh</c>）。</summary>
    public string PinyinShort { get; set; } = string.Empty;

    public double Latitude { get; set; }
    public double Longitude { get; set; }

    /// <summary>完整展示名：非空层级以空格连接，相邻同名层级仅保留一次。</summary>
    public string FullName
    {
        get
        {
            List<string> parts = [];
            AppendLevel(parts, Province);
            AppendLevel(parts, City);
            AppendLevel(parts, District);
            return string.Join(' ', parts);
        }
    }

    public string ShortName
    {
        get
        {
            if (District.Length > 0)
            {
                return District;
            }

            return City.Length > 0 ? City : Province;
        }
    }

    public bool IsValid
        => LocationPlace.IsValidRegionCode(Code)
            && LocationPlace.IsValidCoordinate(Latitude, Longitude)
            && ShortName.Length > 0;

    public LocationPlace? ToPlace()
        => LocationPlace.TryCreateForMainland(Code, FullName, ShortName, Latitude, Longitude);

    private static void AppendLevel(List<string> parts, string name)
    {
        if (name.Length == 0 || (parts.Count > 0 && string.Equals(parts[^1], name, StringComparison.Ordinal)))
        {
            return;
        }

        parts.Add(name);
    }
}

/// <summary>
/// 中国大陆内置区划目录（ADR-0007）：懒加载嵌入式 gzip 压缩 TSV，
/// 支持中文名、6 位代码与层级边界拼音检索（按「匹配强度 × 行政层级」排序）。
/// </summary>
public sealed class MainlandRegionCatalog : IMainlandRegionCatalog
{
    public const string DefaultResourceName = "Pawland.Core.Location.Data.mainland-regions.tsv.gz";

    private const int FieldCount = 8;
    private const char PinyinSeparator = '|';
    private static readonly char[] TokenSeparators = [' ', '\t', '\r', '\n', '\u3000', ',', '，'];

    private const int NoMatch = -1;
    private const int ScoreCodeExact = 0;
    private const int ScoreCodePrefix = 5;
    private const int ScoreNameExactBase = 10;
    private const int ScoreNamePrefixBase = 20;
    private const int ScorePinyinExact = 15;
    private const int ScorePinyinPrefix = 25;
    private const int ScoreFullNameContains = 40;
    private const int ScoreConcatContains = 50;
    private const int ScoreNormalizedContains = 60;

    private const int ProvinceLevel = 0;
    private const int CityLevel = 1;
    private const int DistrictLevel = 2;

    private readonly Lazy<CatalogIndex> _index;

    public MainlandRegionCatalog()
        : this(DefaultResourceName)
    {
    }

    public MainlandRegionCatalog(string resourceName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceName);

        _index = new Lazy<CatalogIndex>(
            () => BuildIndex(LoadEmbedded(resourceName)),
            LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public MainlandRegionCatalog(IReadOnlyList<MainlandRegion> regions)
    {
        ArgumentNullException.ThrowIfNull(regions);

        _index = new Lazy<CatalogIndex>(
            () => BuildIndex(regions),
            LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public int Count => _index.Value.Regions.Count;
    public IReadOnlyList<MainlandRegion> Regions => _index.Value.Regions;

    public MainlandRegion? FindByCode(string? code)
        => code is not null
            && LocationPlace.IsValidRegionCode(code)
            && _index.Value.ByCode.TryGetValue(code, out MainlandRegion? region)
            ? region
            : null;

    public IReadOnlyList<MainlandRegion> Search(string query, int maxResults = IMainlandRegionCatalog.DefaultSearchResults)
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

        IReadOnlyList<CatalogEntry> entries = _index.Value.Entries;
        var matches = new List<RegionMatch>(Math.Min(maxResults * 2, 64));

        for (int index = 0; index < entries.Count; index++)
        {
            int score = ScoreEntry(entries[index], tokens);
            if (score != NoMatch)
            {
                matches.Add(new RegionMatch(entries[index].Region, score, index));
            }
        }

        // 相关度优先，同分保持区划代码顺序。
        matches.Sort(static (left, right) => left.Score != right.Score
            ? left.Score.CompareTo(right.Score)
            : left.Index.CompareTo(right.Index));

        int count = Math.Min(maxResults, matches.Count);
        var results = new List<MainlandRegion>(count);
        for (int i = 0; i < count; i++)
        {
            results.Add(matches[i].Region);
        }

        return results;
    }

    public MainlandRegion? MatchCity(string city, string? province)
    {
        if (string.IsNullOrWhiteSpace(city))
        {
            return null;
        }

        string cityText = city.Trim();

        // 有省名时优先同省匹配以防跨省重名；未命中再放开省名，兼容出口 IP 省名差异。
        if (!string.IsNullOrWhiteSpace(province))
        {
            MainlandRegion? scoped = FindCity(cityText, province.Trim());
            if (scoped is not null)
            {
                return scoped;
            }
        }

        return FindCity(cityText, null);
    }

    public static IReadOnlyList<MainlandRegion> Parse(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        var regions = new List<MainlandRegion>();
        var codes = new HashSet<string>(StringComparer.Ordinal);

        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            string[] fields = line.Split('\t');
            if (fields.Length != FieldCount)
            {
                continue;
            }

            if (!double.TryParse(fields[6], NumberStyles.Float, CultureInfo.InvariantCulture, out double latitude)
                || !double.TryParse(fields[7], NumberStyles.Float, CultureInfo.InvariantCulture, out double longitude))
            {
                continue;
            }

            var region = new MainlandRegion
            {
                Code = fields[0],
                Province = fields[1],
                City = fields[2],
                District = fields[3],
                Pinyin = fields[4],
                PinyinShort = fields[5],
                Latitude = latitude,
                Longitude = longitude,
            };

            if (!region.IsValid || !codes.Add(region.Code))
            {
                continue;
            }

            regions.Add(region);
        }

        regions.Sort(static (left, right) => string.CompareOrdinal(left.Code, right.Code));
        return regions;
    }

    private static IReadOnlyList<MainlandRegion> LoadEmbedded(string resourceName)
    {
        Assembly assembly = typeof(MainlandRegionCatalog).Assembly;
        using Stream? resource = assembly.GetManifestResourceStream(resourceName);
        if (resource is null)
        {
            throw new InvalidOperationException($"未找到内置区划数据资源「{resourceName}」。");
        }

        using var decompressed = new GZipStream(resource, CompressionMode.Decompress);
        IReadOnlyList<MainlandRegion> regions = Parse(decompressed);
        if (regions.Count == 0)
        {
            throw new InvalidOperationException($"内置区划数据资源「{resourceName}」不包含可用条目。");
        }

        return regions;
    }

    private static CatalogIndex BuildIndex(IReadOnlyList<MainlandRegion> regions)
    {
        var entries = new List<CatalogEntry>(regions.Count);
        var visible = new List<MainlandRegion>(regions.Count);
        var byCode = new Dictionary<string, MainlandRegion>(regions.Count, StringComparer.Ordinal);

        foreach (MainlandRegion region in regions)
        {
            if (region is null || !region.IsValid || !byCode.TryAdd(region.Code, region))
            {
                continue;
            }

            visible.Add(region);
            entries.Add(new CatalogEntry(region, SplitPinyin(region.Pinyin), SplitPinyin(region.PinyinShort)));
        }

        return new CatalogIndex(entries, visible, byCode);
    }

    private static string[] SplitPinyin(string value)
        => string.IsNullOrWhiteSpace(value)
            ? []
            : value.Split(
                PinyinSeparator,
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private MainlandRegion? FindCity(string city, string? province)
    {
        foreach (MainlandRegion region in Regions)
        {
            if (province is not null && !RegionName.Matches(region.Province, province))
            {
                continue;
            }

            if (MatchesCityName(region, city))
            {
                return region;
            }
        }

        return null;
    }

    private static bool MatchesCityName(MainlandRegion region, string city)
    {
        if (region.City.Length > 0)
        {
            return RegionName.Matches(region.City, city);
        }

        // 直辖市无市级段，按省级名匹配即取该市代码序首项区县。
        return RegionName.Matches(region.Province, city)
            || (region.District.Length > 0 && RegionName.Matches(region.District, city));
    }

    private static int ScoreEntry(CatalogEntry entry, string[] tokens)
    {
        int total = 0;
        foreach (string token in tokens)
        {
            int rank = ScoreToken(entry, token);
            if (rank == NoMatch)
            {
                return NoMatch;
            }

            total += rank;
        }

        return total;
    }

    /// <summary>按「匹配强度 × 行政层级」计分，使同强度下层级越粗越靠前。</summary>
    private static int ScoreToken(CatalogEntry entry, string token)
    {
        MainlandRegion region = entry.Region;

        if (string.Equals(region.Code, token, StringComparison.Ordinal))
        {
            return ScoreCodeExact;
        }

        if (IsAllDigits(token) && region.Code.StartsWith(token, StringComparison.Ordinal))
        {
            return ScoreCodePrefix;
        }

        int nameScore = ScoreNameLevel(region, token);
        if (nameScore != NoMatch)
        {
            return nameScore;
        }

        if (region.FullName.Contains(token, StringComparison.Ordinal))
        {
            return ScoreFullNameContains;
        }

        if (string.Concat(region.Province, region.City, region.District)
            .Contains(token, StringComparison.Ordinal))
        {
            return ScoreConcatContains;
        }

        int pinyinScore = ScorePinyin(entry, token);
        if (pinyinScore != NoMatch)
        {
            return pinyinScore;
        }

        return ContainsNormalized(region, token) ? ScoreNormalizedContains : NoMatch;
    }

    private static int ScoreNameLevel(MainlandRegion region, string token)
    {
        int best = MatchLevel(region.Province, token, ProvinceLevel);
        best = Better(best, MatchLevel(region.City, token, CityLevel));
        return Better(best, MatchLevel(region.District, token, DistrictLevel));
    }

    private static int Better(int current, int candidate)
    {
        if (candidate == NoMatch)
        {
            return current;
        }

        return current == NoMatch || candidate < current ? candidate : current;
    }

    private static int MatchLevel(string text, string token, int level)
    {
        if (text.Length == 0)
        {
            return NoMatch;
        }

        if (string.Equals(text, token, StringComparison.Ordinal))
        {
            return ScoreNameExactBase + level;
        }

        return text.StartsWith(token, StringComparison.Ordinal) ? ScoreNamePrefixBase + level : NoMatch;
    }

    /// <summary>仅在层级边界上比较拼音，避免音节内部子串误匹配。</summary>
    private static int ScorePinyin(CatalogEntry entry, string token)
    {
        string pinyin = token.ToLowerInvariant();
        if (!IsPinyinToken(pinyin))
        {
            return NoMatch;
        }

        if (ContainsLevel(entry.PinyinLevels, pinyin, exact: true)
            || ContainsLevel(entry.PinyinShortLevels, pinyin, exact: true))
        {
            return ScorePinyinExact;
        }

        return ContainsLevel(entry.PinyinLevels, pinyin, exact: false)
            || ContainsLevel(entry.PinyinShortLevels, pinyin, exact: false)
            ? ScorePinyinPrefix
            : NoMatch;
    }

    private static bool ContainsLevel(string[] levels, string token, bool exact)
    {
        foreach (string level in levels)
        {
            if (exact
                ? string.Equals(level, token, StringComparison.Ordinal)
                : level.StartsWith(token, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsPinyinToken(string token)
        => token.Length > 0 && !token.AsSpan().ContainsAnyExceptInRange('a', 'z');

    private static bool ContainsNormalized(MainlandRegion region, string token)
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

    private static bool IsAllDigits(string value)
        => value.Length > 0 && !value.AsSpan().ContainsAnyExceptInRange('0', '9');

    private readonly record struct RegionMatch(MainlandRegion Region, int Score, int Index);

    private sealed record CatalogEntry(
        MainlandRegion Region,
        string[] PinyinLevels,
        string[] PinyinShortLevels);

    private sealed record CatalogIndex(
        IReadOnlyList<CatalogEntry> Entries,
        IReadOnlyList<MainlandRegion> Regions,
        Dictionary<string, MainlandRegion> ByCode);
}
