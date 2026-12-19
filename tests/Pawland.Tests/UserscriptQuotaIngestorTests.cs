using System.Net;
using Pawland.Core.AiQuota.Bridge;
using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;

namespace Pawland.Tests;

/// <summary>
/// 篡改猴脚本推送的分发器测试（ADR-0008）：五个来源的原始响应都交给既有静态解析器，
/// HTTP 状态码按脚本方案的语义翻译（401 / 403 引导回浏览器重新登录，429 提示限流），
/// 未知来源与 OpenCode Go 明确拒绝。样本与既有解析器单测同一组脱敏数据。
/// </summary>
public sealed class UserscriptQuotaIngestorTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 9, 30, 0, TimeSpan.FromHours(8));

    private const string GeminiBody =
        """
        )]}'
        [{"data":{"viewer":{"rpcs":{"getUsageInfo":{"subscriptionTier":"TIER1","pools":[
          {"poolId":"GXU_FIVE_HOURLY","gxu":{"percentageUsed":0.07,"windowRefreshesAt":"2026-12-04T07:36:00Z"}},
          {"poolId":"GXU_WEEKLY","gxu":{"percentageUsed":0.03,"windowRefreshesAt":"2026-12-08T05:36:00Z"}}
        ]}}}}}]
        """;

    private const string AntigravityBody =
        """[[[null,[[[["gemini-weekly","Weekly Limit Remaining","weekly",0.91405976,null,["1796722809"],"note"],["gemini-5h","Five Hour Limit Remaining","5h",0.91961884,null,["1796219292"],"note"]],"Gemini Models","Models within this group"],[[["3p-weekly","Weekly Limit Remaining","weekly",0.3484154,null,["1796315006"],"note"],["3p-5h","Five Hour Limit Remaining","5h",1]],"Claude and GPT models","Models within this group"]],"note"]]]""";

    private const string WorkBuddyBody =
        """
        {"data":{"SubscriptionPackageName":"体验版","CreditGroups":[
          {"Kind":"plan_base","Name":"套餐基础积分","CycleTotalCapacity":"1000","CycleRemainCapacity":"900"}]}}
        """;

    private const string DeepSeekSummaryBody =
        """{"code":0,"msg":"","data":{"biz_code":0,"biz_msg":"","biz_data":{"normal_wallets":[{"currency":"CNY","balance":"53.00100214","token_estimation":"0"}],"bonus_wallets":[{"currency":"CNY","balance":"0","token_estimation":"0"}],"total_costs":[{"currency":"CNY","amount":"77.1862889"}]}}}""";

    private const string DeepSeekAmountBody =
        """{"code":0,"msg":"","data":{"biz_code":0,"biz_msg":"","biz_data":{"start":1795622400,"end":1796227200,"bucket":86400,"series":[{"api_key":{"tracking_id":"redacted","name":"redacted","sensitive_id":"","valid":true,"key_type":"DSH"},"model":"deepseek-flash","buckets":[{"time":1795881600,"usage":{"RESPONSE_TOKEN":149626,"REQUEST":156,"PROMPT_CACHE_HIT_TOKEN":16581632,"PROMPT_CACHE_MISS_TOKEN":381921}}]}],"function_series":[]}}}""";

    private const string DeepSeekCostBody =
        """{"code":0,"msg":"","data":{"biz_code":0,"biz_msg":"","biz_data":{"start":1795622400,"end":1796227200,"bucket":86400,"models":["deepseek-flash"],"functions":[],"data":[{"currency":"CNY","series":[{"api_key":{"tracking_id":"redacted","name":"redacted","sensitive_id":"","valid":true,"key_type":"DSH"},"model":"deepseek-flash","buckets":[{"time":1795881600,"cost":"1.3120576400000000"}]}],"function_series":[]}]}}}""";

    /// <summary>Stitch 的真实脱敏分片：索引 8 为今日已用 65，索引 9 为每日上限 400。</summary>
    private const string StitchBody =
        """
        )]}'

        123
        [["wrb.fr","N5xENe","[null,null,null,null,null,null,null,null,65,400,null,10000000,null,null,null,null,1,1]",null,null,null,"generic"]]
        """;

    private readonly UserscriptQuotaIngestor _ingestor = new();

    [Fact]
    public void Dispatch_Gemini_ReusesGraphQlParser()
    {
        UserscriptQuotaIngestResult result = _ingestor.Dispatch(
            new QuotaBridgeIngestRequest
            {
                Provider = "GeminiWeb",
                Body = GeminiBody,
                AccountHint = "demo.user@gmail.com",
            },
            Now);

        Assert.True(result.Accepted);
        Assert.True(result.Succeeded, result.Message);
        Assert.Equal("GeminiWeb", result.Provider);

        AiQuotaSnapshot snapshot = Assert.IsType<AiQuotaSnapshot>(result.Snapshot);
        Assert.Equal(AiQuotaProviderKind.GeminiWeb, snapshot.Provider);
        Assert.Equal("AI Pro", snapshot.PlanName);
        Assert.Equal("de***@gmail.com", snapshot.AccountLabel);
        Assert.Equal(2, snapshot.Windows.Count);
        Assert.Equal(93.0, snapshot.Windows[0].RemainingPercent!.Value, 6);
        Assert.Equal(Now, snapshot.FetchedAt);
        Assert.Contains("已同步", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Dispatch_Gemini401_GuidesUserBackToBrowser()
    {
        UserscriptQuotaIngestResult result = _ingestor.Dispatch(
            new QuotaBridgeIngestRequest { Provider = "GeminiWeb", StatusCode = 401 },
            Now);

        Assert.True(result.Accepted);
        Assert.False(result.Succeeded);

        string message = Assert.IsType<AiQuotaSnapshot>(result.Snapshot).ErrorMessage!;
        Assert.Contains("gemini.google.com", message, StringComparison.Ordinal);
        Assert.Contains("重新登录", message, StringComparison.Ordinal);
        Assert.DoesNotContain("设置页", message, StringComparison.Ordinal);
        Assert.DoesNotContain("添加账号", message, StringComparison.Ordinal);
        Assert.DoesNotContain("CDP", message, StringComparison.Ordinal);
    }

    [Fact]
    public void Dispatch_GeminiLoginHtml_TreatedAsExpired()
    {
        UserscriptQuotaIngestResult result = _ingestor.Dispatch(
            new QuotaBridgeIngestRequest { Provider = "GeminiWeb", Body = "<!DOCTYPE html><html></html>" },
            Now);

        Assert.True(result.Accepted);
        Assert.False(result.Succeeded);
        Assert.Contains("重新登录", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Dispatch_Antigravity_ReusesQuotaSummaryParser()
    {
        UserscriptQuotaIngestResult result = _ingestor.Dispatch(
            new QuotaBridgeIngestRequest { Provider = "AntigravityWeb", Body = AntigravityBody },
            Now);

        Assert.True(result.Accepted);
        Assert.True(result.Succeeded, result.Message);

        AiQuotaSnapshot snapshot = Assert.IsType<AiQuotaSnapshot>(result.Snapshot);
        Assert.Equal(AiQuotaProviderKind.AntigravityWeb, snapshot.Provider);
        Assert.Equal(4, snapshot.Windows.Count);
        Assert.Equal("Gemini Models", snapshot.Windows[0].Group);
        Assert.Equal(AntigravityWebQuotaProvider.FiveHourLabel, snapshot.Windows[0].Label);
        Assert.Equal(91.961884, snapshot.Windows[0].RemainingPercent!.Value, 6);
        Assert.Equal(AntigravityWebQuotaProvider.WeeklyLabel, snapshot.Windows[1].Label);
        Assert.Equal(91.405976, snapshot.Windows[1].RemainingPercent!.Value, 6);
    }

    [Fact]
    public void Dispatch_WorkBuddy_ReusesResourceSummaryParser()
    {
        UserscriptQuotaIngestResult result = _ingestor.Dispatch(
            new QuotaBridgeIngestRequest { Provider = "WorkBuddy", Body = WorkBuddyBody },
            Now);

        Assert.True(result.Accepted);
        Assert.True(result.Succeeded, result.Message);

        AiQuotaSnapshot snapshot = Assert.IsType<AiQuotaSnapshot>(result.Snapshot);
        Assert.Equal(AiQuotaProviderKind.WorkBuddy, snapshot.Provider);
        QuotaWindow window = Assert.Single(snapshot.Windows);
        Assert.Equal(WorkBuddyQuotaProvider.RemainingCreditsLabel, window.Label);
        Assert.Equal(900.0, window.RemainingAmount!.Value, 6);
        Assert.Equal(1000.0, window.TotalAmount!.Value, 6);
    }

    [Fact]
    public void Dispatch_WorkBuddy_WithPackageBodies_IncludesExpiringSoonWindow()
    {
        long soonEpoch = Now.AddDays(4).ToUnixTimeMilliseconds();
        string freePackages =
            $$$"""
            {"code":0,"data":{"Accounts":[{"AccountId":"acc-1","Status":0,"CycleCapacityRemainPrecise":"36.5","DeductionEndTime":{{{soonEpoch}}} }]}}
            """;

        UserscriptQuotaIngestResult result = _ingestor.Dispatch(
            new QuotaBridgeIngestRequest
            {
                Provider = "WorkBuddy",
                Body = WorkBuddyBody,
                FreePackagesBody = freePackages,
                PaidPackagesBody = """{"code":0,"data":{"Accounts":[]}}""",
            },
            Now);

        Assert.True(result.Accepted);
        Assert.True(result.Succeeded, result.Message);

        AiQuotaSnapshot snapshot = Assert.IsType<AiQuotaSnapshot>(result.Snapshot);
        Assert.Equal(2, snapshot.Windows.Count);
        Assert.Equal(WorkBuddyQuotaProvider.ExpiringSoonLabel, snapshot.Windows[0].Label);
        Assert.Equal(36.5, snapshot.Windows[0].RemainingAmount!.Value, 6);
        Assert.Equal(Now.AddDays(4), snapshot.Windows[0].ResetsAt);
        Assert.Equal(WorkBuddyQuotaProvider.RemainingCreditsLabel, snapshot.Windows[1].Label);
        Assert.Equal(900.0, snapshot.Windows[1].RemainingAmount!.Value, 6);
    }

    [Fact]
    public void Dispatch_DeepSeek_RequiresAllThreeBodies()
    {
        UserscriptQuotaIngestResult result = _ingestor.Dispatch(
            new QuotaBridgeIngestRequest
            {
                Provider = "DeepSeekWeb",
                SummaryBody = DeepSeekSummaryBody,
                AmountBody = DeepSeekAmountBody,
                CostBody = DeepSeekCostBody,
            },
            Now);

        Assert.True(result.Accepted);
        Assert.True(result.Succeeded, result.Message);

        AiQuotaSnapshot snapshot = Assert.IsType<AiQuotaSnapshot>(result.Snapshot);
        Assert.Equal(AiQuotaProviderKind.DeepSeekWeb, snapshot.Provider);
        Assert.Contains(snapshot.Windows, item => item.Label == "充值余额");
        Assert.Contains(snapshot.Windows, item => item.Label == "近 7 天 REQUEST");
    }

    [Theory]
    [InlineData("WorkBuddy", 403)]
    [InlineData("AntigravityWeb", 401)]
    [InlineData("DeepSeekWeb", 403)]
    [InlineData("StitchWeb", 401)]
    public void Dispatch_SessionRejectedStatus_GuidesUserBackToBrowser(string provider, int statusCode)
    {
        UserscriptQuotaIngestResult result = _ingestor.Dispatch(
            new QuotaBridgeIngestRequest
            {
                Provider = provider,
                StatusCode = statusCode,
                Body = "{}",
                SummaryBody = "{}",
                AmountBody = "{}",
                CostBody = "{}",
            },
            Now);

        Assert.True(result.Accepted);
        Assert.False(result.Succeeded);

        string message = Assert.IsType<AiQuotaSnapshot>(result.Snapshot).ErrorMessage!;
        Assert.Contains("重新登录", message, StringComparison.Ordinal);
        Assert.DoesNotContain("设置页", message, StringComparison.Ordinal);
        Assert.DoesNotContain("添加账号", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("AntigravityWeb")]
    [InlineData("WorkBuddy")]
    [InlineData("DeepSeekWeb")]
    [InlineData("StitchWeb")]
    public void Dispatch_RateLimitedStatus_ReportsRetryLater(string provider)
    {
        UserscriptQuotaIngestResult result = _ingestor.Dispatch(
            new QuotaBridgeIngestRequest
            {
                Provider = provider,
                StatusCode = 429,
                Body = "{}",
                SummaryBody = "{}",
                AmountBody = "{}",
                CostBody = "{}",
            },
            Now);

        Assert.True(result.Accepted);
        Assert.False(result.Succeeded);
        Assert.Contains("429", result.Message, StringComparison.Ordinal);
        Assert.Contains("稍后重试", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Dispatch_OtherFailureStatus_ReportsStatusCode()
    {
        UserscriptQuotaIngestResult result = _ingestor.Dispatch(
            new QuotaBridgeIngestRequest { Provider = "WorkBuddy", StatusCode = 500, Body = "{}" },
            Now);

        Assert.True(result.Accepted);
        Assert.False(result.Succeeded);
        Assert.Contains("HTTP 500", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Dispatch_StitchWeb_ReusesBatchExecuteParser()
    {
        UserscriptQuotaIngestResult result = _ingestor.Dispatch(
            new QuotaBridgeIngestRequest
            {
                Provider = "StitchWeb",
                Body = StitchBody,
                AccountHint = "demo.user@gmail.com",
            },
            Now);

        Assert.True(result.Accepted);
        Assert.True(result.Succeeded, result.Message);
        Assert.Equal("StitchWeb", result.Provider);

        AiQuotaSnapshot snapshot = Assert.IsType<AiQuotaSnapshot>(result.Snapshot);
        Assert.Equal(AiQuotaProviderKind.StitchWeb, snapshot.Provider);
        Assert.Equal("Stitch", snapshot.DisplayName);

        QuotaWindow window = Assert.Single(snapshot.Windows);
        Assert.Equal("今日积分", window.Label);
        Assert.Equal(83.75, window.RemainingPercent!.Value, 6);
        Assert.Equal(65.0, window.UsedAmount!.Value, 6);
        Assert.Equal(400.0, window.TotalAmount!.Value, 6);
        Assert.Contains("已同步", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Dispatch_StitchWeb401_UsesProviderExpiredWording()
    {
        UserscriptQuotaIngestResult result = _ingestor.Dispatch(
            new QuotaBridgeIngestRequest { Provider = "StitchWeb", StatusCode = 401, Body = "{}" },
            Now);

        Assert.True(result.Accepted);
        Assert.False(result.Succeeded);

        string message = Assert.IsType<AiQuotaSnapshot>(result.Snapshot).ErrorMessage!;
        Assert.Contains("stitch.google.com", message, StringComparison.Ordinal);
        Assert.Contains("重新登录", message, StringComparison.Ordinal);
        Assert.Contains("Stitch", message, StringComparison.Ordinal);
        Assert.DoesNotContain("StitchWeb", message, StringComparison.Ordinal);
        Assert.DoesNotContain("CDP", message, StringComparison.Ordinal);
    }

    [Fact]
    public void Dispatch_StitchWebMissingBody_IsRejected()
    {
        UserscriptQuotaIngestResult result = _ingestor.Dispatch(
            new QuotaBridgeIngestRequest { Provider = "StitchWeb", Body = "   " },
            Now);

        Assert.False(result.Accepted);
        Assert.Null(result.Snapshot);
        Assert.Contains("body", result.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("OpenCodeGo")]
    [InlineData("opencodego")]
    public void Dispatch_OpenCodeGo_IsRejected(string provider)
    {
        UserscriptQuotaIngestResult result = _ingestor.Dispatch(
            new QuotaBridgeIngestRequest { Provider = provider, Body = "{}" },
            Now);

        Assert.False(result.Accepted);
        Assert.Null(result.Snapshot);
        Assert.Contains("API Key", result.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ClaudeWeb")]
    [InlineData("0")]
    [InlineData("")]
    [InlineData("   ")]
    public void Dispatch_UnknownProvider_IsRejected(string provider)
    {
        UserscriptQuotaIngestResult result = _ingestor.Dispatch(
            new QuotaBridgeIngestRequest { Provider = provider, Body = "{}" },
            Now);

        Assert.False(result.Accepted);
        Assert.Null(result.Snapshot);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
    }

    [Fact]
    public void Dispatch_UnknownProvider_EchoesTrimmedNameInResponse()
    {
        UserscriptQuotaIngestResult result = _ingestor.Dispatch(
            new QuotaBridgeIngestRequest { Provider = "  ClaudeWeb  ", Body = "{}" },
            Now);

        Assert.False(result.Accepted);
        Assert.Equal("ClaudeWeb", result.Provider);
        Assert.Contains("ClaudeWeb", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Dispatch_MissingBody_AtSuccessStatus_IsRejected()
    {
        UserscriptQuotaIngestResult gemini = _ingestor.Dispatch(
            new QuotaBridgeIngestRequest { Provider = "GeminiWeb" },
            Now);
        UserscriptQuotaIngestResult workBuddy = _ingestor.Dispatch(
            new QuotaBridgeIngestRequest { Provider = "WorkBuddy", Body = "  " },
            Now);
        UserscriptQuotaIngestResult deepSeek = _ingestor.Dispatch(
            new QuotaBridgeIngestRequest
            {
                Provider = "DeepSeekWeb",
                SummaryBody = DeepSeekSummaryBody,
                AmountBody = DeepSeekAmountBody,
            },
            Now);

        Assert.False(gemini.Accepted);
        Assert.Contains("body", gemini.Message, StringComparison.Ordinal);
        Assert.False(workBuddy.Accepted);
        Assert.False(deepSeek.Accepted);
        Assert.Contains("summaryBody", deepSeek.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(99)]
    [InlineData(600)]
    [InlineData(-1)]
    public void Dispatch_OutOfRangeStatusCode_IsRejected(int statusCode)
    {
        UserscriptQuotaIngestResult result = _ingestor.Dispatch(
            new QuotaBridgeIngestRequest { Provider = "GeminiWeb", StatusCode = statusCode, Body = GeminiBody },
            Now);

        Assert.False(result.Accepted);
        Assert.Contains("statusCode", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Dispatch_UsesScriptFetchedAtWhenProvided()
    {
        var fetchedAt = new DateTimeOffset(2026, 12, 4, 8, 0, 0, TimeSpan.FromHours(8));

        UserscriptQuotaIngestResult result = _ingestor.Dispatch(
            new QuotaBridgeIngestRequest
            {
                Provider = "AntigravityWeb",
                Body = AntigravityBody,
                FetchedAt = fetchedAt,
            },
            Now);

        Assert.Equal(fetchedAt, Assert.IsType<AiQuotaSnapshot>(result.Snapshot).FetchedAt);
    }

    [Fact]
    public void Dispatch_DefaultsStatusCodeTo200()
    {
        UserscriptQuotaIngestResult result = _ingestor.Dispatch(
            new QuotaBridgeIngestRequest { Provider = "WorkBuddy", Body = WorkBuddyBody },
            Now);

        Assert.True(result.Accepted);
        Assert.True(result.Succeeded, result.Message);
    }

    [Fact]
    public void Dispatch_UserFacingText_UsesDisplayNameNotEnumName()
    {
        UserscriptQuotaIngestResult antigravity = _ingestor.Dispatch(
            new QuotaBridgeIngestRequest { Provider = "AntigravityWeb", StatusCode = 401, Body = "{}" },
            Now);
        UserscriptQuotaIngestResult deepSeek = _ingestor.Dispatch(
            new QuotaBridgeIngestRequest
            {
                Provider = "DeepSeekWeb",
                StatusCode = 429,
                SummaryBody = "{}",
                AmountBody = "{}",
                CostBody = "{}",
            },
            Now);
        UserscriptQuotaIngestResult workBuddy = _ingestor.Dispatch(
            new QuotaBridgeIngestRequest { Provider = "WorkBuddy", Body = "not-json" },
            Now);

        // 失败快照的展示名必须是各来源的正式名称，胶囊列表不会出现 GeminiWeb / AntigravityWeb。
        Assert.Equal("Antigravity", Assert.IsType<AiQuotaSnapshot>(antigravity.Snapshot).DisplayName);
        Assert.Equal("DeepSeek", Assert.IsType<AiQuotaSnapshot>(deepSeek.Snapshot).DisplayName);
        Assert.Equal("WorkBuddy", Assert.IsType<AiQuotaSnapshot>(workBuddy.Snapshot).DisplayName);

        Assert.StartsWith("Antigravity 网页登录已失效", antigravity.Message, StringComparison.Ordinal);
        Assert.StartsWith("DeepSeek 额度接口返回 HTTP 429", deepSeek.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("AntigravityWeb", antigravity.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("DeepSeekWeb", deepSeek.Message, StringComparison.Ordinal);

        // 协议字段仍然回枚举名，脚本按它核对来源。
        Assert.Equal("AntigravityWeb", antigravity.Provider);
        Assert.Equal("DeepSeekWeb", deepSeek.Provider);
    }

    [Fact]
    public void Dispatch_NullRequest_IsRejected()
    {
        UserscriptQuotaIngestResult result = _ingestor.Dispatch(null, Now);

        Assert.False(result.Accepted);
        Assert.Null(result.Snapshot);
        Assert.Contains("请求正文", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Dispatch_UnparsableBody_ReturnsFailureSnapshotNotRejection()
    {
        UserscriptQuotaIngestResult result = _ingestor.Dispatch(
            new QuotaBridgeIngestRequest { Provider = "WorkBuddy", Body = "not-json" },
            Now);

        Assert.True(result.Accepted);
        Assert.False(result.Succeeded);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
    }

    [Fact]
    public void Dispatch_NormalizesAndPropagatesAccountIdAcrossOutcomes()
    {
        UserscriptQuotaIngestResult success = _ingestor.Dispatch(
            new QuotaBridgeIngestRequest
            {
                AccountId = "  acc_work  ",
                Provider = "GeminiWeb",
                Body = GeminiBody,
            },
            Now);

        Assert.True(success.Accepted);
        Assert.True(success.Succeeded);
        Assert.Equal("acc_work", success.AccountId);
        Assert.Equal("acc_work", Assert.IsType<AiQuotaSnapshot>(success.Snapshot).AccountId);

        UserscriptQuotaIngestResult httpFailure = _ingestor.Dispatch(
            new QuotaBridgeIngestRequest
            {
                AccountId = "acc_work",
                Provider = "AntigravityWeb",
                StatusCode = 401,
            },
            Now);

        Assert.True(httpFailure.Accepted);
        Assert.False(httpFailure.Succeeded);
        Assert.Equal("acc_work", httpFailure.AccountId);
        Assert.Equal("acc_work", Assert.IsType<AiQuotaSnapshot>(httpFailure.Snapshot).AccountId);

        UserscriptQuotaIngestResult fallback = _ingestor.Dispatch(
            new QuotaBridgeIngestRequest
            {
                AccountId = "   ",
                Provider = "WorkBuddy",
                Body = "not-json",
            },
            Now);

        Assert.True(fallback.Accepted);
        Assert.False(fallback.Succeeded);
        Assert.Equal(QuotaEntryKey.DefaultAccountId, fallback.AccountId);
        Assert.Equal(QuotaEntryKey.DefaultAccountId, Assert.IsType<AiQuotaSnapshot>(fallback.Snapshot).AccountId);

        UserscriptQuotaIngestResult rejected = _ingestor.Dispatch(
            new QuotaBridgeIngestRequest
            {
                AccountId = "acc_work",
                Provider = "ClaudeWeb",
                Body = "{}",
            },
            Now);

        Assert.False(rejected.Accepted);
        Assert.Equal("acc_work", rejected.AccountId);
    }
}
