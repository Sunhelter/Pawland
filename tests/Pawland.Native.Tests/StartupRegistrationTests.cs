using Microsoft.Win32;
using Pawland.Native.Hosting;

namespace Pawland.Native.Tests;

/// <summary>
/// 开机自启动注册表的命令行格式化、启用/查询/关闭/路径变更更新与清理验证。
/// </summary>
public sealed class StartupRegistrationTests : IDisposable
{
    private const string ValueName = "PawlandTest";

    private readonly string _testRootSubKey;
    private readonly string _runSubKeyPath;

    public StartupRegistrationTests()
    {
        _testRootSubKey = $@"Software\PawlandTests\{Guid.NewGuid():N}";
        _runSubKeyPath = $@"{_testRootSubKey}\Run";
    }

    public void Dispose()
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(_testRootSubKey, throwOnMissingSubKey: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 临时测试注册表键清理失败不影响测试结论。
        }
    }

    [Theory]
    [InlineData(@"C:\Pawland\Pawland.exe", "\"C:\\Pawland\\Pawland.exe\"")]
    [InlineData(@"C:\Program Files\Pawland App\Pawland.exe", "\"C:\\Program Files\\Pawland App\\Pawland.exe\"")]
    [InlineData("  \"D:\\Portable Tools\\Pawland.exe\"  ", "\"D:\\Portable Tools\\Pawland.exe\"")]
    public void FormatCommandLine_QuotesValidPathsAndHandlesSpaces(string input, string expected)
    {
        Assert.Equal(expected, StartupRegistration.FormatCommandLine(input));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\"\"")]
    [InlineData("C:\\Bad|Path\\Pawland.exe")]
    public void FormatCommandLine_RejectsBlankOrInvalidPaths(string? input)
    {
        Assert.Null(StartupRegistration.FormatCommandLine(input));
    }

    [Fact]
    public async Task RegistryLifecycle_EnableQueryUpdatePathDisableAndRepeatedDisable_BehaveConsistently()
    {
        string currentPath = @"C:\Portable V1\Pawland.exe";
        var registration = new StartupRegistration(
            "PawlandTestTask",
            ValueName,
            _runSubKeyPath,
            () => currentPath,
            packagedOverride: false);

        CancellationToken token = TestContext.Current.CancellationToken;

        Assert.Equal(StartupRegistrationState.Disabled, await registration.GetStateAsync(token));

        Assert.Equal(StartupRegistrationState.Enabled, await registration.SetEnabledAsync(true, token));
        Assert.Equal(StartupRegistrationState.Enabled, await registration.GetStateAsync(token));
        Assert.Equal("\"C:\\Portable V1\\Pawland.exe\"", ReadRegisteredValue());

        // 便携目录移动后，原路径与当前路径不一致，重新启用应覆盖为新路径。
        currentPath = @"D:\Portable V2\Pawland.exe";
        Assert.Equal(StartupRegistrationState.Disabled, await registration.GetStateAsync(token));
        Assert.Equal(StartupRegistrationState.Enabled, await registration.SetEnabledAsync(true, token));
        Assert.Equal(StartupRegistrationState.Enabled, await registration.GetStateAsync(token));
        Assert.Equal("\"D:\\Portable V2\\Pawland.exe\"", ReadRegisteredValue());

        // 关闭及重复关闭均保持幂等并移除注册表项。
        Assert.Equal(StartupRegistrationState.Disabled, await registration.SetEnabledAsync(false, token));
        Assert.Null(ReadRegisteredValue());
        Assert.Equal(StartupRegistrationState.Disabled, await registration.SetEnabledAsync(false, token));
        Assert.Equal(StartupRegistrationState.Disabled, await registration.GetStateAsync(token));
    }

    [Fact]
    public async Task SetEnabledAsync_WhenExecutablePathMissing_ReturnsUnavailable()
    {
        var registration = new StartupRegistration(
            "PawlandTestTask",
            ValueName,
            _runSubKeyPath,
            static () => null,
            packagedOverride: false);

        CancellationToken token = TestContext.Current.CancellationToken;

        Assert.Equal(StartupRegistrationState.Disabled, await registration.GetStateAsync(token));
        Assert.Equal(StartupRegistrationState.Unavailable, await registration.SetEnabledAsync(true, token));
        Assert.Null(ReadRegisteredValue());
    }

    [Fact]
    public void IsPackagedEnvironment_InTestHost_ReturnsFalse()
    {
        Assert.False(StartupRegistration.IsPackagedEnvironment());
    }

    private string? ReadRegisteredValue()
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(_runSubKeyPath, writable: false);
        return key?.GetValue(ValueName) as string;
    }
}
