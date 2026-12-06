using Pawland.Core.Weather;

namespace Pawland.Tests;

/// <summary>
/// 和风天气专属 Host 校验与月度请求计数的测试（ADR-0007）。
/// </summary>
public sealed class QWeatherHostAndQuotaTests : IDisposable
{
    private readonly string _directory;
    private readonly string _quotaPath;
    private readonly FakeClock _clock = new();

    public QWeatherHostAndQuotaTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "PawlandTests", Guid.NewGuid().ToString("N"));
        _quotaPath = Path.Combine(_directory, "qweather-quota.json");
    }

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

    [Theory]
    [InlineData("abc123.qweatherapi.com", "abc123.qweatherapi.com")]
    [InlineData("https://abc123.qweatherapi.com", "abc123.qweatherapi.com")]
    [InlineData("  HTTPS://ABC123.QWeatherAPI.com  ", "abc123.qweatherapi.com")]
    [InlineData("dev-api.qweatherapi.com", "dev-api.qweatherapi.com")]
    public void TryNormalize_AcceptsOfficialHosts(string input, string expected)
    {
        Assert.True(QWeatherHostValidator.TryNormalize(input, out string host));
        Assert.Equal(expected, host);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("qweatherapi.com")]
    [InlineData("abc.qweatherapi.com/")]
    [InlineData("abc.qweatherapi.com/v7/weather")]
    [InlineData("abc.qweatherapi.com:443")]
    [InlineData("abc.qweatherapi.com?key=1")]
    [InlineData("abc.qweatherapi.com#frag")]
    [InlineData("user@abc.qweatherapi.com")]
    [InlineData("http://abc.qweatherapi.com")]
    [InlineData("abc.example.com")]
    [InlineData("abc.qweatherapi.com.evil.com")]
    [InlineData("-abc.qweatherapi.com")]
    [InlineData("ab c.qweatherapi.com")]
    [InlineData("abc..qweatherapi.com")]
    [InlineData("中文.qweatherapi.com")]
    public void TryNormalize_RejectsEverythingElse(string? input)
    {
        Assert.False(QWeatherHostValidator.TryNormalize(input, out string host));
        Assert.Equal(string.Empty, host);
    }

    [Fact]
    public void TryNormalize_RejectsOverlongHost()
    {
        string label = new('a', QWeatherHostValidator.MaxLabelLength + 1);

        Assert.False(QWeatherHostValidator.TryNormalize(label + ".qweatherapi.com", out _));
    }

    [Fact]
    public void TryConsume_WritesCountToDisk()
    {
        var tracker = new MonthlyQuotaTracker(_quotaPath, 10, _clock.Read);

        Assert.True(tracker.TryConsume());
        Assert.True(tracker.TryConsume());

        Assert.Equal(2, tracker.ReadState().Count);
        Assert.True(File.Exists(_quotaPath));

        // 新实例重新读盘，确认计数确实落盘而不是只存在内存里。
        Assert.Equal(2, new MonthlyQuotaTracker(_quotaPath, 10, _clock.Read).ReadState().Count);
    }

    [Fact]
    public void TryConsume_AtLimit_ReturnsFalseAndKeepsCount()
    {
        var tracker = new MonthlyQuotaTracker(_quotaPath, 3, _clock.Read);

        Assert.True(tracker.TryConsume());
        Assert.True(tracker.TryConsume());
        Assert.True(tracker.TryConsume());
        Assert.False(tracker.TryConsume());

        Assert.Equal(3, tracker.ReadState().Count);
        Assert.Equal(3, tracker.MonthlyLimit);
    }

    [Fact]
    public void ReadState_WhenStoredMonthIsOlder_ResetsToZero()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(_quotaPath, """{ "year": 2026, "month": 11, "count": 42 }""");
        var tracker = new MonthlyQuotaTracker(_quotaPath, 100, _clock.Read);

        MonthlyQuotaState state = tracker.ReadState();

        Assert.Equal(0, state.Count);
        Assert.Equal(_clock.Now.Year, state.Year);
        Assert.Equal(_clock.Now.Month, state.Month);
    }

    [Fact]
    public void TryConsume_AcrossMonths_AllowsRequestsAgain()
    {
        var tracker = new MonthlyQuotaTracker(_quotaPath, 1, _clock.Read);
        Assert.True(tracker.TryConsume());
        Assert.False(tracker.TryConsume());

        _clock.Advance(TimeSpan.FromDays(31));

        Assert.True(tracker.TryConsume());
        Assert.Equal(1, tracker.ReadState().Count);
    }

    [Fact]
    public void ReadState_WhenFileCorrupt_StartsFromZero()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(_quotaPath, "{ not json");
        var tracker = new MonthlyQuotaTracker(_quotaPath, 10, _clock.Read);

        Assert.Equal(0, tracker.ReadState().Count);
        Assert.True(tracker.TryConsume());
        Assert.Equal(1, tracker.ReadState().Count);
    }

    [Fact]
    public void TryConsume_WhenStorageIsUnwritable_ReturnsFalse()
    {
        Directory.CreateDirectory(_directory);
        string blocker = Path.Combine(_directory, "blocked");
        File.WriteAllText(blocker, "x");

        // 父路径是一个文件，创建目录必然失败：此时应拒绝请求而不是放行。
        var tracker = new MonthlyQuotaTracker(Path.Combine(blocker, "quota.json"), 10, _clock.Read);

        Assert.False(tracker.TryConsume());
    }

    [Fact]
    public void TryConsume_WhenStateFileIsLocked_RefusesWithoutResettingCount()
    {
        var tracker = new MonthlyQuotaTracker(_quotaPath, 10, _clock.Read);
        Assert.True(tracker.TryConsume());

        using (new FileStream(_quotaPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            // 计数文件被临时占用时不能当作「当月 0 次」继续放行，否则会把累计数冲成 1。
            Assert.False(tracker.TryConsume());
        }

        Assert.True(tracker.TryConsume());
        Assert.Equal(2, tracker.ReadState().Count);
    }

    [Fact]
    public void TryConsume_UnderConcurrency_NeverExceedsLimit()
    {
        const int limit = 10;
        var tracker = new MonthlyQuotaTracker(_quotaPath, limit, _clock.Read);
        int granted = 0;

        Parallel.For(0, 50, _ =>
        {
            if (tracker.TryConsume())
            {
                Interlocked.Increment(ref granted);
            }
        });

        Assert.Equal(limit, granted);
        Assert.Equal(limit, tracker.ReadState().Count);
    }

    [Fact]
    public void Constructor_RejectsInvalidArguments()
    {
        Assert.Throws<ArgumentException>(() => new MonthlyQuotaTracker(" ", 10));
        Assert.Throws<ArgumentNullException>(() => new MonthlyQuotaTracker(null!, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MonthlyQuotaTracker(_quotaPath, 0));
    }
}
