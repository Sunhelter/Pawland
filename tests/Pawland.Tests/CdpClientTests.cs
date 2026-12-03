using System.Text.Json;
using Pawland.Core.AiQuota.Cdp;

namespace Pawland.Tests;

/// <summary>
/// 默认 CDP 客户端的测试：四个只读操作的参数拼装与响应解析（ADR-0007）。
/// 传输层用脚本化桩，测试不访问真实浏览器。
/// </summary>
public sealed class CdpClientTests
{
    private static readonly Uri Endpoint =
        new("ws://127.0.0.1:9222/devtools/browser/6f8f5a3e-1c2b-4f6a-9d3e-2b1c0a9f8e7d");

    [Fact]
    public async Task Client_ReadsTargetsCookiesAndEvaluation()
    {
        FakeCdpTransport transport = CreateTransport(method => method switch
        {
            "Target.getTargets" =>
                "{\"targetInfos\":[{\"targetId\":\"t1\",\"type\":\"page\",\"url\":\"https://gemini.google.com/usage\",\"title\":\"Gemini\"},"
                + "{\"targetId\":\"t2\",\"type\":\"service_worker\",\"url\":\"\"}]}",
            "Target.attachToTarget" => "{\"sessionId\":\"session-1\"}",
            "Target.detachFromTarget" => "{}",
            "Network.getCookies" =>
                "{\"cookies\":[{\"name\":\"SID\",\"value\":\"abc\",\"domain\":\".google.com\","
                + "\"path\":\"/\",\"secure\":true,\"httpOnly\":true}]}",
            "Runtime.evaluate" => "{\"result\":{\"type\":\"object\",\"value\":{\"text\":\"hello\"}}}",
            _ => "{}",
        });

        await using var client = new WebSocketCdpClient(Endpoint, transport);
        await client.ConnectAsync(TestRuntime.Token);

        IReadOnlyList<ChromiumTargetInfo> targets = await client.GetTargetsAsync(TestRuntime.Token);
        Assert.Equal(2, targets.Count);
        Assert.True(targets[0].IsPage);
        Assert.False(targets[1].IsPage);
        Assert.True(targets[0].TryGetUri(out Uri? uri));
        Assert.Equal("gemini.google.com", uri!.Host);

        IChromiumCdpSession session = await client.AttachToTargetAsync("t1", TestRuntime.Token);
        Assert.Equal("session-1", session.SessionId);

        IReadOnlyList<ChromiumCookie> cookies = await client.GetCookiesAsync(
            session,
            ["https://gemini.google.com/"],
            TestRuntime.Token);
        ChromiumCookie cookie = Assert.Single(cookies);
        Assert.Equal("SID", cookie.Name);
        Assert.True(cookie.Secure);
        Assert.True(cookie.HttpOnly);
        Assert.True(cookie.MatchesDomain("gemini.google.com", suffixMatch: true));
        Assert.False(cookie.MatchesDomain("youtube.com", suffixMatch: true));

        ChromiumEvaluationResult evaluation = await client.EvaluateAsync(session, "1 + 1", TestRuntime.Token);
        Assert.True(evaluation.Succeeded);
        Assert.Contains("hello", evaluation.ValueJson!, StringComparison.Ordinal);

        await client.DetachFromTargetAsync(session, TestRuntime.Token);

        // 请求参数必须只读：按值返回、等待 Promise、不带 userGesture。
        string evaluateFrame = transport.Sent.Last(frame => frame.Contains("Runtime.evaluate", StringComparison.Ordinal));
        using JsonDocument evaluate = JsonDocument.Parse(evaluateFrame);
        JsonElement parameters = evaluate.RootElement.GetProperty("params");
        Assert.True(parameters.GetProperty("returnByValue").GetBoolean());
        Assert.True(parameters.GetProperty("awaitPromise").GetBoolean());
        Assert.False(parameters.GetProperty("userGesture").GetBoolean());

        string cookieFrame = transport.Sent.Last(frame => frame.Contains("Network.getCookies", StringComparison.Ordinal));
        using JsonDocument cookiesFrame = JsonDocument.Parse(cookieFrame);
        Assert.Equal(
            "https://gemini.google.com/",
            cookiesFrame.RootElement.GetProperty("params").GetProperty("urls")[0].GetString());

        string attachFrame = transport.Sent.Last(frame => frame.Contains("Target.attachToTarget", StringComparison.Ordinal));
        using JsonDocument attach = JsonDocument.Parse(attachFrame);
        Assert.True(attach.RootElement.GetProperty("params").GetProperty("flatten").GetBoolean());
    }

    [Fact]
    public async Task GetCookiesAsync_FiltersExpiredAndKeepsSessionCookies()
    {
        FakeCdpTransport transport = CreateTransport(method => method switch
        {
            "Target.attachToTarget" => "{\"sessionId\":\"session-1\"}",
            "Network.getCookies" =>
                "{\"cookies\":["
                + "{\"name\":\"SID\",\"value\":\"v1\",\"domain\":\".google.com\",\"path\":\"/\",\"secure\":true,"
                + "\"httpOnly\":true,\"expires\":1000},"
                + "{\"name\":\"NID\",\"value\":\"v2\",\"domain\":\".google.com\",\"path\":\"/\",\"secure\":true,"
                + "\"httpOnly\":true,\"expires\":4102444800},"
                + "{\"name\":\"SIDCC\",\"value\":\"v3\",\"domain\":\".google.com\",\"path\":\"/\",\"secure\":true,"
                + "\"httpOnly\":true,\"expires\":-1},"
                + "{\"name\":\"NOEXP\",\"value\":\"v4\",\"domain\":\".google.com\",\"path\":\"/\"}]}",
            _ => "{}",
        });

        await using var client = new WebSocketCdpClient(Endpoint, transport);
        await client.ConnectAsync(TestRuntime.Token);

        IChromiumCdpSession session = await client.AttachToTargetAsync("t1", TestRuntime.Token);
        IReadOnlyList<ChromiumCookie> cookies = await client.GetCookiesAsync(
            session,
            ["https://gemini.google.com/"],
            TestRuntime.Token);

        // 1970 年就过期的条目直接丢掉；会话 Cookie（expires <= 0）与缺省字段照常保留。
        Assert.Equal(["NID", "SIDCC", "NOEXP"], cookies.Select(cookie => cookie.Name).ToArray());
        Assert.False(cookies[0].IsExpiredAt(DateTimeOffset.UtcNow));
        Assert.True(cookies[1].IsSessionCookie);
        Assert.True(cookies[2].IsSessionCookie);
    }

    [Fact]
    public void ChromiumCookie_ExpiryBoundaries()
    {
        DateTimeOffset now = new(2026, 12, 3, 0, 0, 0, TimeSpan.Zero);
        double nowSeconds = now.ToUnixTimeSeconds();

        Assert.True(new ChromiumCookie("a", "v", ".example.com", "/", true, true, nowSeconds - 60).IsExpiredAt(now));
        Assert.False(new ChromiumCookie("a", "v", ".example.com", "/", true, true, nowSeconds + 60).IsExpiredAt(now));
        Assert.False(new ChromiumCookie("a", "v", ".example.com", "/", true, true, 0).IsExpiredAt(now));
        Assert.False(new ChromiumCookie("a", "v", ".example.com", "/", true, true, -1).IsExpiredAt(now));
    }

    [Fact]
    public async Task EvaluateAsync_WhenScriptThrows_ReturnsFailureWithDescription()
    {
        FakeCdpTransport transport = CreateTransport(method => method == "Target.attachToTarget"
            ? "{\"sessionId\":\"session-1\"}"
            : "{\"result\":{\"type\":\"object\"},"
                + "\"exceptionDetails\":{\"text\":\"Uncaught\",\"exception\":{\"description\":\"ReferenceError: x is not defined\"}}}");

        await using var client = new WebSocketCdpClient(Endpoint, transport);
        await client.ConnectAsync(TestRuntime.Token);

        IChromiumCdpSession session = await client.AttachToTargetAsync("t1", TestRuntime.Token);
        ChromiumEvaluationResult evaluation = await client.EvaluateAsync(session, "x", TestRuntime.Token);

        Assert.False(evaluation.Succeeded);
        Assert.Contains("ReferenceError", evaluation.ExceptionText!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EvaluateAsync_WhenResultIsUndefined_ReturnsEmptyValue()
    {
        FakeCdpTransport transport = CreateTransport(method => method == "Target.attachToTarget"
            ? "{\"sessionId\":\"session-1\"}"
            : "{\"result\":{\"type\":\"undefined\"}}");

        await using var client = new WebSocketCdpClient(Endpoint, transport);
        await client.ConnectAsync(TestRuntime.Token);

        IChromiumCdpSession session = await client.AttachToTargetAsync("t1", TestRuntime.Token);
        ChromiumEvaluationResult evaluation = await client.EvaluateAsync(session, "void 0", TestRuntime.Token);

        Assert.True(evaluation.Succeeded);
        Assert.Null(evaluation.ValueJson);
    }

    [Fact]
    public async Task AttachToTargetAsync_WithoutSessionId_Throws()
    {
        FakeCdpTransport transport = CreateTransport(_ => "{}");

        await using var client = new WebSocketCdpClient(Endpoint, transport);
        await client.ConnectAsync(TestRuntime.Token);

        await Assert.ThrowsAsync<CdpProtocolException>(
            () => client.AttachToTargetAsync("t1", TestRuntime.Token));
    }

    [Fact]
    public async Task GetTargetsAsync_WithoutArrayField_ReturnsEmpty()
    {
        FakeCdpTransport transport = CreateTransport(_ => "{}");

        await using var client = new WebSocketCdpClient(Endpoint, transport);
        await client.ConnectAsync(TestRuntime.Token);

        Assert.Empty(await client.GetTargetsAsync(TestRuntime.Token));
    }

    [Fact]
    public async Task DisposeAsync_ReleasesTransport()
    {
        FakeCdpTransport transport = CreateTransport(_ => "{}");
        var client = new WebSocketCdpClient(Endpoint, transport);
        await client.ConnectAsync(TestRuntime.Token);

        await client.DisposeAsync();

        Assert.True(transport.Disposed);
    }

    [Fact]
    public void Constructor_RejectsNonLocalEndpoint()
    {
        Assert.Throws<ArgumentException>(() => new WebSocketCdpClient(new Uri("ws://192.168.1.5:9222/devtools/browser/x")));
        Assert.Throws<ArgumentException>(() => new WebSocketCdpClient(new Uri("https://127.0.0.1:9222/devtools/browser/x")));
    }

    /// <summary>构造一个按方法名自动应答的传输桩。</summary>
    /// <param name="respond">根据 CDP 方法名给出 <c>result</c> 的 JSON。</param>
    private static FakeCdpTransport CreateTransport(Func<string, string> respond)
    {
        var transport = new FakeCdpTransport();
        transport.OnSend = payload =>
        {
            using JsonDocument document = JsonDocument.Parse(payload);
            long id = document.RootElement.GetProperty("id").GetInt64();
            string method = document.RootElement.GetProperty("method").GetString() ?? string.Empty;
            transport.Enqueue($"{{\"id\":{id},\"result\":{respond(method)}}}");
            return Task.CompletedTask;
        };

        return transport;
    }
}
