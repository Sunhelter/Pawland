using System.Net;
using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;

namespace Pawland.Tests;

/// <summary>
/// Google Stitch 额度解析测试（ADR-0008）：真实脱敏的 Wiz <c>batchexecute</c> 分片样本、
/// 未开通 / 登录失效 / 限流 / 改版等边界，全部走纯函数，不触碰网络。
/// </summary>
public sealed class StitchWebQuotaProviderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 20, 10, 0, TimeSpan.FromHours(8));

    /// <summary>真实样本的内层数组：索引 8 为今日已用，索引 9 为每日上限。</summary>
    private static string InnerPayload(double used, double total)
        => $"[null,null,null,null,null,null,null,null,{used},{total},null,10000000,null,null,null,null,1,1]";

    /// <summary>按 Wiz 的真实分片形状拼一段响应：防劫持前缀 + 长度行 + JSON 分片 + 尾部杂项分片。</summary>
    private static string BatchExecute(string payload)
        => ")]}'\n\n"
            + "123\n"
            + "[[\"wrb.fr\",\"N5xENe\",\"" + payload + "\",null,null,null,\"generic\"]]\n"
            + "58\n"
            + "[[\"di\",62],[\"af.httprm\",62,\"-123\",11]]\n";

    [Fact]
    public void Parse_RealSample_ProducesSingleDailyCreditsWindow()
    {
        AiQuotaSnapshot snapshot = StitchWebQuotaProvider.ParseBatchExecuteResponse(
            BatchExecute(InnerPayload(65, 400)),
            HttpStatusCode.OK,
            Now);

        Assert.True(snapshot.Succeeded, snapshot.ErrorMessage);
        Assert.Equal(AiQuotaProviderKind.StitchWeb, snapshot.Provider);
        Assert.Equal("Stitch", snapshot.DisplayName);
        Assert.Equal(Now, snapshot.FetchedAt);

        QuotaWindow window = Assert.Single(snapshot.Windows);
        Assert.Equal(StitchWebQuotaProvider.DailyCreditsLabel, window.Label);
        Assert.Equal("今日积分", window.Label);
        Assert.Equal(83.75, window.RemainingPercent!.Value, 6);
        Assert.Equal(65.0, window.UsedAmount!.Value, 6);
        Assert.Equal(400.0, window.TotalAmount!.Value, 6);
        Assert.Equal(335.0, window.RemainingAmount!.Value, 6);
        Assert.Equal("积分", window.Unit);
        Assert.Null(window.Group);
        Assert.Null(window.ResetsAt);
    }

    [Theory]
    [InlineData(59, 400, 85.25)]
    [InlineData(0, 400, 100.0)]
    [InlineData(400, 400, 0.0)]
    public void Parse_RemainingPercentFollowsUsedOverLimit(double used, double total, double expected)
    {
        AiQuotaSnapshot snapshot = StitchWebQuotaProvider.ParseBatchExecuteResponse(
            BatchExecute(InnerPayload(used, total)),
            HttpStatusCode.OK,
            Now);

        Assert.True(snapshot.Succeeded, snapshot.ErrorMessage);
        Assert.Equal(expected, Assert.Single(snapshot.Windows).RemainingPercent!.Value, 6);
    }

    [Theory]
    [InlineData("[]", 400.0)]
    [InlineData("[[]]", 400.0)]
    [InlineData("", 400.0)]
    [InlineData("[null,null,null,null,null,null,null,null,null,400,null,10000000,null,null,null,null,1,1]", 400.0)]
    [InlineData("[null,null,null,null,null,null,null,null,null,500,null,10000000,null,null,null,null,1,1]", 500.0)]
    [InlineData("[null,null,null,null,null,null,null,null,null,null,null,10000000,null,null,null,null,1,1]", 400.0)]
    public void Parse_ZeroUsageWithoutData_FallsBackToZeroUsed(string payload, double expectedTotal)
    {
        AiQuotaSnapshot snapshot = StitchWebQuotaProvider.ParseBatchExecuteResponse(
            BatchExecute(payload),
            HttpStatusCode.OK,
            Now);

        Assert.True(snapshot.Succeeded, snapshot.ErrorMessage);

        QuotaWindow window = Assert.Single(snapshot.Windows);
        Assert.Equal(0.0, window.UsedAmount!.Value, 6);
        Assert.Equal(expectedTotal, window.TotalAmount!.Value, 6);
        Assert.Equal(expectedTotal, window.RemainingAmount!.Value, 6);
        Assert.Equal(100.0, window.RemainingPercent!.Value, 6);
    }

    [Fact]
    public void Parse_UsedAboveLimit_ClampsPercentAndRemainingAmount()
    {
        AiQuotaSnapshot snapshot = StitchWebQuotaProvider.ParseBatchExecuteResponse(
            BatchExecute(InnerPayload(420, 400)),
            HttpStatusCode.OK,
            Now);

        Assert.True(snapshot.Succeeded, snapshot.ErrorMessage);

        QuotaWindow window = Assert.Single(snapshot.Windows);
        Assert.Equal(0.0, window.RemainingPercent!.Value, 6);
        Assert.Equal(0.0, window.RemainingAmount!.Value, 6);
        Assert.Equal(420.0, window.UsedAmount!.Value, 6);
        Assert.Equal(400.0, window.TotalAmount!.Value, 6);
    }

    [Fact]
    public void Parse_PayloadWrappedInExtraArray_StillReadsIndexes()
    {
        string payload = "[" + InnerPayload(65, 400) + "]";

        AiQuotaSnapshot snapshot = StitchWebQuotaProvider.ParseBatchExecuteResponse(
            BatchExecute(payload),
            HttpStatusCode.OK,
            Now);

        Assert.True(snapshot.Succeeded, snapshot.ErrorMessage);
        Assert.Equal(65.0, Assert.Single(snapshot.Windows).UsedAmount!.Value, 6);
    }

    [Fact]
    public void Parse_SingleLineBodyWithoutNewlines_IsAccepted()
    {
        // 部分环境会将前缀、长度与分片压缩在同一行；按行未命中时回退至整段扫描。
        string body = ")]}'123[[\"wrb.fr\",\"N5xENe\",\"" + InnerPayload(12, 400) + "\",null,null,null,\"generic\"]]";

        AiQuotaSnapshot snapshot = StitchWebQuotaProvider.ParseBatchExecuteResponse(body, HttpStatusCode.OK, Now);

        Assert.True(snapshot.Succeeded, snapshot.ErrorMessage);
        Assert.Equal(12.0, Assert.Single(snapshot.Windows).UsedAmount!.Value, 6);
    }

    [Fact]
    public void Parse_MultipleChunks_FindsTheRpcEntryInTheRightOne()
    {
        string body = ")]}'\n\n"
            + "31\n"
            + "[[\"di\",31],[\"af.httprm\",31,\"-1\",9]]\n"
            + "123\n"
            + "[[\"wrb.fr\",\"N5xENe\",\"" + InnerPayload(59, 400) + "\",null,null,null,\"generic\"]]\n";

        AiQuotaSnapshot snapshot = StitchWebQuotaProvider.ParseBatchExecuteResponse(body, HttpStatusCode.OK, Now);

        Assert.True(snapshot.Succeeded, snapshot.ErrorMessage);
        Assert.Equal(59.0, Assert.Single(snapshot.Windows).UsedAmount!.Value, 6);
    }

    [Fact]
    public void Parse_LargeLeadingChunkBeforeTarget_IsStillFound()
    {
        // 前置分片塞满嵌套数组：跳过整段已解析的数组，才不会耗尽尝试次数而漏掉后面的目标分片。
        string noise = "[" + string.Join(',', Enumerable.Range(0, 300).Select(index => "[" + index + "]")) + "]";
        string body = ")]}'\n\n"
            + noise
            + "[[\"wrb.fr\",\"N5xENe\",\"" + InnerPayload(65, 400) + "\",null,null,null,\"generic\"]]";

        AiQuotaSnapshot snapshot = StitchWebQuotaProvider.ParseBatchExecuteResponse(body, HttpStatusCode.OK, Now);

        Assert.True(snapshot.Succeeded, snapshot.ErrorMessage);
        Assert.Equal(65.0, Assert.Single(snapshot.Windows).UsedAmount!.Value, 6);
    }

    [Fact]
    public void Parse_PayloadMentioningAccountHost_StillReadsCredits()
    {
        // 正常分片里偶尔也会出现 accounts.google.com：解析到额度时不能因为这个词就判成登录页。
        string body = ")]}'\n\n123\n"
            + "[[\"di\",\"accounts.google.com\"],[\"wrb.fr\",\"N5xENe\",\""
            + InnerPayload(65, 400)
            + "\",null,null,null,\"generic\"]]";

        AiQuotaSnapshot snapshot = StitchWebQuotaProvider.ParseBatchExecuteResponse(body, HttpStatusCode.OK, Now);

        Assert.True(snapshot.Succeeded, snapshot.ErrorMessage);
        Assert.Equal(65.0, Assert.Single(snapshot.Windows).UsedAmount!.Value, 6);
    }

    [Fact]
    public void Parse_UnparsableBodyMentioningAccountHost_ReportsLoginExpired()
    {
        // 解析不到额度、正文又提到 Google 账号域名：按登录页处理，引导回浏览器重新登录。
        string body = ")]}'\n\n31\n[[\"di\",1],[\"note\",\"accounts.google.com\"]]\n";

        AiQuotaSnapshot snapshot = StitchWebQuotaProvider.ParseBatchExecuteResponse(body, HttpStatusCode.OK, Now);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("重新登录", snapshot.ErrorMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_BodyWithoutAntiHijackPrefix_IsAccepted()
    {
        string body = "[[\"wrb.fr\",\"N5xENe\",\"" + InnerPayload(1, 400) + "\",null,null,null,\"generic\"]]";

        AiQuotaSnapshot snapshot = StitchWebQuotaProvider.ParseBatchExecuteResponse(body, HttpStatusCode.OK, Now);

        Assert.True(snapshot.Succeeded, snapshot.ErrorMessage);
        Assert.Equal(1.0, Assert.Single(snapshot.Windows).UsedAmount!.Value, 6);
    }

    [Fact]
    public void Parse_NullPayload_ReportsServiceNotEnabled()
    {
        string body = ")]}'\n\n20\n[[\"wrb.fr\",\"N5xENe\",null,null,null,null,\"generic\"]]\n";

        AiQuotaSnapshot snapshot = StitchWebQuotaProvider.ParseBatchExecuteResponse(body, HttpStatusCode.OK, Now);

        Assert.False(snapshot.Succeeded);
        Assert.Empty(snapshot.Windows);
        Assert.Contains("stitch.google.com", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.Contains("开通", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.DoesNotContain("CDP", snapshot.ErrorMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_ErrorCodeEntry_ReportsServiceNotEnabled()
    {
        // 未开通 / 无权限时 Wiz 把错误码放在第 6 个元素：["wrb.fr","N5xENe",null,null,null,[3],"generic"]。
        string body = ")]}'\n\n25\n[[\"wrb.fr\",\"N5xENe\",null,null,null,[3],\"generic\"]]\n";

        AiQuotaSnapshot snapshot = StitchWebQuotaProvider.ParseBatchExecuteResponse(body, HttpStatusCode.OK, Now);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("开通", snapshot.ErrorMessage!, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    public void Parse_AuthFailure_GuidesUserBackToBrowser(int statusCode)
    {
        AiQuotaSnapshot snapshot = StitchWebQuotaProvider.ParseBatchExecuteResponse(
            "{}",
            (HttpStatusCode)statusCode,
            Now);

        Assert.False(snapshot.Succeeded);
        Assert.Empty(snapshot.Windows);
        Assert.Equal(
            "Stitch 网页登录已失效，请在浏览器中重新登录 stitch.google.com 后重新同步。",
            snapshot.ErrorMessage);
        Assert.DoesNotContain("设置页", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.DoesNotContain("添加账号", snapshot.ErrorMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_RateLimited_AsksToRetryLater()
    {
        AiQuotaSnapshot snapshot = StitchWebQuotaProvider.ParseBatchExecuteResponse(
            BatchExecute(InnerPayload(65, 400)),
            HttpStatusCode.TooManyRequests,
            Now);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("429", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.Contains("稍后重试", snapshot.ErrorMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_OtherFailureStatus_ReportsStatusCode()
    {
        AiQuotaSnapshot snapshot = StitchWebQuotaProvider.ParseBatchExecuteResponse(
            "oops",
            HttpStatusCode.InternalServerError,
            Now);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("HTTP 500", snapshot.ErrorMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_LoginPageHtml_IsTreatedAsExpiredSession()
    {
        const string html = "<!DOCTYPE html><html><head><title>登录</title></head><body>"
            + "<form action=\"https://accounts.google.com/ServiceLogin\"></form></body></html>";

        AiQuotaSnapshot snapshot = StitchWebQuotaProvider.ParseBatchExecuteResponse(html, HttpStatusCode.OK, Now);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("重新登录", snapshot.ErrorMessage!, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(")]}'\n\nnot json at all\n")]
    [InlineData(")]}'\n\n123\n[[\"wrb.fr\",\"N5xENe\",\"[null,null,null,")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Parse_MalformedOrTruncatedBody_ReturnsStructureFailure(string? body)
    {
        AiQuotaSnapshot snapshot = StitchWebQuotaProvider.ParseBatchExecuteResponse(body, HttpStatusCode.OK, Now);

        Assert.False(snapshot.Succeeded);
        Assert.Empty(snapshot.Windows);
        Assert.False(string.IsNullOrWhiteSpace(snapshot.ErrorMessage));
    }

    [Fact]
    public void Parse_InnerArrayWithoutIndexes_ReturnsStructureFailure()
    {
        AiQuotaSnapshot snapshot = StitchWebQuotaProvider.ParseBatchExecuteResponse(
            BatchExecute("[null,null,null]"),
            HttpStatusCode.OK,
            Now);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("结构", snapshot.ErrorMessage!, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[-1,400]")]
    [InlineData("[0,0]")]
    [InlineData("[\"a\",\"b\"]")]
    public void Parse_InvalidNumbers_ReturnsStructureFailure(string usedAndTotal)
    {
        // 补齐到索引 9，只让第 8 / 9 位是非法值。
        string payload = "[null,null,null,null,null,null,null,null," + usedAndTotal[1..];

        AiQuotaSnapshot snapshot = StitchWebQuotaProvider.ParseBatchExecuteResponse(
            BatchExecute(payload),
            HttpStatusCode.OK,
            Now);

        Assert.False(snapshot.Succeeded);
        Assert.False(string.IsNullOrWhiteSpace(snapshot.ErrorMessage));
    }

    [Fact]
    public void Provider_IsBridgePushWithoutFetching()
    {
        var provider = new StitchWebQuotaProvider();

        Assert.Equal(AiQuotaProviderKind.StitchWeb, provider.Kind);
        Assert.Equal("Stitch", provider.DisplayName);

        // 网页源不实现主动拉取：默认通道就是桥接推送，应用不会替它发请求。
        Assert.Equal(AiQuotaProviderTransport.BridgePush, ((IAiQuotaProvider)provider).Transport);
    }

    [Fact]
    public void ProtocolConstants_MatchTheDocumentedEndpoints()
    {
        Assert.Equal("https://stitch.google.com/settings", StitchWebQuotaProvider.SettingsPageUrl);
        Assert.Equal(
            "https://stitch.google.com/_/Nemo/data/batchexecute?rpcids=N5xENe&source-path=%2Fsettings&rt=c",
            StitchWebQuotaProvider.BatchExecuteUrl);
        Assert.Contains("rpcids=" + StitchWebQuotaProvider.RpcId, StitchWebQuotaProvider.BatchExecuteUrl, StringComparison.Ordinal);
        Assert.Equal("今日积分", StitchWebQuotaProvider.DailyCreditsLabel);
    }
}
