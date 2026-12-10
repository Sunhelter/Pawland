using System.Globalization;
using Pawland.Core.Diagnostics;

namespace Pawland.Tests;

/// <summary>
/// 日志保留策略的清理口径：期限（天 / 月 / 年）、容量上限、当日文件保护、文件匹配严格性与触发时机。
/// </summary>
/// <remarks>
/// 期限一律以运行机的本机日期为基准，测试里的日期都由 <see cref="Today"/> 相对推算，
/// 因此不依赖具体运行日期，也不会在跨年、闰月时失效。
/// </remarks>
public sealed class LogRetentionTests : IDisposable
{
    private const string FileExtension = ".log";

    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "PawlandTests",
        Guid.NewGuid().ToString("N"));

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);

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
    public void Policy_Default_UsesTwentyMegabytesAndThirtyDays()
    {
        RetentionPolicy policy = RetentionPolicy.Default;

        Assert.Equal(20 * 1024 * 1024L, policy.CapacityBytes);
        Assert.Equal(30, policy.RetentionValue);
        Assert.Equal(LogRetentionUnit.Days, policy.RetentionUnit);
    }

    [Theory]
    [InlineData(2, LogSizeUnit.KB, 2L * 1024)]
    [InlineData(2, LogSizeUnit.MB, 2L * 1024 * 1024)]
    [InlineData(2, LogSizeUnit.GB, 2L * 1024 * 1024 * 1024)]
    public void CapacityBytes_ConvertsWithBase1024(int value, LogSizeUnit unit, long expected)
    {
        var policy = new RetentionPolicy(value, unit, 30, LogRetentionUnit.Days);

        Assert.Equal(expected, policy.CapacityBytes);
    }

    [Fact]
    public void CapacityBytes_ClampsHugeValueWithoutOverflow()
    {
        var policy = new RetentionPolicy(int.MaxValue, LogSizeUnit.GB, 30, LogRetentionUnit.Days);

        // 数值先钳到上限，再换算成字节：结果仍是正数，不会溢出成负数。
        Assert.Equal(RetentionPolicy.MaxSizeValueLimit * 1024L * 1024L * 1024L, policy.CapacityBytes);
    }

    [Fact]
    public void Cleanup_DeletesFilesOlderThanRetentionDays()
    {
        var log = new Log(_directory, LogLevel.Error, new RetentionPolicy(20, LogSizeUnit.MB, 30, LogRetentionUnit.Days));

        DateOnly oldest = Today.AddDays(-40);
        DateOnly beyond = Today.AddDays(-31);
        DateOnly boundary = Today.AddDays(-30);
        DateOnly recent = Today.AddDays(-1);

        CreateLogFile(oldest, 16);
        CreateLogFile(beyond, 16);
        CreateLogFile(boundary, 16);
        CreateLogFile(recent, 16);
        CreateLogFile(Today, 16);

        // 重新赋一次策略即触发一次清理，与设置页改完单位后的即时清理同一条路径。
        log.Policy = log.Policy;

        Assert.False(File.Exists(PathFor(oldest)));
        Assert.False(File.Exists(PathFor(beyond)));
        Assert.True(File.Exists(PathFor(boundary)));
        Assert.True(File.Exists(PathFor(recent)));
        Assert.True(File.Exists(PathFor(Today)));
    }

    [Fact]
    public void Cleanup_WithMonthUnitKeepsCalendarMonthWindow()
    {
        var log = new Log(_directory, LogLevel.Error, new RetentionPolicy(20, LogSizeUnit.MB, 1, LogRetentionUnit.Months));

        DateOnly boundary = Today.AddMonths(-1);
        DateOnly beyond = boundary.AddDays(-1);

        CreateLogFile(boundary, 16);
        CreateLogFile(beyond, 16);

        log.Policy = log.Policy;

        Assert.True(File.Exists(PathFor(boundary)));
        Assert.False(File.Exists(PathFor(beyond)));
    }

    [Fact]
    public void Cleanup_WithYearUnitKeepsCalendarYearWindow()
    {
        var log = new Log(_directory, LogLevel.Error, new RetentionPolicy(20, LogSizeUnit.MB, 1, LogRetentionUnit.Years));

        DateOnly boundary = Today.AddYears(-1);
        DateOnly beyond = boundary.AddDays(-1);

        CreateLogFile(boundary, 16);
        CreateLogFile(beyond, 16);

        log.Policy = log.Policy;

        Assert.True(File.Exists(PathFor(boundary)));
        Assert.False(File.Exists(PathFor(beyond)));
    }

    [Fact]
    public void Cleanup_OnlyTouchesDailyLogFiles()
    {
        var log = new Log(_directory, LogLevel.Error, new RetentionPolicy(20, LogSizeUnit.MB, 1, LogRetentionUnit.Days));

        DateOnly stale = Today.AddDays(-10);
        Directory.CreateDirectory(_directory);

        File.WriteAllBytes(PathFor(stale), new byte[16]);
        File.WriteAllText(Path.Combine(_directory, "notes.txt"), "keep");
        File.WriteAllText(Path.Combine(_directory, "quota-errors.log"), "keep");
        File.WriteAllText(Path.Combine(_directory, "2026123" + FileExtension), "keep");
        File.WriteAllText(Path.Combine(_directory, "20261332" + FileExtension), "keep");
        File.WriteAllText(Path.Combine(_directory, "20261203" + FileExtension + ".txt"), "keep");

        // 取与前一张过期文件不同的相对日期，避免当天恰好是月初时同名冲突。
        DateOnly directoryLikeDate = Today.AddDays(-9);
        Directory.CreateDirectory(PathFor(directoryLikeDate));

        log.Policy = log.Policy;

        Assert.False(File.Exists(PathFor(stale)));
        Assert.True(File.Exists(Path.Combine(_directory, "notes.txt")));
        Assert.True(File.Exists(Path.Combine(_directory, "quota-errors.log")));
        Assert.True(File.Exists(Path.Combine(_directory, "2026123" + FileExtension)));
        Assert.True(File.Exists(Path.Combine(_directory, "20261332" + FileExtension)));
        Assert.True(File.Exists(Path.Combine(_directory, "20261203" + FileExtension + ".txt")));
        Assert.True(Directory.Exists(PathFor(directoryLikeDate)));
    }

    [Fact]
    public void Cleanup_DropsOldestFilesUntilUnderCapacity()
    {
        var policy = new RetentionPolicy(3, LogSizeUnit.KB, 30, LogRetentionUnit.Days);
        var log = new Log(_directory, LogLevel.Error, policy);

        for (int offset = 4; offset >= 0; offset--)
        {
            CreateLogFile(Today.AddDays(-offset), 1024);
        }

        log.Policy = policy;

        Assert.False(File.Exists(PathFor(Today.AddDays(-4))));
        Assert.False(File.Exists(PathFor(Today.AddDays(-3))));
        Assert.True(File.Exists(PathFor(Today.AddDays(-2))));
        Assert.True(File.Exists(PathFor(Today.AddDays(-1))));
        Assert.True(File.Exists(PathFor(Today)));
    }

    [Fact]
    public void Cleanup_KeepsTodayFileWhenOnlyItExceedsCapacity()
    {
        var policy = new RetentionPolicy(1, LogSizeUnit.KB, 30, LogRetentionUnit.Days);
        var log = new Log(_directory, LogLevel.Error, policy);

        CreateLogFile(Today, 8192);

        // 重新赋策略走的是自动清理（期限 + 容量），「立即清理」是另一条删全部文件的路径。
        log.Policy = policy;

        // 只剩当日文件时不再删除，避免丢掉现场，也避免反复删除后又写回的死循环。
        Assert.True(File.Exists(PathFor(Today)));
    }

    [Fact]
    public void Append_TriggersCleanupWhenDayChanges()
    {
        var log = new Log(_directory, LogLevel.Error, new RetentionPolicy(20, LogSizeUnit.MB, 30, LogRetentionUnit.Days));

        DateOnly stale = Today.AddDays(-40);
        CreateLogFile(stale, 16);

        // 用 UTC 偏移写入：文件名仍按换算后的本机日期，清理也以本机日期为准。
        DateTimeOffset tomorrow = DateTimeOffset.UtcNow.AddDays(1);
        log.Write(tomorrow, LogLevel.Error, "retention/test", "跨天写入");

        Assert.False(File.Exists(PathFor(stale)));
        Assert.True(File.Exists(PathFor(DateOnly.FromDateTime(tomorrow.ToLocalTime().DateTime))));
    }

    [Fact]
    public void Append_TriggersCleanupAfterWriteThreshold()
    {
        var log = new Log(_directory, LogLevel.Error, new RetentionPolicy(20, LogSizeUnit.MB, 30, LogRetentionUnit.Days));

        DateOnly stale = Today.AddDays(-40);
        CreateLogFile(stale, 16);

        // 单条上限 512 字符，写够 64 KB 阈值后应顺带清理一次目录。
        string message = new('x', 500);
        for (int i = 0; i < 140; i++)
        {
            log.Write(DateTimeOffset.Now, LogLevel.Error, "retention/test", message);
        }

        Assert.False(File.Exists(PathFor(stale)));
        Assert.True(File.Exists(PathFor(Today)));
    }

    [Fact]
    public void PolicyChange_AppliesImmediately()
    {
        var log = new Log(_directory, LogLevel.Error, new RetentionPolicy(20, LogSizeUnit.MB, 30, LogRetentionUnit.Days));

        DateOnly recent = Today.AddDays(-2);
        CreateLogFile(recent, 16);

        log.Policy = new RetentionPolicy(20, LogSizeUnit.MB, 1, LogRetentionUnit.Days);

        Assert.False(File.Exists(PathFor(recent)));
    }

    [Fact]
    public void CleanupNow_ReportsDeletedCountAndFreedBytes()
    {
        var log = new Log(_directory, LogLevel.Error);

        CreateLogFile(Today.AddDays(-2), 2048);
        CreateLogFile(Today.AddDays(-1), 1024);
        CreateLogFile(Today, 5);
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "notes.txt"), "keep");

        LogCleanupResult result = log.CleanupNow();

        Assert.Equal(3, result.DeletedFiles);
        Assert.Equal(2048 + 1024 + 5, result.FreedBytes);
        Assert.False(File.Exists(PathFor(Today)));
        Assert.True(File.Exists(Path.Combine(_directory, "notes.txt")));
    }

    [Fact]
    public void CleanupNow_WhenDirectoryIsUnavailable_ReturnsEmptyResult()
    {
        Directory.CreateDirectory(_directory);
        string blocker = Path.Combine(_directory, "blocked");
        File.WriteAllText(blocker, "x");

        // 目录位置被同名文件占住：构造与清理都不能抛异常，也不能拖垮写日志的主流程。
        var log = new Log(Path.Combine(blocker, "logs"));

        LogCleanupResult result = log.CleanupNow();

        Assert.False(result.HasDeletedFiles);
        Assert.Equal(0L, result.FreedBytes);
    }

    [Fact]
    public void Cleanup_SkipsFileThatCannotBeDeleted()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "POSIX 允许删除已打开的文件，该用例仅在 Windows 文件锁语义下验证。");
        var log = new Log(_directory, LogLevel.Error, new RetentionPolicy(20, LogSizeUnit.MB, 1, LogRetentionUnit.Days));

        DateOnly stale = Today.AddDays(-10);
        string path = PathFor(stale);
        CreateLogFile(stale, 16);

        // 独占打开模拟「文件被其他进程占用」：清理静默跳过，剩余文件照常保留。
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            LogCleanupResult result = log.CleanupNow();

            Assert.False(result.HasDeletedFiles);
        }

        Assert.True(File.Exists(path));
    }

    [Fact]
    public void DefaultPolicy_FallsBackToDefaultCapacityAndRetention()
    {
        RetentionPolicy policy = default;

        Assert.Equal(RetentionPolicy.Default, policy.Normalized());
        Assert.Equal(RetentionPolicy.Default.CapacityBytes, policy.CapacityBytes);
        Assert.Equal(Today.AddDays(-RetentionPolicy.DefaultRetentionValue), policy.GetCutoffDate(Today));
    }

    [Fact]
    public void NonPositiveValues_FallBackToDefaultCapacityAndRetention()
    {
        var nonPositive = new RetentionPolicy(0, LogSizeUnit.MB, -5, LogRetentionUnit.Days);
        var invalidUnits = new RetentionPolicy(-1, (LogSizeUnit)99, 0, (LogRetentionUnit)99);

        Assert.Equal(RetentionPolicy.Default, nonPositive.Normalized());
        Assert.Equal(RetentionPolicy.Default, invalidUnits.Normalized());
        Assert.Equal(RetentionPolicy.Default.CapacityBytes, nonPositive.CapacityBytes);
        Assert.Equal(Today.AddDays(-RetentionPolicy.DefaultRetentionValue), invalidUnits.GetCutoffDate(Today));
    }

    private static string FileNameFor(DateOnly date)
        => string.Concat(date.ToString("yyyyMMdd", CultureInfo.InvariantCulture), FileExtension);

    private string PathFor(DateOnly date) => Path.Combine(_directory, FileNameFor(date));

    private void CreateLogFile(DateOnly date, int bytes)
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllBytes(PathFor(date), new byte[bytes]);
    }
}
