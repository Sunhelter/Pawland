using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using Pawland.Core.Weather;

namespace Pawland.Core.Location;

/// <summary>
/// 中国大陆内置区划目录（ADR-0007）：首次访问时解析嵌入式 gzip 压缩的 TSV，
/// 之后全程只在内存中检索，不发起任何网络请求。
/// </summary>
/// <remarks>
/// <para>数据由 <c>tools/build_mainland_regions.py</c> 离线生成，列为
/// <c>code / province / city / district / pinyin / pinyin_short / latitude / longitude</c>，
/// 首行为 <c>#</c> 开头的说明行；拼音列按层级用竖线分隔。</para>
/// <para>检索同时覆盖中文层级名、六位代码、全拼与简拼。拼音只按层级边界比较：与某一级完全相等
/// 或以某一级开头，因此「hangzhou」「hz」都能命中杭州市的区县，而「us」不会命中「xushui」
/// 这类音节内部片段。</para>
/// <para>同分结果保持区划代码顺序，保证同一关键词的结果稳定。</para>
/// <para>自动定位匹配沿用与天气模块相同的行政区名归一化（<see cref="RegionName"/>），
/// 使「浙江」与「浙江省」、「杭州」与「杭州市」指向同一地区。</para>
/// </remarks>
public sealed class MainlandRegionCatalog : IMainlandRegionCatalog
{
    /// <summary>嵌入式数据的默认资源名。</summary>
    public const string DefaultResourceName = "Pawland.Core.Location.Data.mainland-regions.tsv.gz";

    /// <summary>TSV 每行的字段数。</summary>
    private const int FieldCount = 8;

    /// <summary>拼音列中层级之间的分隔符。</summary>
    private const char PinyinSeparator = '|';

    /// <summary>检索关键词的分隔符：空格、各类空白与中英文逗号。</summary>
    private static readonly char[] TokenSeparators = [' ', '\t', '\r', '\n', '\u3000', ',', '，'];

    /// <summary>表示不匹配的档次。</summary>
    private const int NoMatch = -1;

    /// <summary>区划代码完全相等的档次。</summary>
    private const int ScoreCodeExact = 0;

    /// <summary>区划代码前缀命中的档次。</summary>
    private const int ScoreCodePrefix = 5;

    /// <summary>省名、市名或区县名完全相等的起始档次，逐级加一。</summary>
    private const int ScoreNameExactBase = 10;

    /// <summary>省名、市名或区县名前缀命中的起始档次，逐级加一。</summary>
    private const int ScoreNamePrefixBase = 20;

    /// <summary>单级拼音完全相等的档次。</summary>
    private const int ScorePinyinExact = 15;

    /// <summary>单级拼音前缀命中的档次。</summary>
    private const int ScorePinyinPrefix = 25;

    /// <summary>展示名包含关键词的档次。</summary>
    private const int ScoreFullNameContains = 40;

    /// <summary>省市区拼接文本包含关键词的档次。</summary>
    private const int ScoreConcatContains = 50;

    /// <summary>归一化文本包含关键词的档次。</summary>
    private const int ScoreNormalizedContains = 60;

    /// <summary>省级层级序号。</summary>
    private const int ProvinceLevel = 0;

    /// <summary>市级层级序号。</summary>
    private const int CityLevel = 1;

    /// <summary>区县级层级序号。</summary>
    private const int DistrictLevel = 2;

    private readonly Lazy<CatalogIndex> _index;

    /// <summary>用程序集内置的中国大陆区划数据构造目录。</summary>
    public MainlandRegionCatalog()
        : this(DefaultResourceName)
    {
    }

    /// <summary>用指定的嵌入式资源构造目录。</summary>
    /// <param name="resourceName">嵌入资源名。</param>
    /// <exception cref="ArgumentException"><paramref name="resourceName"/> 为空或仅含空白。</exception>
    public MainlandRegionCatalog(string resourceName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceName);

        _index = new Lazy<CatalogIndex>(
            () => BuildIndex(LoadEmbedded(resourceName)),
            LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>用调用方提供的条目构造目录，供不依赖嵌入资源的场景使用。</summary>
    /// <param name="regions">区划条目，按入参顺序参与检索。</param>
    /// <exception cref="ArgumentNullException"><paramref name="regions"/> 为 <see langword="null"/>。</exception>
    public MainlandRegionCatalog(IReadOnlyList<MainlandRegion> regions)
    {
        ArgumentNullException.ThrowIfNull(regions);

        _index = new Lazy<CatalogIndex>(
            () => BuildIndex(regions),
            LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <inheritdoc />
    public int Count => _index.Value.Regions.Count;

    /// <inheritdoc />
    public IReadOnlyList<MainlandRegion> Regions => _index.Value.Regions;

    /// <inheritdoc />
    public MainlandRegion? FindByCode(string? code)
    {
        if (code is null || !LocationPlace.IsValidRegionCode(code))
        {
            return null;
        }

        return _index.Value.ByCode.TryGetValue(code, out MainlandRegion? region) ? region : null;
    }

    /// <inheritdoc />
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

    /// <inheritdoc />
    public MainlandRegion? MatchCity(string city, string? province)
    {
        if (string.IsNullOrWhiteSpace(city))
        {
            return null;
        }

        string cityText = city.Trim();

        // 存在省名时先限定同省，避免跨省同名地区误匹配；同省无匹配时再放开省名重试，
        // 覆盖出口 IP 归属省与目录省名写法不一致的情形。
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

    /// <summary>解析 TSV 内容为区划条目。</summary>
    /// <param name="stream">UTF-8 编码的 TSV 数据流，本方法不负责释放。</param>
    /// <returns>按区划代码升序排列的条目；非法行被跳过。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> 为 <see langword="null"/>。</exception>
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

    /// <summary>从程序集读取并解压内置数据。</summary>
    /// <param name="resourceName">嵌入资源名。</param>
    /// <returns>解析后的条目。</returns>
    /// <exception cref="InvalidOperationException">资源缺失或内容为空。</exception>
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

    /// <summary>构建检索条目、展示列表与代码索引，不可用的条目在此丢弃。</summary>
    /// <param name="regions">区划条目。</param>
    /// <returns>索引对象。</returns>
    private static CatalogIndex BuildIndex(IReadOnlyList<MainlandRegion> regions)
    {
        var entries = new List<CatalogEntry>(regions.Count);
        var visible = new List<MainlandRegion>(regions.Count);
        var byCode = new Dictionary<string, MainlandRegion>(regions.Count, StringComparer.Ordinal);

        foreach (MainlandRegion region in regions)
        {
            if (region is null || !region.IsValid || byCode.ContainsKey(region.Code))
            {
                continue;
            }

            byCode.Add(region.Code, region);
            visible.Add(region);
            entries.Add(CreateEntry(region));
        }

        return new CatalogIndex(entries, visible, byCode);
    }

    /// <summary>把区划条目展开为检索用的拼音分段。</summary>
    /// <param name="region">区划条目。</param>
    /// <returns>带拼音分段的检索条目。</returns>
    private static CatalogEntry CreateEntry(MainlandRegion region)
    {
        return new CatalogEntry(
            region,
            SplitPinyin(region.Pinyin),
            SplitPinyin(region.PinyinShort));
    }

    /// <summary>按竖线拆分拼音列。</summary>
    /// <param name="value">拼音列原文。</param>
    /// <returns>各层级的拼音；空列返回空数组。</returns>
    private static string[] SplitPinyin(string value)
        => string.IsNullOrWhiteSpace(value)
            ? []
            : value.Split(
                PinyinSeparator,
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>按城市名查找条目，遍历顺序即区划代码顺序。</summary>
    /// <param name="city">城市名。</param>
    /// <param name="province">限定省份；为 <see langword="null"/> 时不限定。</param>
    /// <returns>首条匹配条目；无匹配时为 <see langword="null"/>。</returns>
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

    /// <summary>判断条目是否指向给定城市。</summary>
    /// <param name="region">区划条目。</param>
    /// <param name="city">城市名。</param>
    /// <returns>市级名匹配时为 <see langword="true"/>；没有市级段时按省级名、再按区县名匹配。</returns>
    private static bool MatchesCityName(MainlandRegion region, string city)
    {
        if (region.City.Length > 0)
        {
            return RegionName.Matches(region.City, city);
        }

        // 直辖市没有市级段，按省级名匹配即取该市代码序首项区县。
        return RegionName.Matches(region.Province, city)
            || (region.District.Length > 0 && RegionName.Matches(region.District, city));
    }

    /// <summary>计算条目对所有关键词的匹配总分，任一词不匹配即淘汰。</summary>
    /// <param name="entry">检索条目。</param>
    /// <param name="tokens">查询关键词。</param>
    /// <returns>总分，越小越相关；不匹配时为 -1。</returns>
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

    /// <summary>计算条目对单个关键词的匹配档次。</summary>
    /// <param name="entry">检索条目。</param>
    /// <param name="token">查询关键词。</param>
    /// <returns>相关度档次，越小越靠前；<c>-1</c> 表示不匹配。</returns>
    /// <remarks>
    /// 档次由「匹配强度 × 行政层级」共同决定：完全相等强于前缀，前缀强于包含；
    /// 同一强度下层级越粗越靠前。这样「西安」先给出西安市，「西安区」这类同名市辖区排在后面，
    /// 而不是依赖区划代码顺序。
    /// </remarks>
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

        // 不带空格的完整名（如「浙江省杭州市西湖区」）同样可以命中。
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

    /// <summary>按省、市、区县三级给出名称匹配档次。</summary>
    /// <param name="region">待匹配的区划。</param>
    /// <param name="token">查询关键词。</param>
    /// <returns>相关度档次；三级都不匹配时为 <see cref="NoMatch"/>。</returns>
    private static int ScoreNameLevel(MainlandRegion region, string token)
    {
        int best = MatchLevel(region.Province, token, ProvinceLevel);
        best = Better(best, MatchLevel(region.City, token, CityLevel));
        best = Better(best, MatchLevel(region.District, token, DistrictLevel));

        return best;
    }

    /// <summary>在两条档次里取更靠前的一条。</summary>
    /// <param name="current">当前档次。</param>
    /// <param name="candidate">候选档次。</param>
    /// <returns>更小且有效的档次；两者都无效时为 <see cref="NoMatch"/>。</returns>
    private static int Better(int current, int candidate)
    {
        if (candidate == NoMatch)
        {
            return current;
        }

        return current == NoMatch || candidate < current ? candidate : current;
    }

    /// <summary>计算单个层级名称的匹配档次。</summary>
    /// <param name="text">该层级的名称，如「西安市」「西湖区」。</param>
    /// <param name="token">查询关键词。</param>
    /// <param name="level">层级序号：省 <c>0</c>、市 <c>1</c>、区县 <c>2</c>。</param>
    /// <returns>相关度档次；不匹配时为 <see cref="NoMatch"/>。</returns>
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

    /// <summary>计算拼音匹配档次。</summary>
    /// <param name="entry">检索条目。</param>
    /// <param name="token">查询关键词。</param>
    /// <returns><see cref="ScorePinyinExact"/> 为单级完全相等，<see cref="ScorePinyinPrefix"/> 为单级前缀；关键词不是纯拼音或未命中时为 <see cref="NoMatch"/>。</returns>
    /// <remarks>
    /// 只在层级边界上比较：关键词必须与某一级拼音完全相等，或是某一级拼音的前缀。
    /// 不做整串任意子串匹配，避免「us」命中「xushui」、「ny」命中「shunyi」这类音节内部片段。
    /// </remarks>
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

    /// <summary>判断拼音分段中是否存在等于关键词或以关键词开头的层级。</summary>
    /// <param name="levels">各层级拼音。</param>
    /// <param name="token">小写关键词。</param>
    /// <param name="exact">为 <see langword="true"/> 时要求完全相等，否则允许前缀匹配。</param>
    /// <returns>存在匹配层级时为 <see langword="true"/>。</returns>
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

    /// <summary>判断关键词是否可能是拼音：只由 ASCII 字母组成。</summary>
    /// <param name="token">小写关键词。</param>
    /// <returns>全部字符为 <c>a</c> 至 <c>z</c> 时为 <see langword="true"/>。</returns>
    private static bool IsPinyinToken(string token)
    {
        if (token.Length == 0)
        {
            return false;
        }

        foreach (char ch in token)
        {
            if (ch is < 'a' or > 'z')
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>按剥离行政级别后缀后的名称判断关键词是否命中。</summary>
    /// <param name="region">区划条目。</param>
    /// <param name="token">查询关键词。</param>
    /// <returns>任一级名称去后缀后包含该关键词时为 <see langword="true"/>。</returns>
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
    /// <param name="Index">在目录中的原始序号，用于同分时保持区划代码顺序。</param>
    private readonly record struct RegionMatch(MainlandRegion Region, int Score, int Index);

    /// <summary>检索用的条目：区划条目与其拼音分段。</summary>
    /// <param name="Region">区划条目。</param>
    /// <param name="PinyinLevels">逐级全拼。</param>
    /// <param name="PinyinShortLevels">逐级简拼。</param>
    private sealed record CatalogEntry(
        MainlandRegion Region,
        string[] PinyinLevels,
        string[] PinyinShortLevels);

    /// <summary>目录条目、展示列表与代码索引。</summary>
    /// <param name="Entries">按区划代码升序排列的检索条目。</param>
    /// <param name="Regions">按区划代码升序排列的展示条目。</param>
    /// <param name="ByCode">按区划代码索引的条目。</param>
    private sealed record CatalogIndex(
        IReadOnlyList<CatalogEntry> Entries,
        IReadOnlyList<MainlandRegion> Regions,
        Dictionary<string, MainlandRegion> ByCode);
}
