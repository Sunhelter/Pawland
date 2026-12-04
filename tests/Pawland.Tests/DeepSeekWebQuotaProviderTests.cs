using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;

namespace Pawland.Tests;

/// <summary>
/// DeepSeek Web 额度源的测试（ADR-0008）：解析器使用 2026-12-02 与真实页面联调得到的脱敏响应样本，
/// 覆盖余额、时段用量与错误码。
/// </summary>
public sealed class DeepSeekWebQuotaProviderTests
{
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

    private const string AmountNoPeriodSample =
        """{"code":0,"msg":"","data":{"biz_code":0,"biz_msg":"","biz_data":{"series":[{"buckets":[{"usage":{"REQUEST":3}}]}],"function_series":[]}}}""";

    private const string CostNoPeriodSample =
        """{"code":0,"msg":"","data":{"biz_code":0,"biz_msg":"","biz_data":{"data":[{"currency":"CNY","series":[{"buckets":[{"cost":"1.5"}]}],"function_series":[]}]}}}""";

    private const string InvalidParamSample =
        """{"code":0,"msg":"","data":{"biz_code":1,"biz_msg":"INVALID_PARAM","biz_data":null}}""";

    private static readonly DateTimeOffset Now = new(2026, 12, 2, 8, 0, 0, TimeSpan.FromHours(8));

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

    /// <summary>按标签与单位取唯一窗口的余额数值，断言存在且唯一。</summary>
    private static double Amount(AiQuotaSnapshot snapshot, string label, string unit)
        => Assert.Single(snapshot.Windows, item => item.Label == label && item.Unit == unit)
            .RemainingAmount!.Value;
}
