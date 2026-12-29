using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;

namespace Pawland.Tests;

/// <summary>
/// Google Flow 网页额度源纯函数解析测试
/// </summary>
public sealed class GoogleFlowWebQuotaProviderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 10, 0, 0, TimeSpan.FromHours(8));

    private static string BuildBatchExecute(string innerJson)
        => ")]}'\n\n"
            + "128\n"
            + "[[\"wrb.fr\",\"nzlxg\",\"" + innerJson.Replace("\"", "\\\"", StringComparison.Ordinal) + "\",null,null,null,\"generic\"]]\n"
            + "42\n"
            + "[[\"di\",12],[\"af.httprm\",12,\"-1\",3]]\n";

    [Fact]
    public void ParseBatchExecuteResponse_StandardPayload_ReadsCreditsPlanAndResetTime()
    {
        long resetEpoch = Now.AddDays(3).AddHours(4).AddSeconds(15).ToUnixTimeSeconds();
        string body = BuildBatchExecute($"[10050,true,1,3,null,100,[{resetEpoch},500000000]]");

        AiQuotaSnapshot snapshot = GoogleFlowWebQuotaProvider.ParseBatchExecuteResponse(body, Now);

        Assert.True(snapshot.Succeeded, snapshot.ErrorMessage);
        Assert.Equal(AiQuotaProviderKind.GoogleFlowWeb, snapshot.Provider);
        Assert.Equal("Google Flow", snapshot.DisplayName);
        Assert.Equal("AI Ultra", snapshot.PlanName);
        Assert.Equal(Now, snapshot.FetchedAt);

        QuotaWindow window = Assert.Single(snapshot.Windows);
        Assert.Equal(GoogleFlowWebQuotaProvider.RemainingCreditsLabel, window.Label);
        Assert.Equal("剩余点数", window.Label);
        Assert.Equal(10050.0, window.RemainingAmount!.Value, 6);
        Assert.Null(window.RemainingPercent);
        Assert.Equal(GoogleFlowWebQuotaProvider.CreditsUnit, window.Unit);
        Assert.Equal("点", window.Unit);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(resetEpoch), window.ResetsAt);
        Assert.Equal(TimeSpan.FromDays(3) + TimeSpan.FromHours(4) + TimeSpan.FromSeconds(15), window.ResetCountdown);
        Assert.Equal(ResetTimePrecision.Second, window.ResetPrecision);
    }

    [Theory]
    [InlineData(3, "AI Ultra")]
    [InlineData(2, "AI Pro")]
    [InlineData(1, "AI Plus")]
    [InlineData(0, "")]
    [InlineData(99, "")]
    public void ParseBatchExecuteResponse_MapsTierEnumToPlanName(int tierEnum, string expectedPlan)
    {
        string body = BuildBatchExecute($"[2500,false,0,{tierEnum},null,0,null]");

        AiQuotaSnapshot snapshot = GoogleFlowWebQuotaProvider.ParseBatchExecuteResponse(body, Now);

        Assert.True(snapshot.Succeeded, snapshot.ErrorMessage);
        Assert.Equal(expectedPlan, snapshot.PlanName);
        QuotaWindow window = Assert.Single(snapshot.Windows);
        Assert.Equal(2500.0, window.RemainingAmount!.Value, 6);
        Assert.Null(window.ResetsAt);
        Assert.Null(window.ResetCountdown);
        Assert.Equal(ResetTimePrecision.Unknown, window.ResetPrecision);
    }

    [Fact]
    public void ParseBatchExecuteResponse_SupportsMultilineJsonAndMissingPrefix()
    {
        long resetEpoch = Now.AddHours(5).ToUnixTimeSeconds();
        string body = $$"""
            [
              [
                "wrb.fr",
                "nzlxg",
                "[0,false,0,2,null,0,[{{resetEpoch}}]]",
                null,
                null,
                null,
                "generic"
              ]
            ]
            """;

        AiQuotaSnapshot snapshot = GoogleFlowWebQuotaProvider.ParseBatchExecuteResponse(body, Now);

        Assert.True(snapshot.Succeeded, snapshot.ErrorMessage);
        Assert.Equal("AI Pro", snapshot.PlanName);
        QuotaWindow window = Assert.Single(snapshot.Windows);
        Assert.Equal(0.0, window.RemainingAmount!.Value, 6);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(resetEpoch), window.ResetsAt);
        Assert.Equal(TimeSpan.FromHours(5), window.ResetCountdown);
    }

    [Fact]
    public void ParseBatchExecuteResponse_IgnoresNonPositiveResetTimestamp()
    {
        string body = BuildBatchExecute("[880,true,1,1,null,0,[0,0]]");

        AiQuotaSnapshot snapshot = GoogleFlowWebQuotaProvider.ParseBatchExecuteResponse(body, Now);

        Assert.True(snapshot.Succeeded, snapshot.ErrorMessage);
        QuotaWindow window = Assert.Single(snapshot.Windows);
        Assert.Equal(880.0, window.RemainingAmount!.Value, 6);
        Assert.Null(window.ResetsAt);
        Assert.Equal(ResetTimePrecision.Unknown, window.ResetPrecision);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("<!DOCTYPE html><html><body>Sign in</body></html>")]
    [InlineData(")]}'\n\n20\n[[\"di\",\"https://accounts.google.com/ServiceLogin\"]]")]
    public void ParseBatchExecuteResponse_EmptyOrLoginHtml_ReturnsExpiredMessage(string? body)
    {
        AiQuotaSnapshot snapshot = GoogleFlowWebQuotaProvider.ParseBatchExecuteResponse(body, Now);

        Assert.False(snapshot.Succeeded);
        Assert.Empty(snapshot.Windows);
        Assert.Equal(
            "Google Flow 网页登录已失效，请在浏览器中重新登录 flow.google.com 后重新同步。",
            snapshot.ErrorMessage);
    }

    [Theory]
    [InlineData("[[\"wrb.fr\",\"nzlxg\",null,null,null,[3],\"generic\"]]")]
    [InlineData("[[\"wrb.fr\",\"nzlxg\",null,null,null,null,\"generic\"]]")]
    public void ParseBatchExecuteResponse_ErrorOrNullPayload_ReportsNotEnabled(string chunk)
    {
        AiQuotaSnapshot snapshot = GoogleFlowWebQuotaProvider.ParseBatchExecuteResponse(")]}'\n" + chunk, Now);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("flow.google.com", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.Contains("开通", snapshot.ErrorMessage!, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(")]}'\n\n[[\"wrb.fr\",\"nzlxg\",\"[-5,true,1,3]\",null,null,null,\"generic\"]]")]
    [InlineData(")]}'\n\n[[\"wrb.fr\",\"nzlxg\",\"{}\",null,null,null,\"generic\"]]")]
    [InlineData(")]}'\n\nnot json at all")]
    public void ParseBatchExecuteResponse_InvalidStructure_ReturnsStructureFailure(string body)
    {
        AiQuotaSnapshot snapshot = GoogleFlowWebQuotaProvider.ParseBatchExecuteResponse(body, Now);

        Assert.False(snapshot.Succeeded);
        Assert.Empty(snapshot.Windows);
        Assert.False(string.IsNullOrWhiteSpace(snapshot.ErrorMessage));
    }

    [Fact]
    public void ProviderMetadataAndConstants_MatchSpecification()
    {
        var provider = new GoogleFlowWebQuotaProvider();

        Assert.Equal(AiQuotaProviderKind.GoogleFlowWeb, provider.Kind);
        Assert.Equal("Google Flow", provider.DisplayName);
        Assert.Equal(AiQuotaProviderTransport.BridgePush, ((IAiQuotaProvider)provider).Transport);
        Assert.Equal("https://flow.google.com/", GoogleFlowWebQuotaProvider.UsagePageUrl);
        Assert.Equal("nzlxg", GoogleFlowWebQuotaProvider.RpcId);
        Assert.Equal("点", GoogleFlowWebQuotaProvider.CreditsUnit);
        Assert.Equal("剩余点数", GoogleFlowWebQuotaProvider.RemainingCreditsLabel);
    }
}
