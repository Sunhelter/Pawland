using Pawland.Core.Diagnostics;

namespace Pawland.Tests;

/// <summary>日志的级别过滤、单行格式、按天分文件与写入失败保护。</summary>
/// <remarks>
/// 时间口径：文件名与行首时间戳都换算成本机时间后取值，因此测试里的时刻一律用本机时区构造，
/// 断言不依赖运行机时区；跨时区一致性另由 <see cref="Write_KeepsFileNameAndLineDateOnSameDay"/> 用固定偏移覆盖。
/// </remarks>
public sealed class LogTests : IDisposable
{
    // 本机时区的 2026-12-03 03:12：文件名与行首日期在 UTC、UTC+8、UTC-8 下都稳定为 2026-12-03。
    private static readonly DateTimeOffset Now = new(new DateTime(2026, 12, 3, 3, 12, 0, DateTimeKind.Local));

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
        log.Write(Now, LogLevel.Error, "scope", new IOException("发生异常"));

        string path = Path.Combine(_directory, "20261203.log");
        string[] lines = File.ReadAllLines(path);
        Assert.Equal(2, lines.Length);
        Assert.Contains("[Warning]", lines[0], StringComparison.Ordinal);
        Assert.Contains("[Error]", lines[1], StringComparison.Ordinal);
        Assert.Contains("System.IO.IOException", lines[1], StringComparison.Ordinal);
    }

    [Fact]
    public void MinimumLevel_CanBeLoweredAtRuntime()
    {
        var log = new Log(_directory, LogLevel.Error);

        log.Write(Now, LogLevel.Warning, "scope", "被过滤");
        log.MinimumLevel = LogLevel.Debug;
        log.Write(Now, LogLevel.Debug, "scope", "放宽后写入");

        string content = File.ReadAllText(Path.Combine(_directory, "20261203.log"));
        Assert.DoesNotContain("被过滤", content, StringComparison.Ordinal);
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

    /// <summary>
    /// 传入任意时区偏移的时刻，文件名日期与行首日期必须落在同一天；只看两者是否一致，不硬编码日期，
    /// 因此在 UTC、UTC+8、UTC-8 等任意系统时区下都成立。
    /// </summary>
    /// <param name="offsetHours">传入时刻的时区偏移（小时）。</param>
    [Theory]
    [InlineData(0)]
    [InlineData(8)]
    [InlineData(-8)]
    [InlineData(14)]
    public void Write_KeepsFileNameAndLineDateOnSameDay(int offsetHours)
    {
        var log = new Log(_directory, LogLevel.Debug);
        DateTimeOffset foreign = new(2026, 12, 3, 3, 12, 0, TimeSpan.FromHours(offsetHours));

        log.Write(foreign, LogLevel.Warning, "scope", "跨时区写入");

        string[] files = Directory.GetFiles(_directory, "*.log");
        string file = Assert.Single(files);
        string line = Assert.Single(File.ReadAllLines(file));

        // 行首形如 2026-12-03T...，取日期段与文件名去掉 .log 后比对。
        Assert.Equal(Path.GetFileNameWithoutExtension(file), line[..10].Replace("-", string.Empty));
    }

    [Fact]
    public void Constructor_WhenDirectoryMissing_DoesNotThrowFirstChanceDirectoryNotFound()
    {
        IReadOnlyList<Exception> thrown = FirstChanceWatcher.Capture<DirectoryNotFoundException>(
            () => _ = new Log(_directory, LogLevel.Error, RetentionPolicy.Default));

        Assert.Empty(thrown);
        Assert.False(Directory.Exists(_directory));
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
