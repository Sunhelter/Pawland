namespace Pawland.Core.Settings;

/// <summary>
/// 正式版与开发版构建配置档
/// </summary>
public sealed class AppBuildProfile
{
    public const string ReleaseAppFolderName = "Pawland";
    public const string DebugAppFolderName = "Pawland-Dev";

    public const int ReleaseDefaultBridgePort = 19820;
    public const int DebugDefaultBridgePort = 19821;

    public const string ReleaseMutexName = @"Local\Pawland.SingleInstance.Mutex";
    public const string DebugMutexName = @"Local\Pawland.SingleInstance.Mutex.Dev";

    public const string ReleaseActivationEventName = @"Local\Pawland.SingleInstance.Activate";
    public const string DebugActivationEventName = @"Local\Pawland.SingleInstance.Activate.Dev";

    public const string ReleaseStartupId = "Pawland";
    public const string DebugStartupId = "Pawland-Dev";

    public static AppBuildProfile Release { get; } = new(
        isDebug: false,
        ReleaseAppFolderName,
        ReleaseDefaultBridgePort,
        ReleaseMutexName,
        ReleaseActivationEventName,
        ReleaseStartupId,
        ReleaseStartupId);

    public static AppBuildProfile Debug { get; } = new(
        isDebug: true,
        DebugAppFolderName,
        DebugDefaultBridgePort,
        DebugMutexName,
        DebugActivationEventName,
        DebugStartupId,
        DebugStartupId);

    public static AppBuildProfile Current { get; } =
#if DEBUG
        Debug;
#else
        Release;
#endif

    private AppBuildProfile(
        bool isDebug,
        string appFolderName,
        int defaultBridgePort,
        string singleInstanceMutexName,
        string singleInstanceActivationEventName,
        string startupTaskId,
        string startupRegistryValueName)
    {
        IsDebug = isDebug;
        AppFolderName = appFolderName;
        DefaultBridgePort = defaultBridgePort;
        SingleInstanceMutexName = singleInstanceMutexName;
        SingleInstanceActivationEventName = singleInstanceActivationEventName;
        StartupTaskId = startupTaskId;
        StartupRegistryValueName = startupRegistryValueName;
    }

    public bool IsDebug { get; }

    public string AppFolderName { get; }

    public int DefaultBridgePort { get; }

    public string SingleInstanceMutexName { get; }

    public string SingleInstanceActivationEventName { get; }

    public string StartupTaskId { get; }

    public string StartupRegistryValueName { get; }

    public static AppBuildProfile ForBuild(bool isDebug) => isDebug ? Debug : Release;
}
