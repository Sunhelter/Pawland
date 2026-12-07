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
/// <para>检索同时覆盖中文层级名、六位代码、全拼与简拼。拼音先按单级精确匹配，再回退整串包含匹配，
/// 因此「hangzhou」优先命中杭州市的区县而不是拼音恰好包含该串的其他城市。</para>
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
        var matches = new List<RegionMatch>(entries.Count);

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
        string[] pinyinLevels = SplitPinyin(region.Pinyin);
        string[] pinyinShortLevels = SplitPinyin(region.PinyinShort);

        return new CatalogEntry(
            region,
            pinyinLevels,
            string.Concat(pinyinLevels),
            pinyinShortLevels,
            string.Concat(pinyinShortLevels));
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
    /// <returns>0 至 5 为相关度档次，-1 表示不匹配。</returns>
    private static int ScoreToken(CatalogEntry entry, string token)
    {
        MainlandRegion region = entry.Region;

        if (string.Equals(region.Code, token, StringComparison.Ordinal)
            || string.Equals(region.ShortName, token, StringComparison.Ordinal))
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

        int pinyinScore = ScorePinyin(entry, token);
        if (pinyinScore != NoMatch)
        {
            return pinyinScore;
        }

        return ContainsNormalized(region, token) ? 5 : NoMatch;
    }

    /// <summary>计算拼音匹配档次。</summary>
    /// <param name="entry">检索条目。</param>
    /// <param name="token">查询关键词。</param>
    /// <returns>2 至 5 为相关度档次；关键词不是纯拼音或未命中时为 -1。</returns>
    /// <remarks>单级拼音精确命中优先于整串包含，避免「hangzhou」被「changzhou」的拼音抢先命中。</remarks>
    private static int ScorePinyin(CatalogEntry entry, string token)
    {
        string pinyin = token.ToLowerInvariant();
        if (!IsPinyinToken(pinyin))
        {
            return NoMatch;
        }

        if (ContainsLevel(entry.PinyinLevels, pinyin, exact: true)
            || ContainsLevel(entry.PinyinShortLevels, pinyin, exact: true)
            || string.Equals(entry.PinyinText, pinyin, StringComparison.Ordinal)
            || string.Equals(entry.PinyinShortText, pinyin, StringComparison.Ordinal))
        {
            return 2;
        }

        if (ContainsLevel(entry.PinyinLevels, pinyin, exact: false)
            || ContainsLevel(entry.PinyinShortLevels, pinyin, exact: false)
            || entry.PinyinText.StartsWith(pinyin, StringComparison.Ordinal)
            || entry.PinyinText.EndsWith(pinyin, StringComparison.Ordinal)
            || entry.PinyinShortText.StartsWith(pinyin, StringComparison.Ordinal))
        {
            return 4;
        }

        if (entry.PinyinText.Contains(pinyin, StringComparison.Ordinal)
            || entry.PinyinShortText.Contains(pinyin, StringComparison.Ordinal))
        {
            return 5;
        }

        return NoMatch;
    }

    /// <summary>判断拼音分段中是否存在以关键词开头（或完全相等）的层级。</summary>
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
    /// <param name="PinyinText">整条路径全拼，层级之间不带分隔符。</param>
    /// <param name="PinyinShortLevels">逐级简拼。</param>
    /// <param name="PinyinShortText">整条路径简拼，层级之间不带分隔符。</param>
    private sealed record CatalogEntry(
        MainlandRegion Region,
        string[] PinyinLevels,
        string PinyinText,
        string[] PinyinShortLevels,
        string PinyinShortText);

    /// <summary>目录条目、展示列表与代码索引。</summary>
    /// <param name="Entries">按区划代码升序排列的检索条目。</param>
    /// <param name="Regions">按区划代码升序排列的展示条目。</param>
    /// <param name="ByCode">按区划代码索引的条目。</param>
    private sealed record CatalogIndex(
        IReadOnlyList<CatalogEntry> Entries,
        IReadOnlyList<MainlandRegion> Regions,
        Dictionary<string, MainlandRegion> ByCode);
}
