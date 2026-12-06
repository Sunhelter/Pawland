using System.Net;
using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;
using Pawland.Core.Security;
using Pawland.Core.Settings;

namespace Pawland.Tests;

/// <summary>
/// OpenCode Go 额度源的测试：官方 usage 接口的解析、已用百分比换算、认证与错误映射（ADR-0007）。
/// 响应样本取自 2026-12-02 的真实接口返回，测试不访问网络。
/// </summary>
public sealed class OpenCodeGoQuotaProviderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 12, 30, 0, TimeSpan.FromHours(8));

    /// <summary>真实接口返回（测试 Key，2026-12-02）。</summary>
    private const string LiveUsageJson =
        """
        {"usage":{
          "rolling":{"status":"ok","percent":0,"resetsAt":"2026-12-02T09:26:35.339Z"},
          "weekly":{"status":"ok","percent":1,"resetsAt":"2026-12-07T00:00:00.000Z"},
          "monthly":{"status":"ok","percent":0,"resetsAt":"2027-01-01T05:26:05.000Z"}}}
        """;

    [Fact]
    public void ParseUsage_ConvertsUsedPercentToRemaining()
    {
        AiQuotaSnapshot snapshot = OpenCodeGoQuotaProvider.ParseUsage(LiveUsageJson, Now);

        Assert.True(snapshot.Succeeded);
        Assert.Null(snapshot.ErrorMessage);
        Assert.Equal(AiQuotaProviderKind.OpenCodeGo, snapshot.Provider);
        Assert.Equal(3, snapshot.Windows.Count);

        Assert.Equal("滚动 5 小时", snapshot.Windows[0].Label);
        Assert.Equal(100.0, snapshot.Windows[0].RemainingPercent!.Value, 6);
        Assert.Equal(ResetTimePrecision.Second, snapshot.Windows[0].ResetPrecision);
        Assert.Equal(
            TimeSpan.FromHours(4) + TimeSpan.FromMinutes(56) + TimeSpan.FromSeconds(35),
            snapshot.Windows[0].ResetCountdown);
        Assert.Equal(new DateTimeOffset(2026, 12, 2, 9, 26, 35, 339, TimeSpan.Zero), snapshot.Windows[0].ResetsAt);

        Assert.Equal("每周", snapshot.Windows[1].Label);
        Assert.Equal(99.0, snapshot.Windows[1].RemainingPercent!.Value, 6);
        Assert.Equal(new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero), snapshot.Windows[1].ResetsAt);

        Assert.Equal("每月", snapshot.Windows[2].Label);
        Assert.Equal(100.0, snapshot.Windows[2].RemainingPercent!.Value, 6);
    }

    [Fact]
    public void ParseUsage_WhenRateLimitedWithoutPercent_TreatsAsExhausted()
    {
        AiQuotaSnapshot snapshot = OpenCodeGoQuotaProvider.ParseUsage(
            """{"usage":{"weekly":{"status":"rate-limited","resetsAt":"2026-12-07T00:00:00.000Z"}}}""",
            Now);

        Assert.True(snapshot.Succeeded);
        QuotaWindow window = Assert.Single(snapshot.Windows);
        Assert.Equal("每周", window.Label);
        Assert.Equal(0.0, window.RemainingPercent!.Value, 6);
        Assert.NotNull(window.ResetsAt);
    }

    [Fact]
    public void ParseUsage_AcceptsNumericStringsAndClampsOutOfRange()
    {
        AiQuotaSnapshot snapshot = OpenCodeGoQuotaProvider.ParseUsage(
            """
            {"usage":{
              "rolling":{"percent":"150"},
              "weekly":{"percent":"-5"},
              "monthly":{"percent":"abc"}}}
            """,
            Now);

        Assert.True(snapshot.Succeeded);
        Assert.Equal(2, snapshot.Windows.Count);
        Assert.Equal(0.0, snapshot.Windows[0].RemainingPercent!.Value, 6);
        Assert.Equal(100.0, snapshot.Windows[1].RemainingPercent!.Value, 6);
    }

    [Fact]
    public void ParseUsage_WithoutUsageWrapper_ReadsMetersFromRoot()
    {
        AiQuotaSnapshot snapshot = OpenCodeGoQuotaProvider.ParseUsage(
            """{"monthly":{"percent":40,"resetsAt":"2027-01-01T00:00:00.000Z"}}""",
            Now);

        Assert.True(snapshot.Succeeded);
        QuotaWindow window = Assert.Single(snapshot.Windows);
        Assert.Equal("每月", window.Label);
        Assert.Equal(60.0, window.RemainingPercent!.Value, 6);
        Assert.Equal(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero), window.ResetsAt);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ broken")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"usage\":{}}")]
    [InlineData("{\"usage\":{\"weekly\":{\"status\":\"ok\"}}}")]
    public void ParseUsage_WithoutMeterData_ReturnsFailure(string json)
    {
        AiQuotaSnapshot snapshot = OpenCodeGoQuotaProvider.ParseUsage(json, Now);

        Assert.False(snapshot.Succeeded);
        Assert.Empty(snapshot.Windows);
        Assert.False(string.IsNullOrWhiteSpace(snapshot.ErrorMessage));
    }

    [Fact]
    public async Task Fetch_WithConfiguredKey_CallsUsageEndpoint()
    {
        var store = new InMemorySecretStore();
        store.WriteString(SecretSlots.OpenCodeGoApiKey, "oc_sk_test");

        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(LiveUsageJson));
        using var client = new HttpClient(handler);
        var provider = new OpenCodeGoQuotaProvider(store, client);

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(new AiQuotaSettings { OpenCodeGoEnabled = true }, () => Now),
            TestRuntime.Token);

        Assert.True(snapshot.Succeeded);
        Assert.Equal(3, snapshot.Windows.Count);
        Assert.Equal(99.0, snapshot.Windows[1].RemainingPercent!.Value, 6);

        RecordedRequest request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(OpenCodeGoQuotaProvider.UsageApiUrl, request.Uri.ToString());
        Assert.Equal("Bearer oc_sk_test", request.Header("Authorization"));
    }

    [Fact]
    public async Task Fetch_WithoutKey_DoesNotCallEndpoint()
    {
        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(LiveUsageJson));
        using var client = new HttpClient(handler);
        var provider = new OpenCodeGoQuotaProvider(new InMemorySecretStore(), client);

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(new AiQuotaSettings(), () => Now),
            TestRuntime.Token);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("未配置 OpenCode Go API Key", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task Fetch_WhenUnauthorized_ReportsInvalidKey()
    {
        var store = new InMemorySecretStore();
        store.WriteString(SecretSlots.OpenCodeGoApiKey, "oc_sk_stale");

        var handler = new RecordingHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        using var client = new HttpClient(handler);
        var provider = new OpenCodeGoQuotaProvider(store, client);

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(new AiQuotaSettings(), () => Now),
            TestRuntime.Token);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("无效或已过期", snapshot.ErrorMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Fetch_WhenForbidden_IncludesServerMessage()
    {
        var store = new InMemorySecretStore();
        store.WriteString(SecretSlots.OpenCodeGoApiKey, "oc_sk_no_go");

        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json(
            """{"type":"error","error":{"type":"EntitlementError","message":"OpenCode Go subscription required."}}""",
            HttpStatusCode.Forbidden));
        using var client = new HttpClient(handler);
        var provider = new OpenCodeGoQuotaProvider(store, client);

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(new AiQuotaSettings(), () => Now),
            TestRuntime.Token);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("OpenCode Go subscription required.", snapshot.ErrorMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Fetch_WhenBodyIsNotJson_ReturnsFailure()
    {
        var store = new InMemorySecretStore();
        store.WriteString(SecretSlots.OpenCodeGoApiKey, "oc_sk_test");

        var handler = new RecordingHttpMessageHandler(_ => HttpResponses.Json("<html>oops</html>", HttpStatusCode.OK));
        using var client = new HttpClient(handler);
        var provider = new OpenCodeGoQuotaProvider(store, client);

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(new AiQuotaSettings(), () => Now),
            TestRuntime.Token);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("无法解析", snapshot.ErrorMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Fetch_WhenNetworkFails_ReportsNetworkError()
    {
        var store = new InMemorySecretStore();
        store.WriteString(SecretSlots.OpenCodeGoApiKey, "oc_sk_test");

        using var client = new HttpClient(new ThrowingHttpMessageHandler());
        var provider = new OpenCodeGoQuotaProvider(store, client);

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(new AiQuotaSettings(), () => Now),
            TestRuntime.Token);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("检查网络", snapshot.ErrorMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public void Constructor_RejectsMissingDependencies()
    {
        Assert.Throws<ArgumentNullException>(() => new OpenCodeGoQuotaProvider(null!, new HttpClient()));
        Assert.Throws<ArgumentNullException>(() => new OpenCodeGoQuotaProvider(new InMemorySecretStore(), null!));
    }
}

/// <summary>始终抛网络异常的 HTTP 桩，用于验证网络失败时的中文提示。</summary>
internal sealed class ThrowingHttpMessageHandler : HttpMessageHandler
{
    /// <inheritdoc />
    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
        => throw new HttpRequestException("模拟网络中断。");
}
