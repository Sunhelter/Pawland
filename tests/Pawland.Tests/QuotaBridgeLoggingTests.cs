using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Pawland.Core.AiQuota;
using Pawland.Core.AiQuota.Bridge;
using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;
using Pawland.Core.Diagnostics;
using Pawland.Core.Settings;

namespace Pawland.Tests;

/// <summary>
/// 桥接服务与额度调度调试日志测试
/// </summary>
public sealed class QuotaBridgeLoggingTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(new DateTime(2026, 12, 4, 10, 0, 0, DateTimeKind.Local));

    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "PawlandTests",
        Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 临时目录清理失败不影响测试结论。
        }
    }

    [Fact]
    public async Task DebugLog_RecordsBridgeAccessPlanAndRedactedIngestDiagnosticsWithoutLeakingSecrets()
    {
        string logDir = Path.Combine(_directory, "logs");
        string cachePath = Path.Combine(_directory, "ai-quota-cache.json");
        var log = new Log(logDir, LogLevel.Debug);

        var settings = new AiQuotaSettings
        {
            GeminiWebEnabled = true,
            AntigravityWebEnabled = true,
        };
        var geminiProvider = new FakeAiQuotaProvider(AiQuotaProviderKind.GeminiWeb, "Gemini")
        {
            Transport = AiQuotaProviderTransport.BridgePush,
        };
        var antigravityProvider = new FakeAiQuotaProvider(AiQuotaProviderKind.AntigravityWeb, "Antigravity")
        {
            Transport = AiQuotaProviderTransport.BridgePush,
        };
        var capsules = new AiQuotaCapsuleService(
            settings,
            [geminiProvider, antigravityProvider],
            new JsonFileCache<AiQuotaCacheState>(cachePath, CapsulesJsonContext.Default.AiQuotaCacheState),
            () => Now,
            log: log);

        var auth = new QuotaBridgeAuth(new InMemorySecretStore(), () => Now);
        await using var server = new QuotaBridgeServer(
            auth,
            new UserscriptQuotaIngestor(),
            capsules,
            port: 0,
            log: log,
            clock: () => Now);

        Assert.True(server.Start());

        using var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false };
        using var client = new HttpClient(handler)
        {
            BaseAddress = new Uri($"http://127.0.0.1:{server.BoundPort}"),
            Timeout = TimeSpan.FromSeconds(15),
        };

        // 1. 健康检查与带敏感配对码查询串的配对页访问。
        using (HttpResponseMessage healthResponse = await client.GetAsync(QuotaBridgeServer.HealthPath, TestRuntime.Token))
        {
            Assert.Equal(HttpStatusCode.OK, healthResponse.StatusCode);
        }

        string pairingCode = auth.IssuePairingCode(QuotaBridgeAuth.DefaultPairingCodeLifetime);
        using (HttpResponseMessage pairPageResponse = await client.GetAsync(
            $"{QuotaBridgeServer.PairPagePath}?code={pairingCode}",
            TestRuntime.Token))
        {
            Assert.Equal(HttpStatusCode.OK, pairPageResponse.StatusCode);
        }

        // 2. 交换配对码获取持久令牌。
        string token;
        using (var pairContent = new StringContent(
            JsonSerializer.Serialize(
                new QuotaBridgePairRequest { Code = pairingCode, ScriptVersion = "1.5.0" },
                BridgeJsonContext.Default.QuotaBridgePairRequest),
            Encoding.UTF8,
            "application/json"))
        using (HttpResponseMessage pairResponse = await client.PostAsync(
            QuotaBridgeServer.PairApiPath,
            pairContent,
            TestRuntime.Token))
        {
            Assert.Equal(HttpStatusCode.OK, pairResponse.StatusCode);
            using JsonDocument doc = JsonDocument.Parse(await pairResponse.Content.ReadAsStringAsync(TestRuntime.Token));
            token = doc.RootElement.GetProperty("token").GetString()!;
        }

        // 3. 手动刷新入队后拉取计划。
        server.RequestRefresh(AiQuotaProviderKind.AntigravityWeb);

        using (var planMessage = new HttpRequestMessage(HttpMethod.Get, QuotaBridgeServer.PlanPath))
        {
            planMessage.Headers.TryAddWithoutValidation(QuotaBridgeProtocol.TokenHeaderName, token);
            planMessage.Headers.TryAddWithoutValidation(QuotaBridgeProtocol.ClientKindHeaderName, QuotaBridgeProtocol.ClientKindExtension);
            planMessage.Headers.TryAddWithoutValidation(QuotaBridgeProtocol.ScriptVersionHeaderName, "1.5.0");

            using HttpResponseMessage planResponse = await client.SendAsync(planMessage, TestRuntime.Token);
            Assert.Equal(HttpStatusCode.OK, planResponse.StatusCode);
        }

        // 4. 模拟 Antigravity HTTP 400 错误体（含 XSSI 前缀、邮箱、SAPISIDHASH、非回环 IP）与诊断字段。
        const string googleErrorBody =
            ")]}'\n"
            + """{"error":{"code":400,"status":"INVALID_ARGUMENT","message":"Rejected SAPISIDHASH 1700000000_secret_sig for alice@example.com from 198.51.100.42"}}""";

        var ingestPayload = new QuotaBridgeIngestRequest
        {
            Provider = nameof(AiQuotaProviderKind.AntigravityWeb),
            AccountId = QuotaBridgeProtocol.DefaultAccountId,
            StatusCode = 400,
            Body = googleErrorBody,
            ScriptVersion = "1.5.0",
            DiagnosticMeta = "mode=web;retry=1;acct=alice@example.com",
        };

        using (var ingestMessage = new HttpRequestMessage(HttpMethod.Post, QuotaBridgeServer.IngestPath)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(ingestPayload, BridgeJsonContext.Default.QuotaBridgeIngestRequest),
                Encoding.UTF8,
                "application/json"),
        })
        {
            ingestMessage.Headers.TryAddWithoutValidation(QuotaBridgeProtocol.TokenHeaderName, token);
            ingestMessage.Headers.TryAddWithoutValidation(QuotaBridgeProtocol.ClientKindHeaderName, QuotaBridgeProtocol.ClientKindExtension);
            ingestMessage.Headers.TryAddWithoutValidation(QuotaBridgeProtocol.ScriptVersionHeaderName, "1.5.0");

            using HttpResponseMessage ingestResponse = await client.SendAsync(ingestMessage, TestRuntime.Token);
            Assert.Equal(HttpStatusCode.OK, ingestResponse.StatusCode);
        }

        string logFile = Assert.Single(Directory.GetFiles(logDir, "*.log"));
        string logContent = File.ReadAllText(logFile);

        // 验证核心调试链路均已落盘。
        Assert.Contains("HTTP GET /v1/bridge/health -> 200", logContent, StringComparison.Ordinal);
        Assert.Contains("HTTP GET /pair -> 200", logContent, StringComparison.Ordinal);
        Assert.Contains("HTTP GET /v1/bridge/plan -> 200", logContent, StringComparison.Ordinal);
        Assert.Contains("HTTP POST /v1/bridge/ingest -> 200", logContent, StringComparison.Ordinal);
        Assert.Contains("手动刷新入队：AntigravityWeb:default", logContent, StringComparison.Ordinal);
        Assert.Contains("[AntigravityWeb:default]", logContent, StringComparison.Ordinal);
        Assert.Contains("extension/1.5.0", logContent, StringComparison.Ordinal);
        Assert.Contains("trigger=manual", logContent, StringComparison.Ordinal);
        Assert.Contains("status=400", logContent, StringComparison.Ordinal);
        Assert.Contains("400 INVALID_ARGUMENT", logContent, StringComparison.Ordinal);
        Assert.Contains("SAPISIDHASH [redacted]", logContent, StringComparison.Ordinal);
        Assert.Contains("diag=mode=web;retry=1;acct=al***@example.com", logContent, StringComparison.Ordinal);
        Assert.Contains("[quota/capsule]", logContent, StringComparison.Ordinal);

        // 隐私红线：日志全文严禁泄露令牌、配对码、邮箱明文、SAPISIDHASH 签名或非回环 IP。
        Assert.DoesNotContain(token, logContent, StringComparison.Ordinal);
        Assert.DoesNotContain(pairingCode, logContent, StringComparison.Ordinal);
        Assert.DoesNotContain("code=", logContent, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("alice@example.com", logContent, StringComparison.Ordinal);
        Assert.DoesNotContain("1700000000_secret_sig", logContent, StringComparison.Ordinal);
        Assert.DoesNotContain("198.51.100.42", logContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CapsuleService_DebugLog_RecordsRefreshLifecycleAndLogWriteOverload()
    {
        string logDir = Path.Combine(_directory, "capsule-logs");
        string cachePath = Path.Combine(_directory, "capsule-cache.json");
        var log = new Log(logDir, LogLevel.Debug);

        var settings = new AiQuotaSettings { OpenCodeGoEnabled = true };
        var provider = new FakeAiQuotaProvider(
            AiQuotaProviderKind.OpenCodeGo,
            "OpenCode Go")
        {
            Result = new AiQuotaSnapshot
            {
                Provider = AiQuotaProviderKind.OpenCodeGo,
                DisplayName = "OpenCode Go",
                FetchedAt = Now,
                Succeeded = true,
                Windows =
                [
                    new QuotaWindow { Label = "5 小时额度", RemainingPercent = 80 },
                ],
            },
        };

        var service = new AiQuotaCapsuleService(
            settings,
            [provider],
            new JsonFileCache<AiQuotaCacheState>(cachePath, CapsulesJsonContext.Default.AiQuotaCacheState),
            () => Now,
            log: log);

        await service.RefreshAsync(force: false, TestRuntime.Token);
        await service.RefreshAsync(force: false, TestRuntime.Token);

        log.Write(LogLevel.Information, "test/lightweight", "轻量日志写入");

        string[] files = Directory.GetFiles(logDir, "*.log");
        Assert.NotEmpty(files);

        string combined = string.Join(Environment.NewLine, files.Select(File.ReadAllText));
        Assert.Contains("触发刷新任务：scope=All", combined, StringComparison.Ordinal);
        Assert.Contains("开始本轮拉取：scope=All targets=[OpenCodeGo:default]", combined, StringComparison.Ordinal);
        Assert.Contains("单源拉取开始：OpenCodeGo:default", combined, StringComparison.Ordinal);
        Assert.Contains("单源拉取完成：OpenCodeGo:default succeeded=True windows=1", combined, StringComparison.Ordinal);
        Assert.Contains("刷新跳过（未到期）：scope=All", combined, StringComparison.Ordinal);
        Assert.Contains("[test/lightweight] 轻量日志写入", combined, StringComparison.Ordinal);
    }
}
