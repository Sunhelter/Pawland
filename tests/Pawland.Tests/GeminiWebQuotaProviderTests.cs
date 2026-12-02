using System.Net;
using Pawland.Core.AiQuota.Cdp;
using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;
using Pawland.Core.Security;
using Pawland.Core.Settings;

namespace Pawland.Tests;

/// <summary>
/// Gemini Web 额度源的测试：页面文本解析、Cookie 过滤、会话保存与失效引导（ADR-0007）。
/// 全部离线，不访问 Google。
/// </summary>
public sealed class GeminiWebQuotaProviderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 8, 0, 0, TimeSpan.FromHours(8));

    private const string UsageText =
        """
        Gemini
        Google AI Pro
        5 小时
        已使用 64%
        2 小时 15 分后重置
        每周
        剩余 82%
        """;

    [Fact]
    public void ParseUsageText_ReadsDirectionAndResetCountdown()
    {
        AiQuotaSnapshot snapshot = GeminiWebQuotaProvider.ParseUsageText(UsageText, Now);

        Assert.True(snapshot.Succeeded);
        Assert.Null(snapshot.ErrorMessage);
        Assert.Equal(AiQuotaProviderKind.GeminiWeb, snapshot.Provider);
        Assert.Equal("Google AI Pro", snapshot.PlanName);
        Assert.Equal(2, snapshot.Windows.Count);

        QuotaWindow fiveHour = snapshot.Windows[0];
        Assert.Equal("5 小时", fiveHour.Label);
        Assert.Equal(36.0, fiveHour.RemainingPercent!.Value, 6);
        Assert.Equal(Now.AddHours(2).AddMinutes(15), fiveHour.ResetsAt);
        Assert.Contains("重置", fiveHour.ResetInText, StringComparison.Ordinal);

        QuotaWindow weekly = snapshot.Windows[1];
        Assert.Equal("每周", weekly.Label);
        Assert.Equal(82.0, weekly.RemainingPercent!.Value, 6);
        Assert.Null(weekly.ResetsAt);
    }

    [Fact]
    public void ParseUsageText_SkipsPercentagesWithoutLabel()
    {
        AiQuotaSnapshot snapshot = GeminiWebQuotaProvider.ParseUsageText(
            "Gemini\n整体进度 40%\n每周\n75%",
            Now);

        Assert.True(snapshot.Succeeded);
        QuotaWindow window = Assert.Single(snapshot.Windows);
        Assert.Equal("每周", window.Label);
        Assert.Equal(75.0, window.RemainingPercent!.Value, 6);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void ParseUsageText_EmptyText_ReturnsFailure(string text)
    {
        AiQuotaSnapshot snapshot = GeminiWebQuotaProvider.ParseUsageText(text, Now);

        Assert.False(snapshot.Succeeded);
        Assert.Empty(snapshot.Windows);
        Assert.Contains("Gemini", snapshot.ErrorMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public void ParseUsageText_WithoutQuota_ReturnsGuidanceFailure()
    {
        AiQuotaSnapshot snapshot = GeminiWebQuotaProvider.ParseUsageText("Gemini\n开始对话", Now);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("gemini.google.com/usage", snapshot.ErrorMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Fetch_WithOpenPage_SavesFilteredSession()
    {
        var store = new InMemorySecretStore();
        var client = new FakeCdpClient();
        client.Targets.Add(new ChromiumTargetInfo("t1", "page", "https://gemini.google.com/u/2/usage", "Gemini"));
        client.Cookies.Add(new ChromiumCookie("SID", "google-cookie", ".google.com", "/", true, true));
        client.Cookies.Add(new ChromiumCookie("YOUTUBE_TOKEN", "youtube-cookie", ".youtube.com", "/", true, true));
        client.EvaluateHandler = _ => ChromiumEvaluationResult.Success(
            """
            {"text":"Google AI Pro\n每周\n剩余 82%\n","email":"mailto:demo.user@gmail.com"}
            """);

        var provider = new GeminiWebQuotaProvider(store, new HttpClient(new RecordingHttpMessageHandler(
            _ => HttpResponses.Json("{}"))));

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(new AiQuotaSettings(), client, string.Empty, () => Now),
            TestRuntime.Token);

        Assert.True(snapshot.Succeeded);
        Assert.Equal("de***@gmail.com", snapshot.AccountLabel);
        Assert.Equal(1, client.AttachCount);
        Assert.Equal(1, client.DetachCount);

        string? session = store.ReadString(SecretSlots.GeminiSession);
        Assert.NotNull(session);
        Assert.Contains("SID=google-cookie", session, StringComparison.Ordinal);
        Assert.DoesNotContain("YOUTUBE_TOKEN", session, StringComparison.Ordinal);
        Assert.DoesNotContain("demo.user@gmail.com", session, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Fetch_WithoutPageAndWithoutSession_ReturnsBrowserGuidance()
    {
        var provider = new GeminiWebQuotaProvider(
            new InMemorySecretStore(),
            new HttpClient(new RecordingHttpMessageHandler(_ => HttpResponses.Json("{}"))));
        var client = new FakeCdpClient();

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(new AiQuotaSettings(), client, string.Empty, () => Now),
            TestRuntime.Token);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("gemini.google.com/usage", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.Contains("edge://inspect", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.Equal(0, client.AttachCount);
    }

    [Fact]
    public async Task Fetch_WithoutBrowser_IncludesResolverReason()
    {
        var provider = new GeminiWebQuotaProvider(
            new InMemorySecretStore(),
            new HttpClient(new RecordingHttpMessageHandler(_ => HttpResponses.Json("{}"))));

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(
                new AiQuotaSettings(),
                cdp: null,
                "未找到 Microsoft Edge 的远程调试端口文件。",
                () => Now),
            TestRuntime.Token);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("未找到 Microsoft Edge", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.Contains("gemini.google.com/usage", snapshot.ErrorMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Fetch_WhenSessionExpired_ReportsRelogin()
    {
        var store = new InMemorySecretStore();
        store.WriteString(
            SecretSlots.GeminiSession,
            """{"cookieHeader":"SID=stale","accountLabel":"de***@gmail.com","baseUrl":"https://gemini.google.com/usage"}""");

        var handler = new RecordingHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        var provider = new GeminiWebQuotaProvider(store, new HttpClient(handler));

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(new AiQuotaSettings(), cdp: null, "未开启远程调试。", () => Now),
            TestRuntime.Token);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("会话已失效", snapshot.ErrorMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Fetch_WithSession_RendersBackgroundPage()
    {
        var store = new InMemorySecretStore();
        store.WriteString(
            SecretSlots.GeminiSession,
            """{"cookieHeader":"SID=ok","accountLabel":"de***@gmail.com","baseUrl":"https://gemini.google.com/usage"}""");

        var handler = new RecordingHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<html><body><p>每周</p><p>剩余 55%</p></body></html>"),
        });
        var provider = new GeminiWebQuotaProvider(store, new HttpClient(handler));

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(new AiQuotaSettings(), cdp: null, "未开启远程调试。", () => Now),
            TestRuntime.Token);

        Assert.True(snapshot.Succeeded);
        Assert.Equal("de***@gmail.com", snapshot.AccountLabel);
        Assert.Equal(55.0, Assert.Single(snapshot.Windows).RemainingPercent!.Value, 6);
    }

    [Fact]
    public async Task Fetch_WhenScriptFails_ReturnsFailure()
    {
        var store = new InMemorySecretStore();
        var client = new FakeCdpClient();
        client.Targets.Add(new ChromiumTargetInfo("t1", "page", "https://gemini.google.com/usage", "Gemini"));
        client.EvaluationResult = ChromiumEvaluationResult.Failure("ReferenceError");

        var provider = new GeminiWebQuotaProvider(store, new HttpClient(new RecordingHttpMessageHandler(
            _ => HttpResponses.Json("{}"))));

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(new AiQuotaSettings(), client, string.Empty, () => Now),
            TestRuntime.Token);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("脚本执行失败", snapshot.ErrorMessage!, StringComparison.Ordinal);
        Assert.Equal(1, client.DetachCount);
    }

    [Fact]
    public void Disconnect_ClearsSessionSlot()
    {
        var store = new InMemorySecretStore();
        store.WriteString(SecretSlots.GeminiSession, """{"cookieHeader":"SID=1"}""");
        var provider = new GeminiWebQuotaProvider(store, new HttpClient());

        provider.Disconnect();

        Assert.Null(store.ReadString(SecretSlots.GeminiSession));
    }
}
