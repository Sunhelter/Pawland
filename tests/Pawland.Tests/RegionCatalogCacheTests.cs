using Pawland.Core.Capsules;
using Pawland.Core.Weather;

namespace Pawland.Tests;

/// <summary>
/// 第一层行政区划目录的缓存与容错测试（ADR-0007）：1 天有效期、时钟回拨、刷新失败回退、
/// 损坏文件隔离与并发请求合并，全部使用自定义 <see cref="HttpMessageHandler"/> 离线运行。
/// </summary>
public sealed class RegionCatalogCacheTests : IDisposable
{
    private const string Payload =
        """
        {
          "status": 200,
          "data": {
            "children": [
              {
                "code": "330000", "name": "浙江省", "level": 1,
                "children": [
                  {
                    "code": "330100", "name": "杭州市", "level": 2,
                    "children": [
                      { "code": "330106", "name": "西湖区", "level": 3 }
                    ]
                  }
                ]
              },
              {
                "code": "440000", "name": "广东省", "level": 1,
                "children": [
                  { "code": "441900", "name": "东莞市", "level": 2 }
                ]
              }
            ]
          }
        }
        """;

    private readonly string _directory;
    private readonly string _cachePath;
    private readonly FakeClock _clock = new();
    private readonly List<HttpClient> _clients = [];

    public RegionCatalogCacheTests()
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
    public async Task GetRegionsAsync_FetchesOnceAndWritesCache()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(Payload));
        McaRegionCatalogService service = CreateService(handler);

        IReadOnlyList<AdministrativeRegion> first = await service.GetRegionsAsync(TestRuntime.Token);
        IReadOnlyList<AdministrativeRegion> second = await service.GetRegionsAsync(TestRuntime.Token);

        Assert.Equal(2, first.Count);
        Assert.Same(first, second);
        Assert.Equal(1, handler.CallCount);
        Assert.True(File.Exists(_cachePath));

        // 未过期时新实例直接复用磁盘缓存，不再请求目录接口。
        var reloadedHandler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(Payload));
        McaRegionCatalogService reloaded = CreateService(reloadedHandler);
        IReadOnlyList<AdministrativeRegion> fromDisk = await reloaded.GetRegionsAsync(TestRuntime.Token);

        Assert.Equal(2, fromDisk.Count);
        Assert.Equal(0, reloadedHandler.CallCount);
    }

    [Fact]
    public async Task GetRegionsAsync_WhenCacheOlderThanOneDay_Refreshes()
    {
        SaveCache(_clock.Now.AddHours(-25), CreateRegion("330106", "浙江省", "杭州市", "西湖区"));
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(Payload));
        McaRegionCatalogService service = CreateService(handler);

        IReadOnlyList<AdministrativeRegion> regions = await service.GetRegionsAsync(TestRuntime.Token);

        Assert.Equal(2, regions.Count);
        Assert.Equal(1, handler.CallCount);
        Assert.Equal(_clock.Now, ReadCache().FetchedAt);
    }

    [Fact]
    public async Task GetRegionsAsync_WhenTimestampIsInFuture_Refreshes()
    {
        // 拉取时刻晚于当前时间说明系统时钟回拨或缓存被改写，按过期处理。
        SaveCache(_clock.Now.AddHours(1), CreateRegion("330106", "浙江省", "杭州市", "西湖区"));
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(Payload));
        McaRegionCatalogService service = CreateService(handler);

        await service.GetRegionsAsync(TestRuntime.Token);

        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public async Task GetRegionsAsync_WhenRefreshFails_ReturnsStaleCache()
    {
        AdministrativeRegion staleRegion = CreateRegion("330106", "浙江省", "杭州市", "西湖区");
        DateTimeOffset fetchedAt = _clock.Now.AddDays(-3);
        SaveCache(fetchedAt, staleRegion);
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json("{}", System.Net.HttpStatusCode.InternalServerError));
        McaRegionCatalogService service = CreateService(handler);

        IReadOnlyList<AdministrativeRegion> regions = await service.GetRegionsAsync(TestRuntime.Token);

        // 接口不可用时继续使用过期目录，不阻塞本地检索与自动定位匹配。
        AdministrativeRegion region = Assert.Single(regions);
        Assert.Equal("330106", region.Code);
        Assert.Equal(fetchedAt, ReadCache().FetchedAt);
    }

    [Fact]
    public async Task GetRegionsAsync_WhenCacheIsCorrupt_QuarantinesAndRefetches()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(_cachePath, "{ broken");
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(Payload));
        McaRegionCatalogService service = CreateService(handler);

        IReadOnlyList<AdministrativeRegion> regions = await service.GetRegionsAsync(TestRuntime.Token);

        Assert.Equal(2, regions.Count);
        Assert.Equal(1, handler.CallCount);
        Assert.True(File.Exists(_cachePath + JsonFileCache<RegionCatalogCacheState>.CorruptFileSuffix));
        Assert.Equal(2, ReadCache().Regions.Count);
    }

    [Fact]
    public async Task GetRegionsAsync_ConcurrentCalls_ShareOneRequest()
    {
        var handler = new GatedHandler(Payload);
        McaRegionCatalogService service = CreateService(handler);

        // 全部调用都在首个拉取完成前发起，后续调用应复用同一个任务。
        Task<IReadOnlyList<AdministrativeRegion>>[] calls =
        [
            service.GetRegionsAsync(TestRuntime.Token),
            service.GetRegionsAsync(TestRuntime.Token),
            service.GetRegionsAsync(TestRuntime.Token),
            service.GetRegionsAsync(TestRuntime.Token),
        ];

        handler.Release();
        IReadOnlyList<AdministrativeRegion>[] results = await Task.WhenAll(calls);

        Assert.Equal(1, handler.CallCount);
        Assert.All(results, regions => Assert.Equal(2, regions.Count));
    }

    [Fact]
    public void Regions_LoadsDiskCacheWithoutNetwork()
    {
        SaveCache(_clock.Now.AddHours(-2), CreateRegion("330106", "浙江省", "杭州市", "西湖区"));
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(Payload));
        McaRegionCatalogService service = CreateService(handler);

        IReadOnlyList<AdministrativeRegion> regions = service.Regions;

        Assert.Equal("330106", Assert.Single(regions).Code);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public void Search_UsesLocalCatalogOnly()
    {
        SaveCache(_clock.Now.AddHours(-2), CreateRegion("330106", "浙江省", "杭州市", "西湖区"));
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(Payload));
        McaRegionCatalogService service = CreateService(handler);

        IReadOnlyList<AdministrativeRegion> results = service.Search("西湖");

        Assert.Equal("浙江省 杭州市 西湖区", Assert.Single(results).FullName);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task GetRegionsAsync_WhenCanceledBeforeStart_Throws()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(Payload));
        McaRegionCatalogService service = CreateService(handler);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.GetRegionsAsync(cts.Token));
        Assert.Equal(0, handler.CallCount);
    }

    /// <summary>构造一个目录服务，缓存与时钟落在测试临时目录。</summary>
    private McaRegionCatalogService CreateService(HttpMessageHandler handler)
    {
        var client = new HttpClient(handler);
        _clients.Add(client);

        var cache = new JsonFileCache<RegionCatalogCacheState>(
            _cachePath,
            CapsulesJsonContext.Default.RegionCatalogCacheState);

        return new McaRegionCatalogService(client, cache, clock: _clock.Read);
    }

    /// <summary>直接写入磁盘缓存，模拟上次启动留下的目录。</summary>
    private void SaveCache(DateTimeOffset fetchedAt, params AdministrativeRegion[] regions)
    {
        Directory.CreateDirectory(_directory);
        new JsonFileCache<RegionCatalogCacheState>(
            _cachePath,
            CapsulesJsonContext.Default.RegionCatalogCacheState).Save(new RegionCatalogCacheState
        {
            FetchedAt = fetchedAt,
            Regions = [.. regions],
        });
    }

    private RegionCatalogCacheState ReadCache()
        => Assert.IsType<RegionCatalogCacheState>(new JsonFileCache<RegionCatalogCacheState>(
            _cachePath,
            CapsulesJsonContext.Default.RegionCatalogCacheState).Load());

    /// <summary>构造一个区划条目。</summary>
    private static AdministrativeRegion CreateRegion(string code, string province, string city, string district)
        => Assert.IsType<AdministrativeRegion>(AdministrativeRegion.TryCreate(code, province, city, district));

    /// <summary>可挂起的响应处理器，用于构造并发请求场景。</summary>
    private sealed class GatedHandler(string body) : HttpMessageHandler
    {
        private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>已发生的请求次数。</summary>
        public int CallCount { get; private set; }

        /// <summary>放行挂起的请求。</summary>
        public void Release() => _gate.TrySetResult();

        /// <inheritdoc />
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            CallCount++;
            await _gate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return HttpResponses.Json(body);
        }
    }
}
