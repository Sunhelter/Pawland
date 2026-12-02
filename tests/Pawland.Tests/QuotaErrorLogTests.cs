using Pawland.Core.AiQuota;
using Pawland.Core.Capsules;
using Pawland.Core.Security;
using Xunit;

namespace Pawland.Tests;

public sealed class QuotaErrorLogTests : IDisposable
{
    private readonly string _tempDir;

    public QuotaErrorLogTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "pawland-log-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void FormatEntry_IncludesSessionSavedAtAndAge_WhenProvided()
    {
        var savedAt = new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.FromHours(8));
        var failedAt = new DateTimeOffset(2026, 12, 2, 13, 15, 30, TimeSpan.FromHours(8));

        string line = QuotaErrorLog.FormatEntry(
            failedAt,
            AiQuotaProviderKind.AntigravityWeb,
            "staggered",
            "Antigravity 网页会话已失效（HTTP 401）",
            savedAt);

        Assert.Contains("[AntigravityWeb]", line);
        Assert.Contains("trigger=staggered", line);
        Assert.Contains("session_saved_at=2026-12-02T09:00:00.0000000+08:00", line);
        Assert.Contains("session_age=4h15m30s", line);
        Assert.Contains("HTTP 401", line);
    }

    [Fact]
    public void FormatEntry_SanitizesNewlinesAndClampsNegativeAge()
    {
        var savedAt = new DateTimeOffset(2026, 12, 2, 14, 0, 0, TimeSpan.Zero);
        var failedAt = new DateTimeOffset(2026, 12, 2, 13, 0, 0, TimeSpan.Zero);

        string line = QuotaErrorLog.FormatEntry(
            failedAt,
            AiQuotaProviderKind.GeminiWeb,
            "manual-single",
            "第一行\r\n第二行\t第三段",
            savedAt);

        Assert.DoesNotContain('\r', line);
        Assert.DoesNotContain('\n', line);
        Assert.Contains("session_age=0s", line);
        Assert.Contains("第一行 第二行 第三段", line);
    }

    [Fact]
    public void Append_CreatesDirectoryAppendsAndRotatesOnMaxBytes()
    {
        string logPath = Path.Combine(_tempDir, "nested", "quota-errors.log");
        var log = new QuotaErrorLog(logPath, maxBytes: 120);
        var now = new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

        log.Append(now, AiQuotaProviderKind.AntigravityWeb, "staggered", new string('A', 100));
        log.Append(now.AddMinutes(2), AiQuotaProviderKind.AntigravityWeb, "staggered", "second-entry");

        Assert.True(File.Exists(logPath));
        Assert.True(File.Exists(log.BackupFilePath));
        Assert.Contains("second-entry", File.ReadAllText(logPath));
        Assert.Contains(new string('A', 100), File.ReadAllText(log.BackupFilePath));
    }

    [Fact]
    public void SessionMetadata_ReadsSavedAtWithoutExposingSecrets()
    {
        var store = new InMemorySecretStore();
        var savedAt = new DateTimeOffset(2026, 12, 2, 8, 30, 0, TimeSpan.FromHours(8));
        string payload = $$"""
            {
              "cookieHeader": "SID=fake; SAPISID=fake",
              "baseUrl": "https://antigravity.google.com/remote",
              "savedAt": "{{savedAt:O}}"
            }
            """;

        store.WriteString(SecretSlots.AntigravityWebSession, payload);

        DateTimeOffset? actual = AiQuotaSessionMetadata.TryReadSavedAt(store, AiQuotaProviderKind.AntigravityWeb);

        Assert.Equal(savedAt, actual);
        Assert.Null(AiQuotaSessionMetadata.TryReadSavedAt(store, AiQuotaProviderKind.OpenCodeGo));
        Assert.Null(AiQuotaSessionMetadata.TryReadSavedAt(store, AiQuotaProviderKind.DeepSeekWeb));
    }
}
