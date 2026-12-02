using System.Net;
using Pawland.Core.AiQuota.Cdp;
using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;
using Pawland.Core.Security;
using Pawland.Core.Settings;

namespace Pawland.Tests;

/// <summary>
/// Gemini Web 额度源的测试：按额度块解析、随界面语言变化的标题与方向词、时间点重置（ADR-0007）。
/// 页面结构取自 2026-12-02 的真实 `/usage` 页面，对话与昵称不在额度块内。
/// </summary>
public sealed class GeminiWebQuotaProviderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 8, 0, 0, TimeSpan.FromHours(8));

    /// <summary>中文界面：块首行是「当前用量」「每周限额」，重置时间是 24 小时制。</summary>
    private const string ChinesePayload =
        """
        {"blocks":[
          "当前用量\ninfo\n已使用 7%\n重置时间：15:36",
          "每周限额\n重置时间：12月8日13:36\n已使用 3%"
        ],"text":"Gemini\nExample User\nPro\n用量限额\nPRO\n","email":""}
        """;

    /// <summary>英文界面：同一套结构，标题、方向词与时间格式都换成了英文与 12 小时制。</summary>
    private const string EnglishPayload =
        """
        {"blocks":[
          "Current usage\n7% used\nResets at 3:36 PM",
          "Weekly limit\nResets at Dec 8, 1:36 PM\n3% used"
        ],"text":"Gemini\nExample User\nPro\nUsage limits\nPRO\n","email":""}
        """;

    [Fact]
    public void ParseUsagePayload_ChineseInterface_ReadsWindowsAndClockResets()
    {
        AiQuotaSnapshot snapshot = GeminiWebQuotaProvider.ParseUsagePayload(ChinesePayload, Now);

        Assert.True(snapshot.Succeeded);
        Assert.Equal("Pro", snapshot.PlanName);
        Assert.Equal(2, snapshot.Windows.Count);

        // 标签直接用页面原文，不做翻译。
        Assert.Equal("当前用量", snapshot.Windows[0].Label);
        Assert.Equal(93.0, snapshot.Windows[0].RemainingPercent!.Value, 6);
        Assert.Equal(new DateTimeOffset(2026, 12, 2, 15, 36, 0, TimeSpan.FromHours(8)), snapshot.Windows[0].ResetsAt);
        Assert.Equal(TimeSpan.FromHours(7) + TimeSpan.FromMinutes(36), snapshot.Windows[0].ResetCountdown);
        Assert.Equal(ResetTimePrecision.Minute, snapshot.Windows[0].ResetPrecision);

        Assert.Equal("每周限额", snapshot.Windows[1].Label);
        Assert.Equal(97.0, snapshot.Windows[1].RemainingPercent!.Value, 6);
        Assert.Equal(new DateTimeOffset(2026, 12, 8, 13, 36, 0, TimeSpan.FromHours(8)), snapshot.Windows[1].ResetsAt);
    }

    [Fact]
    public void ParseUsagePayload_EnglishInterface_KeepsOriginalLabelsAndParsesAmPm()
    {
        AiQuotaSnapshot snapshot = GeminiWebQuotaProvider.ParseUsagePayload(EnglishPayload, Now);

        Assert.True(snapshot.Succeeded);
        Assert.Equal(2, snapshot.Windows.Count);

        Assert.Equal("Current usage", snapshot.Windows[0].Label);
        Assert.Equal(93.0, snapshot.Windows[0].RemainingPercent!.Value, 6);
        Assert.Equal(new DateTimeOffset(2026, 12, 2, 15, 36, 0, TimeSpan.FromHours(8)), snapshot.Windows[0].ResetsAt);

        Assert.Equal("Weekly limit", snapshot.Windows[1].Label);
        Assert.Equal(97.0, snapshot.Windows[1].RemainingPercent!.Value, 6);
        Assert.Equal(new DateTimeOffset(2026, 12, 8, 13, 36, 0, TimeSpan.FromHours(8)), snapshot.Windows[1].ResetsAt);
        Assert.Equal(ResetTimePrecision.Minute, snapshot.Windows[1].ResetPrecision);
    }

    [Fact]
    public void ParseUsagePayload_WithoutDirectionWord_DefaultsToUsed()
    {
        // 界面语言未知时没有任何方向词可匹配：页面语义是「已使用」，必须按已使用换算而不是按剩余。
        AiQuotaSnapshot snapshot = GeminiWebQuotaProvider.ParseUsagePayload(
            """{"blocks":["Límite semanal\n7%"],"text":""}""",
            Now);

        Assert.True(snapshot.Succeeded);
        QuotaWindow window = Assert.Single(snapshot.Windows);
        Assert.Equal("Límite semanal", window.Label);
        Assert.Equal(93.0, window.RemainingPercent!.Value, 6);
    }

    [Fact]
    public void ParseUsagePayload_WhenBlockSaysRemaining_DoesNotInvert()
    {
        AiQuotaSnapshot snapshot = GeminiWebQuotaProvider.ParseUsagePayload(
            """{"blocks":["每周限额\n剩余 82%"],"text":""}""",
            Now);

        Assert.True(snapshot.Succeeded);
        QuotaWindow window = Assert.Single(snapshot.Windows);
        Assert.Equal("每周限额", window.Label);
        Assert.Equal(82.0, window.RemainingPercent!.Value, 6);
        Assert.Null(window.ResetsAt);
        Assert.Null(window.ResetCountdown);
        Assert.Equal(ResetTimePrecision.Unknown, window.ResetPrecision);
    }

    [Fact]
    public void ParseUsagePayload_WhenResetClockAlreadyPassed_MovesToNextDay()
    {
        AiQuotaSnapshot snapshot = GeminiWebQuotaProvider.ParseUsagePayload(
            """{"blocks":["当前用量\n已使用 10%\n重置时间：07:00"],"text":""}""",
            Now);

        Assert.True(snapshot.Succeeded);
        QuotaWindow window = Assert.Single(snapshot.Windows);
        Assert.Equal(90.0, window.RemainingPercent!.Value, 6);
        Assert.Equal(new DateTimeOffset(2026, 12, 3, 7, 0, 0, TimeSpan.FromHours(8)), window.ResetsAt);
        Assert.Equal(TimeSpan.FromHours(23), window.ResetCountdown);
    }

    [Fact]
    public void ParseUsagePayload_SkipsBlocksWithoutTitleOrPercent()
    {
        AiQuotaSnapshot snapshot = GeminiWebQuotaProvider.ParseUsagePayload(
            """{"blocks":["已使用 40%","当前用量\n已使用 20%"],"text":""}""",
            Now);

        Assert.True(snapshot.Succeeded);
        QuotaWindow window = Assert.Single(snapshot.Windows);
        Assert.Equal("当前用量", window.Label);
        Assert.Equal(80.0, window.RemainingPercent!.Value, 6);
    }

    [Fact]
    public void ParseUsagePayload_WhenWordOnlyLooksLikeMonth_IgnoresDatePart()
    {
        // "Decimal" 以 Dec 开头但不是月份，只能按时间点解析成今天 13:36，不能当成 12 月 3 日。
        AiQuotaSnapshot snapshot = GeminiWebQuotaProvider.ParseUsagePayload(
            """{"blocks":["Weekly limit\n3% used\nResets at Decimal 3, 1:36 PM"],"text":""}""",
            Now);

        Assert.True(snapshot.Succeeded);
        QuotaWindow window = Assert.Single(snapshot.Windows);
        Assert.Equal(new DateTimeOffset(2026, 12, 2, 13, 36, 0, TimeSpan.FromHours(8)), window.ResetsAt);
    }

    [Fact]
    public void ParseUsagePayload_UppercaseMonth_ParsesDate()
    {
        AiQuotaSnapshot snapshot = GeminiWebQuotaProvider.ParseUsagePayload(
            """{"blocks":["Weekly limit\n3% used\nResets at DEC 8, 1:36 PM"],"text":""}""",
            Now);

        Assert.True(snapshot.Succeeded);
        QuotaWindow window = Assert.Single(snapshot.Windows);
        Assert.Equal(new DateTimeOffset(2026, 12, 8, 13, 36, 0, TimeSpan.FromHours(8)), window.ResetsAt);
    }

    [Fact]
    public void ParseUsagePayload_MasksAccountFromEmail()
    {
        AiQuotaSnapshot snapshot = GeminiWebQuotaProvider.ParseUsagePayload(
            """{"blocks":["当前用量\n已使用 5%"],"text":"Example","email":"mailto:demo.user@gmail.com"}""",
            Now);

        Assert.True(snapshot.Succeeded);
        Assert.Equal("de***@gmail.com", snapshot.AccountLabel);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{ broken")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"blocks\":[]}")]
    public void ParseUsagePayload_WithoutBlocks_ReturnsFailure(string? valueJson)
    {
        AiQuotaSnapshot snapshot = GeminiWebQuotaProvider.ParseUsagePayload(valueJson, Now);

        Assert.False(snapshot.Succeeded);
        Assert.Empty(snapshot.Windows);
        Assert.False(string.IsNullOrWhiteSpace(snapshot.ErrorMessage));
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
            {"blocks":["Google AI Pro\n每周限额\n剩余 82%"],"text":"Pro","email":"mailto:demo.user@gmail.com"}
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

        // 失效的会话不留在凭据库里。
        Assert.Null(store.ReadString(SecretSlots.GeminiSession));
    }

    [Fact]
    public async Task Fetch_WithValidSessionButNoPage_AsksToOpenUsagePage()
    {
        var store = new InMemorySecretStore();
        store.WriteString(
            SecretSlots.GeminiSession,
            """{"cookieHeader":"SID=ok","accountLabel":"de***@gmail.com","baseUrl":"https://gemini.google.com/usage"}""");

        var handler = new RecordingHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<html><body><div id=\"app\"></div></body></html>"),
        });
        var provider = new GeminiWebQuotaProvider(store, new HttpClient(handler));

        AiQuotaSnapshot snapshot = await provider.FetchAsync(
            new AiQuotaFetchContext(new AiQuotaSettings(), cdp: null, "未开启远程调试。", () => Now),
            TestRuntime.Token);

        Assert.False(snapshot.Succeeded);
        Assert.Contains("gemini.google.com/usage", snapshot.ErrorMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Fetch_WhenScriptFails_ReturnsFailureWithoutTouchingSession()
    {
        var store = new InMemorySecretStore();
        store.WriteString(SecretSlots.GeminiSession, """{"cookieHeader":"SID=keep"}""");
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

        // 解析失败时不能覆盖已有会话。
        Assert.Equal("""{"cookieHeader":"SID=keep"}""", store.ReadString(SecretSlots.GeminiSession));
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
