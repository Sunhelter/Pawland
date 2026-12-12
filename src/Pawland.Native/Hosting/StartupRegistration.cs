using System.Security;
using Microsoft.Win32;
using Windows.ApplicationModel;
using Pawland.Native.Interop;

namespace Pawland.Native.Hosting;

/// <summary>
/// 开机自启动注册状态
/// </summary>
public enum StartupRegistrationState
{
    Disabled = 0,
    Enabled = 1,
    DisabledByUser = 2,
    DisabledByPolicy = 3,
    Unavailable = 4,
}

/// <summary>
/// 开机自启动注册管理
/// </summary>
public sealed class StartupRegistration
{
    public const string DefaultRunSubKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    private readonly string _taskId;
    private readonly string _registryValueName;
    private readonly string _runSubKeyPath;
    private readonly Func<string?> _executablePathProvider;
    private readonly bool? _packagedOverride;

    public StartupRegistration(string taskId, string registryValueName)
        : this(taskId, registryValueName, DefaultRunSubKeyPath, executablePathProvider: null, packagedOverride: null)
    {
    }

    internal StartupRegistration(
        string taskId,
        string registryValueName,
        string runSubKeyPath,
        Func<string?>? executablePathProvider = null,
        bool? packagedOverride = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taskId);
        ArgumentException.ThrowIfNullOrWhiteSpace(registryValueName);
        ArgumentException.ThrowIfNullOrWhiteSpace(runSubKeyPath);

        _taskId = taskId;
        _registryValueName = registryValueName;
        _runSubKeyPath = runSubKeyPath;
        _executablePathProvider = executablePathProvider ?? (static () => Environment.ProcessPath);
        _packagedOverride = packagedOverride;
    }

    /// <summary>
    /// 检测当前进程是否运行于 MSIX 打包环境
    /// </summary>
    public static bool IsPackagedEnvironment()
    {
        uint length = 0;
        int result = HostingInterop.GetCurrentPackageFullName(ref length, IntPtr.Zero);
        return result != HostingInterop.APPMODEL_ERROR_NO_PACKAGE
            && (result == HostingInterop.ERROR_SUCCESS || result == HostingInterop.ERROR_INSUFFICIENT_BUFFER);
    }

    /// <summary>
    /// 格式化写入启动项注册表的带引号命令行路径
    /// </summary>
    public static string? FormatCommandLine(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return null;
        }

        string trimmed = executablePath.Trim().Trim('"').Trim();
        if (trimmed.Length == 0 || trimmed.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
        {
            return null;
        }

        return string.Concat("\"", trimmed, "\"");
    }

    /// <summary>
    /// 查询当前开机自启动状态
    /// </summary>
    public Task<StartupRegistrationState> GetStateAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        return UsePackagedApi()
            ? GetPackagedStateAsync(cancellationToken)
            : Task.FromResult(GetRegistryState());
    }

    /// <summary>
    /// 启用或禁用当前用户的开机自启动
    /// </summary>
    public Task<StartupRegistrationState> SetEnabledAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        return UsePackagedApi()
            ? SetPackagedEnabledAsync(enabled, cancellationToken)
            : Task.FromResult(SetRegistryEnabled(enabled));
    }

    private bool UsePackagedApi() => _packagedOverride ?? IsPackagedEnvironment();

    private async Task<StartupRegistrationState> GetPackagedStateAsync(CancellationToken cancellationToken)
    {
        try
        {
            StartupTask task = await StartupTask.GetAsync(_taskId).AsTask(cancellationToken).ConfigureAwait(false);
            return MapPackagedState(task.State);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return StartupRegistrationState.Unavailable;
        }
    }

    private async Task<StartupRegistrationState> SetPackagedEnabledAsync(bool enabled, CancellationToken cancellationToken)
    {
        try
        {
            StartupTask task = await StartupTask.GetAsync(_taskId).AsTask(cancellationToken).ConfigureAwait(false);

            if (!enabled)
            {
                task.Disable();
                return MapPackagedState(task.State);
            }

            StartupTaskState state = await task.RequestEnableAsync().AsTask(cancellationToken).ConfigureAwait(false);
            return MapPackagedState(state);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return StartupRegistrationState.Unavailable;
        }
    }

    private StartupRegistrationState GetRegistryState()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(_runSubKeyPath, writable: false);
            if (key?.GetValue(_registryValueName) is not string registered || string.IsNullOrWhiteSpace(registered))
            {
                return StartupRegistrationState.Disabled;
            }

            string? expected = FormatCommandLine(_executablePathProvider());
            if (expected is null)
            {
                return StartupRegistrationState.Unavailable;
            }

            return MatchesCommandPath(registered, expected)
                ? StartupRegistrationState.Enabled
                : StartupRegistrationState.Disabled;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return StartupRegistrationState.Unavailable;
        }
    }

    private StartupRegistrationState SetRegistryEnabled(bool enabled)
    {
        try
        {
            if (!enabled)
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(_runSubKeyPath, writable: true);
                key?.DeleteValue(_registryValueName, throwOnMissingValue: false);
                return StartupRegistrationState.Disabled;
            }

            string? commandLine = FormatCommandLine(_executablePathProvider());
            if (commandLine is null)
            {
                return StartupRegistrationState.Unavailable;
            }

            using RegistryKey? runKey = Registry.CurrentUser.CreateSubKey(_runSubKeyPath, writable: true);
            if (runKey is null)
            {
                return StartupRegistrationState.Unavailable;
            }

            runKey.SetValue(_registryValueName, commandLine, RegistryValueKind.String);
            return StartupRegistrationState.Enabled;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return StartupRegistrationState.Unavailable;
        }
    }

    private static bool MatchesCommandPath(string registered, string expected)
    {
        string normalizedRegistered = registered.Trim().Trim('"').Trim();
        string normalizedExpected = expected.Trim().Trim('"').Trim();
        return string.Equals(normalizedRegistered, normalizedExpected, StringComparison.OrdinalIgnoreCase);
    }

    private static StartupRegistrationState MapPackagedState(StartupTaskState state) => state switch
    {
        StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy => StartupRegistrationState.Enabled,
        StartupTaskState.Disabled => StartupRegistrationState.Disabled,
        StartupTaskState.DisabledByUser => StartupRegistrationState.DisabledByUser,
        StartupTaskState.DisabledByPolicy => StartupRegistrationState.DisabledByPolicy,
        _ => StartupRegistrationState.Unavailable,
    };
}
