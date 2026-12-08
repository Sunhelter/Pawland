using Pawland.Core.Location;

namespace Pawland.Tests;

/// <summary>
/// 内置中国大陆区县级对照表的加载、完整性与检索测试（ADR-0007）：全部基于嵌入式数据离线运行。
/// </summary>
public sealed class MainlandRegionCatalogTests
{
    private readonly MainlandRegionCatalog _catalog = new();

    [Fact]
    public void Regions_LoadsEmbeddedTableWithinExpectedSize()
    {
        Assert.InRange(_catalog.Count, 2800, 3000);
        Assert.Equal(31, _catalog.Regions.Select(region => region.Province).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Regions_AllEntriesHaveValidCodeAndCoordinate()
    {
        foreach (MainlandRegion region in _catalog.Regions)
        {
            Assert.True(LocationPlace.IsValidRegionCode(region.Code), $"区划代码不合法：{region.Code}");
            Assert.True(region.IsValid, $"条目不可用：{region.Code} {region.FullName}");

            // 中国大陆范围内的合理经纬度，覆盖南沙群岛到漠河。
            Assert.InRange(region.Latitude, 3.5, 54.0);
            Assert.InRange(region.Longitude, 73.0, 136.0);
            Assert.NotEmpty(region.Pinyin);
            Assert.NotEmpty(region.PinyinShort);
        }

        Assert.Equal(_catalog.Count, _catalog.Regions.Select(region => region.Code).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Regions_ExcludeOtherRegionsAndVirtualAggregation()
    {
        string[] excludedProvinces = ["香港特别行政区", "澳门特别行政区", "台湾省"];
        Assert.DoesNotContain(_catalog.Regions, region => excludedProvinces.Contains(region.Province, StringComparer.Ordinal));

        Assert.DoesNotContain(_catalog.Regions, region => region.District is "市辖区" or "县");
        Assert.DoesNotContain(_catalog.Regions, region => region.City is "市辖区" or "县");

        // 市级与区县级不得重复：省直辖县级行政区与不设区的地级市只保留市级段。
        Assert.DoesNotContain(
            _catalog.Regions,
            region => region.City.Length > 0 && string.Equals(region.City, region.District, StringComparison.Ordinal));

        // 直辖市没有市级段，区县直接挂在省级下。
        Assert.All(
            _catalog.Regions.Where(region => region.Province is "北京市" or "天津市" or "上海市" or "重庆市"),
            region => Assert.Empty(region.City));
    }

    [Theory]
    [InlineData("330106", "浙江省", "杭州市", "西湖区", "浙江省 杭州市 西湖区", "西湖区")]
    [InlineData("110105", "北京市", "", "朝阳区", "北京市 朝阳区", "朝阳区")]
    [InlineData("441900", "广东省", "东莞市", "", "广东省 东莞市", "东莞市")]
    [InlineData("429004", "湖北省", "仙桃市", "", "湖北省 仙桃市", "仙桃市")]
    [InlineData("429021", "湖北省", "神农架林区", "", "湖北省 神农架林区", "神农架林区")]
    public void Regions_TypicalSamplesAreNormalized(
        string code,
        string province,
        string city,
        string district,
        string fullName,
        string shortName)
    {
        MainlandRegion region = Assert.IsType<MainlandRegion>(_catalog.FindByCode(code));

        Assert.Equal(province, region.Province);
        Assert.Equal(city, region.City);
        Assert.Equal(district, region.District);
        Assert.Equal(fullName, region.FullName);
        Assert.Equal(shortName, region.ShortName);
    }

    [Fact]
    public void FindByCode_WithInvalidCode_ReturnsNull()
    {
        Assert.Null(_catalog.FindByCode(null));
        Assert.Null(_catalog.FindByCode("33010"));
        Assert.Null(_catalog.FindByCode("33010X"));
        Assert.Null(_catalog.FindByCode("999999"));
    }

    [Fact]
    public void Search_ByDistrictName_ReturnsTargetFirst()
    {
        IReadOnlyList<MainlandRegion> results = _catalog.Search("西湖区");

        Assert.NotEmpty(results);
        Assert.Equal("330106", results[0].Code);
        Assert.Equal("浙江省 杭州市 西湖区", results[0].FullName);
    }

    [Fact]
    public void Search_ByProvinceAndCity_ReturnsOnlyThatCity()
    {
        IReadOnlyList<MainlandRegion> results = _catalog.Search("浙江省 杭州市", maxResults: 100);

        Assert.NotEmpty(results);
        Assert.All(results, region => Assert.Equal("杭州市", region.City));
    }

    [Fact]
    public void Search_ByCityName_PutsThatCityBeforeSameNamedDistrict()
    {
        // 「西安」既是陕西省西安市的名字，也撞上吉林、黑龙江的两个同名市辖区：
        // 市级命中必须排在区县级命中之前，不能退化成区划代码顺序。
        List<MainlandRegion> results = [.. _catalog.Search("西安", maxResults: 20)];

        int cityIndex = results.FindIndex(region => string.Equals(region.City, "西安市", StringComparison.Ordinal));
        int districtIndex = results.FindIndex(region => string.Equals(region.ShortName, "西安区", StringComparison.Ordinal));

        Assert.True(cityIndex >= 0);
        Assert.True(districtIndex < 0 || cityIndex < districtIndex);
    }

    [Fact]
    public void Search_ByCityPrefix_PutsThatCityBeforeSameNamedDistrict()
    {
        // 市级前缀命中同样优先于区县级前缀命中。
        List<MainlandRegion> results = [.. _catalog.Search("杭州", maxResults: 20)];

        int cityIndex = results.FindIndex(region => string.Equals(region.City, "杭州市", StringComparison.Ordinal));

        // 杭州市整批排在最前，前面不应出现其他城市或同名区县。
        Assert.Equal(0, cityIndex);
        Assert.All(results, region => Assert.Equal("杭州市", region.City));
    }

    [Fact]
    public void Search_ByRegionCode_ReturnsTarget()
    {
        IReadOnlyList<MainlandRegion> results = _catalog.Search("330106");

        Assert.Equal("330106", results[0].Code);
    }

    [Fact]
    public void Search_ByFullPinyin_FindsDistrict()
    {
        IReadOnlyList<MainlandRegion> results = _catalog.Search("xihu");

        Assert.Contains(results, region => region.Code == "330106");
    }

    [Fact]
    public void Search_ByCityPinyin_PutsThatCityFirst()
    {
        IReadOnlyList<MainlandRegion> results = _catalog.Search("hangzhou", maxResults: 8);

        Assert.NotEmpty(results);

        // 单级拼音命中排在前面，默认结果全部来自杭州市，而不是拼音以 zh 开头的其他城市。
        Assert.All(results, region => Assert.Equal("杭州市", region.City));
    }

    [Fact]
    public void Search_BySyllableInitials_FindsHangzhouDistricts()
    {
        // 简拼为逐字首字母：杭州市写作 hz，西湖区写作 xh。
        IReadOnlyList<MainlandRegion> results = _catalog.Search("hz", maxResults: 20);

        Assert.Contains(results, region => region.Code == "330106");

        // 郑州写作 zz，不会被 hz 命中。
        Assert.DoesNotContain(results, region => string.Equals(region.City, "郑州市", StringComparison.Ordinal));
    }

    [Fact]
    public void Search_BySyllableInitials_FindsDistrict()
    {
        IReadOnlyList<MainlandRegion> results = _catalog.Search("xh", maxResults: 20);

        Assert.Contains(results, region => region.Code == "330106");
    }

    [Theory]
    [InlineData("ushui")]
    [InlineData("unyi")]
    [InlineData("angzho")]
    public void Search_BySyllableInteriorFragment_DoesNotMatch(string query)
    {
        // 只在层级边界比较，不命中「xushui」「shunyi」这类音节内部或跨级的片段。
        Assert.Empty(_catalog.Search(query, maxResults: 20));
    }

    [Fact]
    public void Search_WithoutMatch_ReturnsEmpty()
    {
        Assert.Empty(_catalog.Search("不存在的占位地名"));
        Assert.Empty(_catalog.Search("   "));
        Assert.Empty(_catalog.Search("西湖区", maxResults: 0));
    }

    [Fact]
    public void MatchCity_WhenOnlyCityIsKnown_ReturnsFirstDistrictByCode()
    {
        MainlandRegion region = Assert.IsType<MainlandRegion>(_catalog.MatchCity("杭州", "浙江"));

        Assert.Equal("浙江省", region.Province);
        Assert.Equal("杭州市", region.City);
        Assert.Equal("上城区", region.District);
        Assert.Equal("330102", region.Code);
    }

    [Fact]
    public void MatchCity_ForMunicipality_ReturnsFirstDistrictByCode()
    {
        MainlandRegion region = Assert.IsType<MainlandRegion>(_catalog.MatchCity("北京", "北京"));

        Assert.Equal("北京市", region.Province);
        Assert.Empty(region.City);
        Assert.Equal("东城区", region.District);
        Assert.Equal("110101", region.Code);
    }

    [Fact]
    public void MatchCity_ForCityWithoutDistricts_ReturnsCityItself()
    {
        MainlandRegion region = Assert.IsType<MainlandRegion>(_catalog.MatchCity("东莞", "广东"));

        Assert.Equal("广东省", region.Province);
        Assert.Equal("东莞市", region.City);
        Assert.Empty(region.District);
        Assert.Equal("441900", region.Code);
        Assert.Equal("东莞市", region.ShortName);
    }

    [Fact]
    public void MatchCity_ForProvinceDirectCounty_ReturnsCountyItself()
    {
        MainlandRegion region = Assert.IsType<MainlandRegion>(_catalog.MatchCity("仙桃", "湖北"));

        Assert.Equal("湖北省", region.Province);
        Assert.Equal("仙桃市", region.City);
        Assert.Equal("429004", region.Code);
    }

    [Fact]
    public void MatchCity_AcceptsNameWithSuffixAndFallsBackWithoutProvince()
    {
        Assert.Equal("330102", Assert.IsType<MainlandRegion>(_catalog.MatchCity("杭州市", "浙江省")).Code);

        // 省名与目录写法不一致时不阻断匹配，放开省名后仍能命中。
        Assert.Equal("330102", Assert.IsType<MainlandRegion>(_catalog.MatchCity("杭州", "不存在的省")).Code);
    }

    [Fact]
    public void MatchCity_WhenCityUnknown_ReturnsNull()
    {
        Assert.Null(_catalog.MatchCity("不存在的占位城市", "浙江"));
        Assert.Null(_catalog.MatchCity("   ", null));
    }

    [Fact]
    public void ToPlace_ProducesMainlandPlaceWithRegionCode()
    {
        MainlandRegion region = Assert.IsType<MainlandRegion>(_catalog.FindByCode("330106"));
        LocationPlace place = Assert.IsType<LocationPlace>(region.ToPlace());

        Assert.True(place.IsValid);
        Assert.True(place.IsMainlandChina);
        Assert.Equal("330106", place.RegionCode);
        Assert.Equal("330106", place.LocationKey);
        Assert.Equal("浙江省 杭州市 西湖区", place.FullName);
        Assert.Equal("西湖区", place.ShortName);
        Assert.Equal(LocationPlace.MainlandTimeZone, place.TimeZone);
        Assert.Equal(region.Latitude, place.Latitude);
        Assert.Equal(region.Longitude, place.Longitude);
    }

    [Fact]
    public void Constructor_WithMissingResource_Throws()
    {
        Assert.Throws<InvalidOperationException>(() => new MainlandRegionCatalog("Pawland.Core.Location.Data.missing.tsv.gz").Count);
    }
}
