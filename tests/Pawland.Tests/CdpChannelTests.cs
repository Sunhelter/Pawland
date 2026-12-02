using System.Text.Json;
using Pawland.Core.AiQuota.Cdp;

namespace Pawland.Tests;

/// <summary>
/// CDP 协议层的测试：JSON-RPC 帧的 id 分配、事件通知跳过、错误响应、体积上限与超时（ADR-0007）。
/// 全部跑在脚本化传输上，不连真实浏览器。
/// </summary>
public sealed class CdpChannelTests
{
    private static readonly Uri Endpoint =
        new("ws://127.0.0.1:9222/devtools/browser/6f8f5a3e-1c2b-4f6a-9d3e-2b1c0a9f8e7d");

    [Fact]
    public async Task SendCommandAsync_AssignsIncreasingIdsAndForwardsSessionId()
    {
        var transport = new FakeCdpTransport();
        transport.OnSend = payload =>
        {
            long id = ReadId(payload);
            transport.Enqueue($"{{\"id\":{id},\"result\":{{\"ok\":true}}}}");
            return Task.CompletedTask;
        };

        await using var channel = new CdpJsonRpcChannel(transport);
        await channel.StartAsync(Endpoint, TestRuntime.Token);

        JsonElement first = await channel.SendCommandAsync("Target.getTargets", null, null, TestRuntime.Token);
        JsonElement second = await channel.SendCommandAsync(
            "Runtime.evaluate",
            "{\"expression\":\"1\",\"returnByValue\":true}",
            "session-7",
            TestRuntime.Token);

        Assert.True(first.GetProperty("ok").GetBoolean());
        Assert.True(second.GetProperty("ok").GetBoolean());
        Assert.Equal(2, transport.Sent.Count);

        using JsonDocument firstFrame = JsonDocument.Parse(transport.Sent[0]);
        using JsonDocument secondFrame = JsonDocument.Parse(transport.Sent[1]);

        Assert.Equal(1, firstFrame.RootElement.GetProperty("id").GetInt64());
        Assert.False(firstFrame.RootElement.TryGetProperty("sessionId", out _));
        Assert.False(firstFrame.RootElement.TryGetProperty("params", out _));

        Assert.Equal(2, secondFrame.RootElement.GetProperty("id").GetInt64());
        Assert.Equal("session-7", secondFrame.RootElement.GetProperty("sessionId").GetString());
        Assert.Equal(
            "1",
            secondFrame.RootElement.GetProperty("params").GetProperty("expression").GetString());
    }

    [Fact]
    public async Task SendCommandAsync_WithoutStart_FailsImmediately()
    {
        var transport = new FakeCdpTransport();
        await using var channel = new CdpJsonRpcChannel(transport);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => channel.SendCommandAsync("Target.getTargets", null, null, TestRuntime.Token));
        Assert.Empty(transport.Sent);
    }

    [Fact]
    public async Task SendCommandAsync_SkipsEventNotifications()
    {
        var events = new List<string>();
        var transport = new FakeCdpTransport();
        transport.OnSend = payload =>
        {
            long id = ReadId(payload);
            transport.Enqueue("{\"method\":\"Target.targetCreated\",\"params\":{\"targetInfo\":{}}}");
            transport.Enqueue("{\"method\":\"Target.targetDestroyed\",\"params\":{}}");
            transport.Enqueue($"{{\"id\":{id},\"result\":{{\"value\":42}}}}");
            return Task.CompletedTask;
        };

        await using var channel = new CdpJsonRpcChannel(transport);
        channel.EventReceived += events.Add;
        await channel.StartAsync(Endpoint, TestRuntime.Token);

        JsonElement result = await channel.SendCommandAsync("Target.getTargets", null, null, TestRuntime.Token);

        Assert.Equal(42, result.GetProperty("value").GetInt32());
        Assert.Equal(["Target.targetCreated", "Target.targetDestroyed"], events);
    }

    [Fact]
    public async Task SendCommandAsync_TranslatesErrorResponse()
    {
        var transport = new FakeCdpTransport();
        transport.OnSend = payload =>
        {
            long id = ReadId(payload);
            transport.Enqueue(
                $"{{\"id\":{id},\"error\":{{\"code\":-32601,\"message\":\"'Runtime.evaluate' wasn't found\"}}}}");
            return Task.CompletedTask;
        };

        await using var channel = new CdpJsonRpcChannel(transport);
        await channel.StartAsync(Endpoint, TestRuntime.Token);

        var exception = await Assert.ThrowsAsync<CdpCommandException>(
            () => channel.SendCommandAsync("Runtime.evaluate", null, "s", TestRuntime.Token));

        Assert.Equal(-32601, exception.Code);
        Assert.Equal("Runtime.evaluate", exception.Method);
        Assert.Contains("wasn't found", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendCommandAsync_RejectsOversizedMessage()
    {
        var transport = new FakeCdpTransport();
        transport.OnSend = payload =>
        {
            long id = ReadId(payload);
            string padding = new('x', 512);
            transport.Enqueue($"{{\"id\":{id},\"result\":{{\"text\":\"{padding}\"}}}}");
            return Task.CompletedTask;
        };

        await using var channel = new CdpJsonRpcChannel(transport, maxMessageBytes: 128);
        await channel.StartAsync(Endpoint, TestRuntime.Token);

        await Assert.ThrowsAsync<CdpProtocolException>(
            () => channel.SendCommandAsync("Target.getTargets", null, null, TestRuntime.Token));
    }

    [Fact]
    public async Task SendCommandAsync_FailsWhenTransportCloses()
    {
        var transport = new FakeCdpTransport();
        transport.OnSend = _ =>
        {
            transport.Complete();
            return Task.CompletedTask;
        };

        await using var channel = new CdpJsonRpcChannel(transport);
        await channel.StartAsync(Endpoint, TestRuntime.Token);

        await Assert.ThrowsAsync<CdpProtocolException>(
            () => channel.SendCommandAsync("Target.getTargets", null, null, TestRuntime.Token));
    }

    [Fact]
    public async Task SendCommandAsync_TimesOutWithoutResponse()
    {
        var transport = new FakeCdpTransport();
        await using var channel = new CdpJsonRpcChannel(
            transport,
            commandTimeout: TimeSpan.FromMilliseconds(80));
        await channel.StartAsync(Endpoint, TestRuntime.Token);

        await Assert.ThrowsAsync<TimeoutException>(
            () => channel.SendCommandAsync("Target.getTargets", null, null, TestRuntime.Token));
    }

    [Fact]
    public async Task SendCommandAsync_AfterFault_ThrowsWithoutSending()
    {
        var transport = new FakeCdpTransport();
        transport.OnSend = _ =>
        {
            transport.Complete();
            return Task.CompletedTask;
        };

        await using var channel = new CdpJsonRpcChannel(transport);
        await channel.StartAsync(Endpoint, TestRuntime.Token);
        await Assert.ThrowsAsync<CdpProtocolException>(
            () => channel.SendCommandAsync("Target.getTargets", null, null, TestRuntime.Token));

        int before = transport.Sent.Count;
        await Assert.ThrowsAsync<CdpProtocolException>(
            () => channel.SendCommandAsync("Target.getTargets", null, null, TestRuntime.Token));
        Assert.Equal(before, transport.Sent.Count);
    }

    [Fact]
    public void EndpointResult_RejectsNonLoopbackOrNonWebSocket()
    {
        Assert.Throws<ArgumentException>(() => ChromiumEndpointResult.Found(new Uri("ws://10.0.0.8:9222/devtools/browser/x")));
        Assert.Throws<ArgumentException>(() => ChromiumEndpointResult.Found(new Uri("http://127.0.0.1:9222/devtools/browser/x")));

        ChromiumEndpointResult found = ChromiumEndpointResult.Found(Endpoint);
        Assert.True(found.Succeeded);
        Assert.Empty(found.ErrorMessage);

        ChromiumEndpointResult failure = ChromiumEndpointResult.Failure("没找到端口文件。");
        Assert.False(failure.Succeeded);
        Assert.Null(failure.WebSocketUri);
    }

    /// <summary>从请求帧里取 <c>id</c>。</summary>
    /// <param name="payload">请求 JSON。</param>
    private static long ReadId(string payload)
    {
        using JsonDocument document = JsonDocument.Parse(payload);
        return document.RootElement.GetProperty("id").GetInt64();
    }
}
