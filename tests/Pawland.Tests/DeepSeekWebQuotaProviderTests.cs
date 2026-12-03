using System.Net;
using Pawland.Core.AiQuota;
using Pawland.Core.AiQuota.Cdp;
using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;
using Pawland.Core.Security;
using Pawland.Core.Settings;

namespace Pawland.Tests;

/// <summary>
/// DeepSeek Web 采集器：解析器使用 2026-12-02 与真实页面联调得到的脱敏响应样本，
/// 覆盖余额、时段用量、错误码与会话缓存路径（ADR-0007 变更记录）。
/// </summary>
public sealed class DeepSeekWebQuotaProviderTests
{
    private const string Token = "联联联-脱敏-token";

    private const string SummarySample =
        """
        {"code":0,"msg":"","data":{"biz_code":0,"biz_msg":"","biz_data":{"normal_wallets":[{"currency":"CNY","balance":"53.0010021400000000","token_estimation":"0"}],"bonus_wallets":[{"currency":"CNY","balance":"0","token_estimation":"0"}],"total_costs":[{"currency":"CNY","amount":"77.1862889000000000"}]}}}
        """;

    private const string AmountSample =
        """
        {"code":0,"msg":"","data":{"biz_code":0,"biz_msg":"","biz_data":{"start":1795622400,"end":1796227200,"bucket":86400,"models":["deepseek-flash"],"series":[{"api_key":{"tracking_id":"redacted","name":"redacted","sensitive_id":"","valid":true,"key_type":"DSH"},"model":"deepseek-flash","buckets":[{"time":1795622400,"usage":{"RESPONSE_TOKEN":0,"REQUEST":0,"PROMPT_CACHE_HIT_TOKEN":0,"PROMPT_CACHE_MISS_TOKEN":0}},{"time":1795881600,"usage":{"RESPONSE_TOKEN":149626,"REQUEST":156,"PROMPT_CACHE_HIT_TOKEN":16581632,"PROMPT_CACHE_MISS_TOKEN":381921}}]}],"functions":["server-tool-search"],"function_series":[{"api_key":{"tracking_id":"redacted","name":"redacted","sensitive_id":"","valid":true,"key_type":"DSH"},"model":"server-tool-search","buckets":[{"time":1795881600,"usage":{"FUNCTION_CALL":8}}],"unit":"call"}]}}}
        """;

    private const string CostSample =
        """
        {"code":0,"msg":"","data":{"biz_code":0,"biz_msg":"","biz_data":{"start":1795622400,"end":1796227200,"bucket":86400,"models":["deepseek-flash"],"functions":[],"data":[{"currency":"CNY","series":[{"api_key":{"tracking_id":"redacted","name":"redacted","sensitive_id":"","valid":true,"key_type":"DSH"},"model":"deepseek-flash","buckets":[{"time":1795881600,"cost":"1.3120576400000000"}]}],"function_series":[]}]}}}
        """;

    private const string MissingTokenSample = """{"code":40002,"msg":"Missing Token","data":null}""";

    private const string AuthorizationFailedSample =
        """{"code":40003,"msg":"Authorization Failed","data":null,"toast":{"content":"登录信息已失效，请重新登录"}}""";

    private const string AmountNoPeriodSample =
        """{"code":0,"msg":"","data":{"biz_code":0,"biz_msg":"","biz_data":{"series":[{"buckets":[{"usage":{"REQUEST":3}}]}],"function_series":[]}}}""";

    private const string CostNoPeriodSample =
        """{"code":0,"msg":"","data":{"biz_code":0,"biz_msg":"","biz_data":{"data":[{"currency":"CNY","series":[{"buckets":[{"cost":"1.5"}]}],"function_series":[]}]}}}""";

    private const string InvalidParamSample =
        """{"code":0,"msg":"","data":{"biz_code":1,"biz_msg":"INVALID_PARAM","biz_data":null}}""";

    private static readonly DateTimeOffset Now = new(2026, 12, 2, 8, 0, 0, TimeSpan.FromHours(8));

    [Fact]
    public void IsUsagePage_MatchesOnlyDeepSeekUsagePage()
    {
        Assert.True(DeepSeekWebQuotaProvider.IsUsagePage(new Uri("https://platform.deepseek.com/usage")));
        Assert.True(DeepSeekWebQuotaProvider.IsUsagePage(new Uri("https://platform.deepseek.com/usage/")));
        Assert.False(DeepSeekWebQuotaProvider.IsUsagePage(new Uri("https://platform.deepseek.com/")));
        Assert.False(DeepSeekWebQuotaProvider.IsUsagePage(new Uri("https://chat.deepseek.com/usage")));
        Assert.False(DeepSeekWebQuotaProvider.IsUsagePage(new Uri("https://platform.deepseek.com.evil.test/usage")));
    }

    [Fact]
    public void BuildRange_UsesLocalMidnightAndUtcOffset()
    {
        (long start, long end, int tz) = DeepSeekWebQuotaProvider.BuildRange(Now);

        Assert.Equal(new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.FromHours(8)).ToUnixTimeSeconds(), start);
        Assert.Equal(new DateTimeOffset(2026, 12, 3, 0, 0, 0, TimeSpan.FromHours(8)).ToUnixTimeSeconds(), end);
        Assert.Equal(28800, tz);
    }

    [Fact]
    public void ParseSnapshot_RealSamples_ProduceBalanceAndPeriodUsage()
    {
        AiQuotaSnapshot snapshot = DeepSeekWebQuotaProvider.ParseSnapshot(SummarySample, AmountSample, CostSample, Now);

        Assert.True(snapshot.Succeeded);
        Assert.Equal(AiQuotaProviderKind.DeepSeekWeb, snapshot.Provider);
        Assert.Equal("DeepSeek", snapshot.DisplayName);
        Assert.Equal(Now, snapshot.FetchedAt);
        Assert.Null(snapshot.TightestRemainingPercent());

        Assert.Equal(53.00100214, Amount(snapshot, "充值余额", "CNY"), 6);
        Assert.Equal(0.0, Amount(snapshot, "赠送余额", "CNY"), 6);
        Assert.Equal(77.1862889, Amount(snapshot, "累计消费金额", "CNY"), 6);
        Assert.Equal(156.0, Amount(snapshot, "近 7 天 REQUEST", "次"), 6);
        Assert.Equal(149626.0, Amount(snapshot, "近 7 天 RESPONSE_TOKEN", "Tokens"), 6);
        Assert.Equal(16581632.0, Amount(snapshot, "近 7 天 PROMPT_CACHE_HIT_TOKEN", "Tokens"), 6);
        Assert.Equal(1.31205764, Amount(snapshot, "近 7 天 消费金额", "CNY"), 6);

        QuotaWindow function = Assert.Single(snapshot.Windows, item => item.Label == "近 7 天 FUNCTION_CALL");
        Assert.Equal(8.0, function.RemainingAmount!.Value, 6);
        Assert.Equal("server-tool-search", function.Group);
        Assert.Equal("call", function.Unit);
    }

    [Fact]
    public void ParseSnapshot_WithoutPeriodFields_HasNoLeadingSpaceInLabels()
    {
        AiQuotaSnapshot snapshot = DeepSeekWebQuotaProvider.ParseSnapshot(
            SummarySample, AmountNoPeriodSample, CostNoPeriodSample, Now);

        Assert.True(snapshot.Succeeded);
        Assert.Equal(3.0, Amount(snapshot, "REQUEST", "次"), 6);
        Assert.Equal(1.5, Amount(snapshot, "消费金额", "CNY"), 6);
        Assert.DoesNotContain(snapshot.Windows, window => window.Label.StartsWith(' '));
    }

    [Theory]
    [InlineData(null, AmountSample, CostSample)]
    [InlineData(SummarySample, null, CostSample)]
    [InlineData(SummarySample, AmountSample, null)]
    [InlineData("", "", "")]
    [InlineData(MissingTokenSample, MissingTokenSample, MissingTokenSample)]
    [InlineData(InvalidParamSample, InvalidParamSample, InvalidParamSample)]
    [InlineData("{ broken", AmountSample, CostSample)]
    public void ParseSnapshot_InvalidResponses_FailWithoutFakeNumbers(
        string? summary,
        string? amount,
        string? cost)
    {
        AiQuotaSnapshot snapshot = DeepSeekWebQuotaProvider.ParseSnapshot(summary, amount, cost, Now);

        Assert.False(snapshot.Succeeded);
        Assert.Empty(snapshot.Windows);
        Assert.False(string.IsNullOrWhiteSpace(snapshot.ErrorMessage));
    }

    [Fact]
    public void ParseSnapshot_EmptyBizData_Fails()
    {
        const string empty =
            """{"code":0,"msg":"","data":{"biz_code":0,"biz_msg":"","biz_data":{"normal_wallets":[],"bonus_wallets":[],"total_costs":[]}}}""";
        const string noSeries =
            """{"code":0,"msg":"","data":{"biz_code":0,"biz_msg":"","biz_data":{"start":1795622400,"end":1796227200,"series":[],"function_series":[]}}}""";
        const string noCost =
            """{"code":0,"msg":"","data":{"biz_code":0,"biz_msg":"","biz_data":{"data":[]}}}""";

        AiQuotaSnapshot snapshot = DeepSeekWebQuotaProvider.ParseSnapshot(empty, noSeries, noCost, Now);

        Assert.False(snapshot.Succeeded);
        Assert.Empty(snapshot.Windows);
    }

    [Fact]
    public async Task FetchAsync_WithCachedToken_UsesHttpOnly()
    {
        var store = new InMemorySecretStore();
        store.WriteString(SecretSlots.DeepSeekWebSession, Token);
        var handler = CreateHandler();
        using var http = new HttpClient(handler);
        var client = new FakeCdpClient();
        var provider = new DeepSeekWebQuotaProvider(store, http);

        AiQuotaSnapshot snapshot = await provider.FetchAsync(Context(client), TestRuntime.Token);

        Assert.True(snapshot.Succeeded);
        Assert.Equal(3, handler.CallCount);
        Assert.All(handler.Requests, request => Assert.Equal("Bearer " + Token, request.Header("Authorization")));
        Assert.Equal(0, client.ConnectCount);
        Assert.Equal(0, client.AttachCount);
        Assert.Equal(Token, store.ReadString(SecretSlots.DeepSeekWebSession));
    }

    [Fact]
    public async Task FetchAsync_WithoutToken_ReadsSessionFromPageAndCachesIt()
    {
        var store = new InMemorySecretStore();
        var handler = CreateHandler();
        using var http = new HttpClient(handler);
        var client = new FakeCdpClient
        {
            EvaluateHandler = expression => expression == DeepSeekWebQuotaProvider.TokenScript
                ? ChromiumEvaluationResult.Success("\"fresh-token\"")
                : ChromiumEvaluationResult.Failure("unexpected script"),
        };
        client.Targets.Add(new ChromiumTargetInfo("tab-1", "page", DeepSeekWebQuotaProvider.UsagePageUrl, "DeepSeek 开放平台"));
        var provider = new DeepSeekWebQuotaProvider(store, http);

        AiQuotaSnapshot snapshot = await provider.FetchAsync(Context(client), TestRuntime.Token);

        Assert.True(snapshot.Succeeded);
        Assert.Equal("fresh-token", store.ReadString(SecretSlots.DeepSeekWebSession));
        Assert.Equal(1, client.AttachCount);
        Assert.Equal(1, client.DetachCount);
        Assert.All(handler.Requests, request => Assert.Equal("Bearer fresh-token", request.Header("Authorization")));
        Assert.Contains("start=1796140800&end=1796227200&tz=28800", handler.Requests[1].Uri.Query, StringComparison.Ordinal);
    }

    [Fact]
    public void ParseTokenValue_UnwrapsStorageEnvelope()
    {
        // 页面实际存的是带包装的 JSON，裸令牌藏在 value 里（2026-12-03 真机日志）。
        Assert.Equal(
            "7ImrLdzHQ6EkRbXRk8vYPhMJAqcQPGP24jKCc8UuCynYvHcIpZCfOkEFrMiV9b2z",
            DeepSeekWebQuotaProvider.ParseTokenValue(
                """{"value":"7ImrLdzHQ6EkRbXRk8vYPhMJAqcQPGP24jKCc8UuCynYvHcIpZCfOkEFrMiV9b2z","__version":"0"}"""));
    }

    [Fact]
    public void ParseTokenValue_KeepsPlainTokenAndRejectsGarbage()
    {
        Assert.Equal("plain-token", DeepSeekWebQuotaProvider.ParseTokenValue("  plain-token  "));
        Assert.Equal(string.Empty, DeepSeekWebQuotaProvider.ParseTokenValue(null));
        Assert.Equal(string.Empty, DeepSeekWebQuotaProvider.ParseTokenValue("   "));
        Assert.Equal(string.Empty, DeepSeekWebQuotaProvider.ParseTokenValue("""{"__version":"0"}"""));
        Assert.Equal(string.Empty, DeepSeekWebQuotaProvider.ParseTokenValue("{not-json"));
    }

    [Fact]
    public async Task FetchAsync_WhenPageTokenIsEnveloped_SendsBareToken()
    {
        var store = new InMemorySecretStore();
        var handler = CreateHandler();
        using var http = new HttpClient(handler);
        var client = new FakeCdpClient
        {
            EvaluateHandler = _ => ChromiumEvaluationResult.Success(
                "\"{\\\"value\\\":\\\"fresh-token\\\",\\\"__version\\\":\\\"0\\\"}\""),
        };
        client.Targets.Add(new ChromiumTargetInfo("tab-1", "page", DeepSeekWebQuotaProvider.UsagePageUrl, "DeepSeek 开放平台"));
        var provider = new DeepSeekWebQuotaProvider(store, http);

        AiQuotaSnapshot snapshot = await provider.FetchAsync(Context(client), TestRuntime.Token);

        Assert.True(snapshot.Succeeded);
        Assert.Equal("fresh-token", store.ReadString(SecretSlots.DeepSeekWebSession));
        Assert.All(handler.Requests, request => Assert.Equal("Bearer fresh-token", request.Header("Authorization")));
    }

    [Fact]
    public void IsSessionRejected_RecognizesAuthorizationFailed()
    {
        Assert.True(DeepSeekWebQuotaProvider.IsSessionRejected(AuthorizationFailedSample));
        Assert.True(DeepSeekWebQuotaProvider.IsSessionRejected(MissingTokenSample));
        Assert.False(DeepSeekWebQuotaProvider.IsSessionRejected("""{"code":0,"msg":""}"""));
    }

    [Fact]
    public async Task FetchAsync_WhenTokenRejectedWithAuthorizationFailed_KeepsTokenAndReportsReconnect()
    {
        var store = new InMemorySecretStore();
        store.WriteString(SecretSlots.DeepSeekWebSession, "expired-token");
        var handler = CreateHandler(AuthorizationFailedSample, AuthorizationFailedSample, AuthorizationFailedSample);
        using var http = new HttpClient(handler);
        var provider = new DeepSeekWebQuotaProvider(store, http);

        AiQuotaSnapshot snapshot = await provider.FetchAsync(Context(null), TestRuntime.Token);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("会话已失效", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.Equal("expired-token", store.ReadString(SecretSlots.DeepSeekWebSession));
    }

    [Fact]
    public async Task FetchAsync_WhenSessionRejected_KeepsTokenAndReportsReconnect()
    {
        var store = new InMemorySecretStore();
        store.WriteString(SecretSlots.DeepSeekWebSession, "expired-token");
        var handler = CreateHandler(MissingTokenSample, MissingTokenSample, MissingTokenSample);
        using var http = new HttpClient(handler);
        var client = new FakeCdpClient();
        var provider = new DeepSeekWebQuotaProvider(store, http);

        AiQuotaSnapshot snapshot = await provider.FetchAsync(Context(client), TestRuntime.Token);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("会话已失效", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.Contains("重新连接", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.DoesNotContain("刷新", snapshot.ErrorMessage!, StringComparison.Ordinal);

        // 凭据只在用户主动「断开会话」或重新连接时改动，刷新不能悄悄清掉。
        Assert.Equal("expired-token", store.ReadString(SecretSlots.DeepSeekWebSession));
    }

    [Fact]
    public async Task FetchAsync_WhenFreshTokenAlsoRejected_KeepsCachedToken()
    {
        var store = new InMemorySecretStore();
        store.WriteString(SecretSlots.DeepSeekWebSession, "expired-token");
        var handler = CreateHandler(MissingTokenSample, MissingTokenSample, MissingTokenSample);
        using var http = new HttpClient(handler);
        var client = new FakeCdpClient
        {
            EvaluateHandler = _ => ChromiumEvaluationResult.Success("\"fresh-token\""),
        };
        client.Targets.Add(new ChromiumTargetInfo("tab-1", "page", DeepSeekWebQuotaProvider.UsagePageUrl, "DeepSeek"));
        var provider = new DeepSeekWebQuotaProvider(store, http);

        AiQuotaSnapshot snapshot = await provider.FetchAsync(Context(client), TestRuntime.Token);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("会话已失效", snapshot.ErrorMessage!, StringComparison.Ordinal);

        // 新凭据也被拒时不覆盖旧值，缓存里仍是原来的凭据，留给用户决定怎么处理。
        Assert.Equal("expired-token", store.ReadString(SecretSlots.DeepSeekWebSession));
    }

    [Fact]
    public async Task FetchAsync_WhenBrowserUnavailable_ReportsMissingPage()
    {
        var store = new InMemorySecretStore();
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(SummarySample, HttpStatusCode.BadGateway));
        using var http = new HttpClient(handler);
        var provider = new DeepSeekWebQuotaProvider(store, http);

        AiQuotaSnapshot snapshot = await provider.FetchAsync(Context(null), TestRuntime.Token);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("没有读到 DeepSeek 页面会话", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task FetchAsync_WhenCachedTokenRejected_RenewsSessionFromBrowser()
    {
        var store = new InMemorySecretStore();
        store.WriteString(SecretSlots.DeepSeekWebSession, "expired-token");
        int calls = 0;
        var handler = new RecordingHttpMessageHandler(request =>
        {
            calls++;
            string body = calls <= 3 ? MissingTokenSample : SampleFor(request.Uri.AbsolutePath);
            return HttpResponses.Json(body);
        });
        using var http = new HttpClient(handler);
        var client = new FakeCdpClient
        {
            EvaluateHandler = _ => ChromiumEvaluationResult.Success("\"  renewed-token  \""),
        };
        client.Targets.Add(new ChromiumTargetInfo("tab-1", "page", DeepSeekWebQuotaProvider.UsagePageUrl, "DeepSeek"));
        var provider = new DeepSeekWebQuotaProvider(store, http);

        AiQuotaSnapshot snapshot = await provider.FetchAsync(Context(client), TestRuntime.Token);

        Assert.True(snapshot.Succeeded);
        Assert.Equal(6, calls);
        Assert.Equal("renewed-token", store.ReadString(SecretSlots.DeepSeekWebSession));
        Assert.Equal("Bearer renewed-token", handler.Requests[3].Header("Authorization"));
    }

    [Fact]
    public async Task FetchAsync_WhenFreshTokenHitsTransientFailure_KeepsCachedToken()
    {
        var store = new InMemorySecretStore();
        store.WriteString(SecretSlots.DeepSeekWebSession, Token);
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json("{}", HttpStatusCode.BadGateway));
        using var http = new HttpClient(handler);
        var client = new FakeCdpClient
        {
            EvaluateHandler = _ => ChromiumEvaluationResult.Success("\"fresh-token\""),
        };
        client.Targets.Add(new ChromiumTargetInfo("tab-1", "page", DeepSeekWebQuotaProvider.UsagePageUrl, "DeepSeek"));
        var provider = new DeepSeekWebQuotaProvider(store, http);

        AiQuotaSnapshot snapshot = await provider.FetchAsync(Context(client), TestRuntime.Token);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("暂时不可用", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.DoesNotContain("会话已失效", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.Equal(Token, store.ReadString(SecretSlots.DeepSeekWebSession));
    }

    [Fact]
    public async Task FetchAsync_WhenHttp401_RejectsSession()
    {
        var store = new InMemorySecretStore();
        store.WriteString(SecretSlots.DeepSeekWebSession, Token);
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(MissingTokenSample, HttpStatusCode.Unauthorized));
        using var http = new HttpClient(handler);
        var provider = new DeepSeekWebQuotaProvider(store, http);

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(new AiQuotaSettings { DeepSeekWebEnabled = true }, null, string.Empty, () => Now),
            TestRuntime.Token);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("会话已失效", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.Equal(Token, store.ReadString(SecretSlots.DeepSeekWebSession));
    }

    [Fact]
    public async Task FetchAsync_WhenHttpClientTimesOut_ReportsTimeout()
    {
        var store = new InMemorySecretStore();
        store.WriteString(SecretSlots.DeepSeekWebSession, Token);
        var handler = new RecordingHttpMessageHandler(_ => throw new TaskCanceledException("client timeout"));
        using var http = new HttpClient(handler);
        var provider = new DeepSeekWebQuotaProvider(store, http);

        AiQuotaSnapshot snapshot = await provider.FetchAsync(Context(null), TestRuntime.Token);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("超时", snapshot.ErrorMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public void Disconnect_ClearsCachedSession()
    {
        var store = new InMemorySecretStore();
        store.WriteString(SecretSlots.DeepSeekWebSession, Token);
        using var http = new HttpClient();
        var provider = new DeepSeekWebQuotaProvider(store, http);

        provider.Disconnect();

        Assert.Null(store.ReadString(SecretSlots.DeepSeekWebSession));
    }

    /// <summary>按接口路径取联调样本。</summary>
    /// <param name="path">接口路径。</param>
    private static string SampleFor(string path) => path switch
    {
        DeepSeekWebQuotaProvider.SummaryApiPath => SummarySample,
        DeepSeekWebQuotaProvider.AmountApiPath => AmountSample,
        DeepSeekWebQuotaProvider.CostApiPath => CostSample,
        _ => "{}",
    };

    /// <summary>按接口路径返回联调样本，确保三个请求各自拿到对应响应。</summary>
    /// <param name="summary">账户汇总响应。</param>
    /// <param name="amount">请求与 Token 统计响应。</param>
    /// <param name="cost">消费统计响应。</param>
    private static RecordingHttpMessageHandler CreateHandler(
        string? summary = SummarySample,
        string? amount = AmountSample,
        string? cost = CostSample)
        => new(request => HttpResponses.Json(request.Uri.AbsolutePath switch
        {
            DeepSeekWebQuotaProvider.SummaryApiPath => summary ?? MissingTokenSample,
            DeepSeekWebQuotaProvider.AmountApiPath => amount ?? MissingTokenSample,
            DeepSeekWebQuotaProvider.CostApiPath => cost ?? MissingTokenSample,
            _ => "{}",
        }));

    private static AiQuotaFetchContext Context(IChromiumCdpClient? client)
        => new(new AiQuotaSettings { DeepSeekWebEnabled = true }, client, string.Empty, () => Now);

    private static double Amount(AiQuotaSnapshot snapshot, string label, string unit)
        => Assert.Single(snapshot.Windows, item => item.Label == label && item.Unit == unit)
            .RemainingAmount!.Value;
}
