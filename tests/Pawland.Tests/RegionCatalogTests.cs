using Pawland.Core.Capsules;
using Pawland.Core.Weather;

namespace Pawland.Tests;

/// <summary>
/// 第一层行政区划目录的解析与归一化测试（ADR-0007）：普通省市区、直辖市去重、
/// 不设区的地级市、省直辖县级行政区、区县级封顶与本地关键词检索，全部离线运行。
/// </summary>
public sealed class RegionCatalogTests : IDisposable
{
    private const string CatalogPayload =
        """
        {
          "status": 200,
          "data": {
            "code": "",
            "name": "中华人民共和国",
            "level": 0,
            "children": [
              {
                "code": "110000", "name": "北京市", "level": 1,
                "children": [
                  {
                    "code": "110100", "name": "市辖区", "level": 2,
                    "children": [
                      { "code": "110105", "name": "朝阳区", "level": 3 },
                      { "code": "110101", "name": "东城区", "level": 3 }
                    ]
                  }
                ]
              },
              {
                "code": "220000", "name": "吉林省", "level": 1,
                "children": [
                  {
                    "code": "220100", "name": "长春市", "level": 2,
                    "children": [
                      { "code": "220104", "name": "朝阳区", "level": 3 }
                    ]
                  },
                  {
                    "code": "220200", "name": "吉林市", "level": 2,
                    "children": [
                      { "code": "220204", "name": "船营区", "level": 3 }
                    ]
                  }
                ]
              },
              {
                "code": "330000", "name": "浙江省", "level": 1,
                "children": [
                  {
                    "code": "330100", "name": "杭州市", "level": 2,
                    "children": [
                      { "code": "330102", "name": "上城区", "level": 3 },
                      { "code": "330106", "name": "西湖区", "level": 3 },
                      {
                        "code": "330108", "name": "滨江区", "level": 3,
                        "children": [
                          { "code": "330108001", "name": "西兴街道", "level": 4 }
                        ]
                      },
                      { "code": "330106", "name": "西湖区", "level": 3 },
                      { "code": "abc", "name": "异常区", "level": 3 },
                      { "code": "330110", "name": "余杭区" }
                    ]
                  }
                ]
              },
              {
                "code": "420000", "name": "湖北省", "level": 1,
                "children": [
                  {
                    "code": "429000", "name": "省直辖县级行政区划", "level": 2,
                    "children": [
                      { "code": "429004", "name": "仙桃市", "level": 3 }
                    ]
                  }
                ]
              },
              {
                "code": "440000", "name": "广东省", "level": 1,
                "children": [
                  {
                    "code": "441900", "name": "东莞市", "level": 2,
                    "children": [
                      { "code": "441900003", "name": "东城街道", "level": 4 }
                    ]
                  }
                ]
              }
            ]
          }
        }
        """;

    private readonly string _directory;
    private readonly string _cachePath;
    private readonly List<HttpClient> _clients = [];

    public RegionCatalogTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "PawlandTests", Guid.NewGuid().ToString("N"));
        _cachePath = Path.Combine(_directory, "regions.json");
    }

    public void Dispose()
    {
        foreach (HttpClient client in _clients)
        {
            client.Dispose();
        }

        try
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 临时目录清理失败不影响测试结论。
        }
    }

    [Fact]
    public void ParseCatalog_FlattensEveryLevelAndKeepsOfficialOrder()
    {
        IReadOnlyList<AdministrativeRegion> regions = McaRegionCatalogService.ParseCatalog(CatalogPayload);

        Assert.Collection(
            regions,
            region => AssertRegion(region, "110105", "北京市", "朝阳区", "北京市 朝阳区"),
            region => AssertRegion(region, "110101", "北京市", "东城区", "北京市 东城区"),
            region => AssertRegion(region, "220104", "吉林省", "朝阳区", "吉林省 长春市 朝阳区"),
            region => AssertRegion(region, "220204", "吉林省", "船营区", "吉林省 吉林市 船营区"),
            region => AssertRegion(region, "330102", "浙江省", "上城区", "浙江省 杭州市 上城区"),
            region => AssertRegion(region, "330106", "浙江省", "西湖区", "浙江省 杭州市 西湖区"),
            region => AssertRegion(region, "330108", "浙江省", "滨江区", "浙江省 杭州市 滨江区"),
            region => AssertRegion(region, "429004", "湖北省", "仙桃市", "湖北省 仙桃市"),
            region => AssertRegion(region, "441900", "广东省", "东莞市", "广东省 东莞市"));
    }

    [Fact]
    public void ParseCatalog_DropsVirtualAggregationAndStreetLevel()
    {
        IReadOnlyList<AdministrativeRegion> regions = McaRegionCatalogService.ParseCatalog(CatalogPayload);

        // 直辖市去掉虚拟的「市辖区」层，街道与镇级不下钻。
        Assert.DoesNotContain(regions, region => region.FullName.Contains("市辖区", StringComparison.Ordinal));
        Assert.DoesNotContain(regions, region => region.FullName.Contains("西兴街道", StringComparison.Ordinal));
        Assert.DoesNotContain(regions, region => region.FullName.Contains("东城街道", StringComparison.Ordinal));

        // 普通三级与直辖市共用同一扁平结构，直辖市仅保留两段。
        AdministrativeRegion municipality = Assert.Single(regions, region => region.Code == "110105");
        Assert.Equal(string.Empty, municipality.City);
        Assert.Equal(2, municipality.FullName.Split(' ').Length);
    }

    [Fact]
    public void ParseCatalog_DropsSameNameIntermediateCityLevel()
    {
        const string payload =
            """
            {
              "status": 200,
              "data": {
                "children": [
                  {
                    "code": "110000",
                    "name": "北京市",
                    "level": 1,
                    "children": [
                      {
                        "code": "110100",
                        "name": "北京市",
                        "level": 2,
                        "children": [
                          { "code": "110105", "name": "朝阳区", "level": 3 }
                        ]
                      }
                    ]
                  }
                ]
              }
            }
            """;

        IReadOnlyList<AdministrativeRegion> regions = McaRegionCatalogService.ParseCatalog(payload);

        AdministrativeRegion region = Assert.Single(regions);
        Assert.Equal("110105", region.Code);
        Assert.Equal("北京市", region.Province);
        Assert.Equal(string.Empty, region.City);
        Assert.Equal("朝阳区", region.District);
        Assert.Equal("北京市 朝阳区", region.FullName);
        Assert.Equal("朝阳区", region.ShortName);
    }

    [Fact]
    public void ParseCatalog_HandlesTwelveDigitCodesAndProvinceLevelDistricts()
    {
        const string payload =
            """
            {
              "status": 200,
              "data": {
                "children": [
                  {
                    "code": "110000000000",
                    "name": "北京市",
                    "level": 1,
                    "type": "直辖市",
                    "children": [
                      { "code": "110101000000", "name": "东城区", "level": 3, "type": "市辖区", "children": [] },
                      { "code": "110105000000", "name": "朝阳区", "level": 3, "type": "市辖区", "children": [] }
                    ]
                  },
                  {
                    "code": "420000000000",
                    "name": "湖北省",
                    "level": 1,
                    "children": [
                      {
                        "code": "420100000000",
                        "name": "武汉市",
                        "level": 2,
                        "children": [
                          { "code": "420102000000", "name": "江岸区", "level": 3, "children": [] }
                        ]
                      },
                      { "code": "429004000000", "name": "仙桃市", "level": 3, "type": "县级市", "children": [] }
                    ]
                  },
                  { "code": "810000000000", "name": "香港特别行政区", "level": 1, "children": [] },
                  { "code": "资料暂缺", "name": "台湾省", "level": 1, "children": null }
                ]
              }
            }
            """;

        IReadOnlyList<AdministrativeRegion> regions = McaRegionCatalogService.ParseCatalog(payload);

        Assert.Collection(
            regions,
            region => AssertRegion(region, "110101", "北京市", "东城区", "北京市 东城区"),
            region => AssertRegion(region, "110105", "北京市", "朝阳区", "北京市 朝阳区"),
            region => AssertRegion(region, "420102", "湖北省", "江岸区", "湖北省 武汉市 江岸区"),
            region => AssertRegion(region, "429004", "湖北省", "仙桃市", "湖北省 仙桃市"),
            region => AssertRegion(region, "810000", "香港特别行政区", "香港特别行政区", "香港特别行政区"));

        // 区划代码统一为六位，代码缺失的省级节点不生成条目。
        Assert.All(regions, region => Assert.Equal(AdministrativeRegion.CodeLength, region.Code.Length));
        Assert.DoesNotContain(regions, region => region.FullName.Contains("台湾省", StringComparison.Ordinal));
    }

    [Fact]
    public void ParseCatalog_DeduplicatesCodesAndSkipsInvalidNodes()
    {
        IReadOnlyList<AdministrativeRegion> regions = McaRegionCatalogService.ParseCatalog(CatalogPayload);

        Assert.Equal(9, regions.Count);
        Assert.Single(regions, region => region.Code == "330106");
        Assert.DoesNotContain(regions, region => region.FullName.Contains("异常区", StringComparison.Ordinal));
        Assert.DoesNotContain(regions, region => region.FullName.Contains("余杭区", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("""{ "status": 500, "data": { "children": [] } }""")]
    [InlineData("""{ "status": 200 }""")]
    [InlineData("""{ "status": 200, "data": { } }""")]
    [InlineData("""{ "status": 200, "data": { "children": {} } }""")]
    [InlineData("""{ "data": { "children": [] } }""")]
    [InlineData("{ not json")]
    [InlineData("")]
    public void ParseCatalog_RejectsInvalidEnvelope(string body)
        => Assert.Empty(McaRegionCatalogService.ParseCatalog(body));

    [Fact]
    public async Task Search_FiltersByAnyLevelAndRanksShortNameFirst()
    {
        McaRegionCatalogService service = CreateService(_ => HttpResponses.Json(CatalogPayload));
        await service.GetRegionsAsync(TestRuntime.Token);

        // 短名精确命中排在包含匹配前。
        IReadOnlyList<AdministrativeRegion> results = service.Search("西湖区");
        Assert.Equal("330106", Assert.Single(results).Code);

        // 市级关键词命中该市下全部区县，保持官方顺序。
        IReadOnlyList<AdministrativeRegion> hangzhou = service.Search("杭州市");
        Assert.Equal(["330102", "330106", "330108"], hangzhou.Select(region => region.Code).ToArray());

        // 多词过滤：省名 + 区县名。
        IReadOnlyList<AdministrativeRegion> scoped = service.Search("浙江 西湖");
        Assert.Equal("330106", Assert.Single(scoped).Code);

        // 空格分词：省名 + 区县名分别命中不同层级，行政后缀不影响匹配。
        Assert.Equal("330102", Assert.Single(service.Search("浙江 上城")).Code);

        // 不带空格的完整名与区划代码前缀同样可以检索。
        Assert.Equal("330106", Assert.Single(service.Search("浙江省杭州市西湖区")).Code);
        Assert.Contains(service.Search("4419"), region => region.Code == "441900");
    }

    [Fact]
    public async Task Search_RespectsResultLimitAndBlankQuery()
    {
        McaRegionCatalogService service = CreateService(_ => HttpResponses.Json(CatalogPayload));
        await service.GetRegionsAsync(TestRuntime.Token);

        Assert.Single(service.Search("杭州市", maxResults: 1));
        Assert.Empty(service.Search("杭州市", maxResults: 0));
        Assert.Empty(service.Search("   "));
        Assert.Empty(service.Search("不存在的地区"));
    }

    [Fact]
    public async Task MatchCity_TakesFirstDistrictOfOrdinaryCity()
    {
        McaRegionCatalogService service = await CreateLoadedServiceAsync();

        AdministrativeRegion? region = service.MatchCity("杭州", "浙江");

        Assert.NotNull(region);
        Assert.Equal("330102", region.Code);
        Assert.Equal("浙江省 杭州市 上城区", region.FullName);
    }

    [Fact]
    public async Task MatchCity_TakesFirstDistrictOfMunicipality()
    {
        McaRegionCatalogService service = await CreateLoadedServiceAsync();

        AdministrativeRegion? region = service.MatchCity("北京", "北京");

        Assert.NotNull(region);
        Assert.Equal("110105", region.Code);
        Assert.Equal("北京市 朝阳区", region.FullName);
    }

    [Fact]
    public async Task MatchCity_ReturnsSelfForDistrictlessCity()
    {
        McaRegionCatalogService service = await CreateLoadedServiceAsync();

        AdministrativeRegion? region = service.MatchCity("东莞市", "广东省");

        Assert.NotNull(region);
        Assert.Equal("441900", region.Code);
        Assert.Equal("广东省 东莞市", region.FullName);
    }

    [Fact]
    public async Task MatchCity_ReturnsSelfForProvinceAdministeredCountyCity()
    {
        McaRegionCatalogService service = await CreateLoadedServiceAsync();

        AdministrativeRegion? region = service.MatchCity("仙桃", "湖北");

        Assert.NotNull(region);
        Assert.Equal("429004", region.Code);
        Assert.Equal("湖北省 仙桃市", region.FullName);
    }

    [Fact]
    public async Task MatchCity_PrefersSameProvinceForDuplicateNames()
    {
        McaRegionCatalogService service = await CreateLoadedServiceAsync();

        AdministrativeRegion? beijing = service.MatchCity("朝阳", "北京");
        AdministrativeRegion? changchun = service.MatchCity("朝阳", "吉林");

        Assert.Equal("110105", Assert.IsType<AdministrativeRegion>(beijing).Code);
        Assert.Equal("220104", Assert.IsType<AdministrativeRegion>(changchun).Code);
    }

    [Fact]
    public async Task MatchCity_PrefersCityNameOverSameProvinceName()
    {
        McaRegionCatalogService service = await CreateLoadedServiceAsync();

        // 「吉林省 吉林市」的省名与市名相同：必须按市名命中，不能被同省长春市的区县抢走。
        AdministrativeRegion? region = service.MatchCity("吉林", "吉林");

        Assert.NotNull(region);
        Assert.Equal("220204", region.Code);
        Assert.Equal("吉林省 吉林市 船营区", region.FullName);
    }

    [Fact]
    public async Task MatchCity_NormalizesAdministrativeSuffix()
    {
        McaRegionCatalogService service = await CreateLoadedServiceAsync();

        AdministrativeRegion? region = service.MatchCity("杭州市", "浙江省");

        Assert.NotNull(region);
        Assert.Equal("330102", region.Code);
    }

    [Fact]
    public async Task MatchCity_ReturnsNullWhenCatalogHasNoMatch()
    {
        McaRegionCatalogService service = await CreateLoadedServiceAsync();

        Assert.Null(service.MatchCity("不存在的城市", "浙江"));
        Assert.Null(service.MatchCity("   ", null));
    }

    [Fact]
    public async Task MatchCity_DoesNotStripRepeatedAdministrativeSuffixes()
    {
        const string payload =
            """
            {
              "status": 200,
              "data": {
                "children": [
                  {
                    "code": "420000", "name": "湖北省", "level": 1,
                    "children": [
                      {
                        "code": "421000", "name": "荆州市", "level": 2,
                        "children": [
                          { "code": "421002", "name": "沙市区", "level": 3 }
                        ]
                      }
                    ]
                  },
                  {
                    "code": "350000", "name": "福建省", "level": 1,
                    "children": [
                      {
                        "code": "350400", "name": "三明市", "level": 2,
                        "children": [
                          { "code": "350405", "name": "沙县区", "level": 3 }
                        ]
                      }
                    ]
                  }
                ]
              }
            }
            """;
        McaRegionCatalogService service = CreateService(_ => HttpResponses.Json(payload));
        await service.GetRegionsAsync(TestRuntime.Token);

        // 「沙县区」只剥离一次后缀得到「沙县」，与「沙市区」的「沙市」不是同一地区。
        Assert.Equal("350405", Assert.IsType<AdministrativeRegion>(service.MatchCity("沙县区", null)).Code);
        Assert.Equal("421002", Assert.IsType<AdministrativeRegion>(service.MatchCity("沙市", null)).Code);
    }

    [Fact]
    public void AdministrativeRegion_BuildsDisplayNamesFromNonEmptyLevels()
    {
        var threeLevels = new AdministrativeRegion("330106", " 浙江省 ", " 杭州市 ", " 西湖区 ");
        Assert.Equal("浙江省 杭州市 西湖区", threeLevels.FullName);
        Assert.Equal("西湖区", threeLevels.ShortName);
        Assert.True(threeLevels.IsValid);

        var municipality = new AdministrativeRegion("110105", "北京市", string.Empty, "朝阳区");
        Assert.Equal("北京市 朝阳区", municipality.FullName);
        Assert.Equal("朝阳区", municipality.ShortName);

        var districtlessCity = new AdministrativeRegion("441900", "广东省", "东莞市", string.Empty);
        Assert.Equal("广东省 东莞市", districtlessCity.FullName);
        Assert.Equal("东莞市", districtlessCity.ShortName);

        var provinceOnly = new AdministrativeRegion("810000", "香港特别行政区", string.Empty, string.Empty);
        Assert.Equal("香港特别行政区", provinceOnly.FullName);
        Assert.Equal("香港特别行政区", provinceOnly.ShortName);
    }

    [Fact]
    public void AdministrativeRegion_SkipsRepeatedLevelName()
    {
        var region = new AdministrativeRegion("110105", "北京市", "北京市", "朝阳区");

        Assert.Equal("北京市 朝阳区", region.FullName);
    }

    [Theory]
    [InlineData("", "浙江省", "杭州市", "西湖区")]
    [InlineData("33010", "浙江省", "杭州市", "西湖区")]
    [InlineData("33010a", "浙江省", "杭州市", "西湖区")]
    [InlineData("330106", "", "", "")]
    public void AdministrativeRegion_RejectsInvalidCodeOrName(string code, string province, string city, string district)
    {
        AdministrativeRegion? region = AdministrativeRegion.TryCreate(code, province, city, district);

        Assert.Null(region);
        Assert.False(new AdministrativeRegion(code, province, city, district).IsValid);
    }

    /// <summary>断言一个区划条目的关键字段。</summary>
    private static void AssertRegion(
        AdministrativeRegion region,
        string code,
        string province,
        string shortName,
        string fullName)
    {
        Assert.Equal(code, region.Code);
        Assert.Equal(province, region.Province);
        Assert.Equal(shortName, region.ShortName);
        Assert.Equal(fullName, region.FullName);
        Assert.True(region.IsValid);
    }

    /// <summary>创建一个目录服务，缓存落在临时目录。</summary>
    private McaRegionCatalogService CreateService(Func<RecordedRequest, HttpResponseMessage> responder)
    {
        var client = new HttpClient(new RecordingHttpMessageHandler(responder));
        _clients.Add(client);
        var cache = new JsonFileCache<RegionCatalogCacheState>(
            _cachePath,
            CapsulesJsonContext.Default.RegionCatalogCacheState);

        return new McaRegionCatalogService(client, cache);
    }

    /// <summary>创建一个已载入目录的服务。</summary>
    private async Task<McaRegionCatalogService> CreateLoadedServiceAsync()
    {
        McaRegionCatalogService service = CreateService(_ => HttpResponses.Json(CatalogPayload));
        await service.GetRegionsAsync(TestRuntime.Token);
        return service;
    }
}
