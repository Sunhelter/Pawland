using Pawland.Core.Diagnostics;

namespace Pawland.Tests;

/// <summary>日志的级别过滤、单行格式、按天分文件与写失败兜底。</summary>
public sealed class LogTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 3, 12, 0, TimeSpan.FromHours(8));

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
            // 临时目录清理失败不影响结论。
        }
    }

    [Fact]
    public void FormatEntry_IsSingleLineAndKeepsLevelAndScope()
    {
        string line = Log.FormatEntry(Now, LogLevel.Warning, "settings/save", "磁盘已满\r\n请清理空间");

        Assert.DoesNotContain("\r", line, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", line, StringComparison.Ordinal);
        Assert.Contains("[Warning]", line, StringComparison.Ordinal);
        Assert.Contains("[settings/save]", line, StringComparison.Ordinal);
        Assert.Contains("磁盘已满 请清理空间", line, StringComparison.Ordinal);
        Assert.StartsWith("2026-12-03T03:12:00", line, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_BelowMinimumLevel_IsDropped()
    {
        var log = new Log(_directory, LogLevel.Warning);

        log.Write(Now, LogLevel.Debug, "scope", "调试细节");
        log.Write(Now, LogLevel.Information, "scope", "信息");
        log.Write(Now, LogLevel.Warning, "scope", "单源采集失败");
        log.Write(Now, LogLevel.Error, "scope", new IOException("抛了"));

        string path = Path.Combine(_directory, "20261203.log");
        string[] lines = File.ReadAllLines(path);
        Assert.Equal(2, lines.Length);
        Assert.Contains("[Warning]", lines[0], StringComparison.Ordinal);
        Assert.Contains("[Error]", lines[1], StringComparison.Ordinal);
        Assert.Contains("System.IO.IOException", lines[1], StringComparison.Ordinal);
    }

    [Fact]
    public void MinimumLevel_CanBeRaisedAtRuntime()
    {
        var log = new Log(_directory, LogLevel.Error);

        log.Write(Now, LogLevel.Warning, "scope", "先被丢掉");
        log.MinimumLevel = LogLevel.Debug;
        log.Write(Now, LogLevel.Debug, "scope", "放宽后写入");

        string content = File.ReadAllText(Path.Combine(_directory, "20261203.log"));
        Assert.DoesNotContain("先被丢掉", content, StringComparison.Ordinal);
        Assert.Contains("[Debug]", content, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_ArchivesOneFilePerDay()
    {
        var log = new Log(_directory, LogLevel.Debug);
        DateTimeOffset nextDay = Now.AddDays(1);

        log.Write(Now, LogLevel.Warning, "scope", "第一天的记录");
        log.Write(nextDay, LogLevel.Warning, "scope", "第二天的记录");

        string first = Path.Combine(_directory, "20261203.log");
        string second = Path.Combine(_directory, "20261204.log");

        Assert.True(File.Exists(first));
        Assert.True(File.Exists(second));
        Assert.Contains("第一天的记录", File.ReadAllText(first), StringComparison.Ordinal);
        Assert.DoesNotContain("第二天的记录", File.ReadAllText(first), StringComparison.Ordinal);
        Assert.Contains("第二天的记录", File.ReadAllText(second), StringComparison.Ordinal);
    }

    [Fact]
    public void Write_SwallowsDiskFailures()
    {
        Directory.CreateDirectory(_directory);
        string blocker = Path.Combine(_directory, "blocked");
        File.WriteAllText(blocker, "x");

        var log = new Log(Path.Combine(blocker, "logs"));

        log.Write(Now, LogLevel.Error, "settings/save", new IOException("磁盘错误"));
    }
}
