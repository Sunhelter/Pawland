using Pawland.Core.Settings;

namespace Pawland.Tests;

/// <summary>
/// 正式版与开发版构建配置档隔离性测试：目录名、默认端口与单实例同步对象名校验。
/// </summary>
[Collection("PawlandPaths")]
public sealed class AppBuildProfileTests
{
    [Fact]
    public void ReleaseAndDebugProfiles_AreCompletelyIsolated()
    {
        AppBuildProfile release = AppBuildProfile.Release;
        AppBuildProfile debug = AppBuildProfile.Debug;

        Assert.False(release.IsDebug);
        Assert.True(debug.IsDebug);

        Assert.Equal("Pawland", release.AppFolderName);
        Assert.Equal("Pawland-Dev", debug.AppFolderName);
        Assert.NotEqual(release.AppFolderName, debug.AppFolderName);

        Assert.Equal(19820, release.DefaultBridgePort);
        Assert.Equal(19821, debug.DefaultBridgePort);
        Assert.NotEqual(release.DefaultBridgePort, debug.DefaultBridgePort);

        Assert.StartsWith(@"Local\", release.SingleInstanceMutexName, StringComparison.Ordinal);
        Assert.StartsWith(@"Local\", debug.SingleInstanceMutexName, StringComparison.Ordinal);
        Assert.NotEqual(release.SingleInstanceMutexName, debug.SingleInstanceMutexName);

        Assert.StartsWith(@"Local\", release.SingleInstanceActivationEventName, StringComparison.Ordinal);
        Assert.StartsWith(@"Local\", debug.SingleInstanceActivationEventName, StringComparison.Ordinal);
        Assert.NotEqual(release.SingleInstanceActivationEventName, debug.SingleInstanceActivationEventName);

        Assert.Equal("Pawland", release.StartupTaskId);
        Assert.Equal("Pawland-Dev", debug.StartupTaskId);
        Assert.NotEqual(release.StartupTaskId, debug.StartupTaskId);

        Assert.Equal("Pawland", release.StartupRegistryValueName);
        Assert.Equal("Pawland-Dev", debug.StartupRegistryValueName);
        Assert.NotEqual(release.StartupRegistryValueName, debug.StartupRegistryValueName);
    }

    [Fact]
    public void ForBuild_ReturnsExpectedSingletonProfile()
    {
        Assert.Same(AppBuildProfile.Release, AppBuildProfile.ForBuild(isDebug: false));
        Assert.Same(AppBuildProfile.Debug, AppBuildProfile.ForBuild(isDebug: true));
    }

    [Fact]
    public void CurrentProfile_MatchesBuildConfigurationAndFeedsPathsAndBridgePort()
    {
#if DEBUG
        AppBuildProfile expected = AppBuildProfile.Debug;
#else
        AppBuildProfile expected = AppBuildProfile.Release;
#endif

        Assert.Same(expected, AppBuildProfile.Current);
        Assert.Equal(expected.AppFolderName, PawlandPaths.AppFolderName);
        Assert.Equal(expected.DefaultBridgePort, AiQuotaSettings.DefaultBridgePort);
        Assert.Equal(expected.DefaultBridgePort, PawlandSettings.CreateDefault().Island.AiQuota.BridgePort);
    }
}
