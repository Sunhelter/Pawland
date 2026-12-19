using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Pawland.App.Capsules;
using Pawland.App.Diagnostics;
using Pawland.App.SettingsUi;
using Pawland.App.Shell;
using Pawland.App.Tray;
using Pawland.Core.Diagnostics;
using Pawland.Core.Location;
using Pawland.Core.Settings;
using Pawland.Native.Hosting;
using Pawland.Native.Windowing;

namespace Pawland.App;

/// <summary>
/// 应用入口与组合根
/// </summary>
[SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "App 生命周期与进程一致，托盘、胶囊容器与协调器在 OnExit 中释放。")]
public partial class App : Application
{
    private SettingsWindow? _settingsWindow;
    private TrayIconHost? _tray;
    private AppShellController? _shell;
    private CapsuleComposition? _capsuleComposition;
    private CapsuleCoordinator? _capsuleCoordinator;
    private ISettingsStore? _settingsStore;
    private PawlandStorageLocator? _storageLocator;
    private SingleInstanceGuard? _singleInstance;
    private PawlandSettings _settings = PawlandSettings.CreateDefault();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        AppBuildProfile profile = AppBuildProfile.Current;
        _singleInstance = SingleInstanceGuard.Acquire(
            profile.SingleInstanceMutexName,
            profile.SingleInstanceActivationEventName);

        if (!_singleInstance.IsPrimaryInstance)
        {
            _singleInstance.Dispose();
            _singleInstance = null;
            Shutdown();
            return;
        }

        _singleInstance.ActivationRequested += OnActivationRequested;

        if (PackageEnvironment.TryGetPackagedRoamingDirectory(profile.AppFolderName) is { } packagedDefaultDir)
        {
            PawlandPaths.ConfigureDefaultSettingsDirectory(packagedDefaultDir);
        }

        _storageLocator = CreateStorageLocator();
        StorageLocationResolution storageResolution = _storageLocator.Resolve();
        PawlandPaths.ConfigureSettingsDirectory(storageResolution.ActiveDirectory);

        // 配置读取失败时回退默认值，启动流程不中断。
        _settingsStore = CreateSettingsStore();
        _settings = _settingsStore.Load();

        WindowMaterial.ApplyTheme(_settings.ThemeMode);

        // 由 App 持有，设置窗口复用同一组实例。
        _capsuleComposition = new CapsuleComposition(_settings, PersistCurrentPlace, PersistSettings);
        UiInteractionLogger.Attach(_capsuleComposition.Diagnostics);
        FocusVisualSuppressor.Attach();
        _capsuleCoordinator = new CapsuleCoordinator(_settings, _capsuleComposition, Dispatcher);

        // 三条异常路径统一写日志。
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;

        _tray = new TrayIconHost(Path.Combine(AppContext.BaseDirectory, "Assets", "pawland.ico"));
        _tray.OpenSettingsRequested += OnOpenSettingsRequested;
        _tray.ExitRequested += OnExitRequested;
        _tray.Show();

        _shell = new AppShellController(_settings, _settingsStore, _capsuleCoordinator);
        _shell.PlacementChanged += (_, _) => _settingsWindow?.UpdateIslandPlacement();
        _shell.OpenSettingsRequested += OnShellOpenSettingsRequested;

        // 恢复上次的定位与位置。
        _shell.Start();
        OpenSettings();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_singleInstance is not null)
        {
            _singleInstance.ActivationRequested -= OnActivationRequested;
        }

        _shell?.Save();
        _shell?.Dispose();
        _capsuleCoordinator?.Dispose();
        _capsuleComposition?.Dispose();
        _tray?.Dispose();

        _singleInstance?.Dispose();
        _singleInstance = null;

        base.OnExit(e);
    }

    // 先写日志，再交给默认处理。
    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        => _capsuleComposition?.Diagnostics.Write(DateTimeOffset.Now, LogLevel.Error, "app/dispatcher", e.Exception);

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        _capsuleComposition?.Diagnostics.Write(DateTimeOffset.Now, LogLevel.Error, "app/task", e.Exception);

        // 标记为已观察，避免再次上抛。
        e.SetObserved();
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception exception)
        {
            _capsuleComposition?.Diagnostics.Write(DateTimeOffset.Now, LogLevel.Error, "app/domain", exception);
        }
    }

    private void OnOpenSettingsRequested(object? sender, EventArgs e) => OpenSettings();

    private void OnShellOpenSettingsRequested(object? sender, SettingsSection section) => OpenSettings(section);

    private void OpenSettings(SettingsSection? section = null)
    {
        if (_settingsWindow is null)
        {
            // 复用宿主已装配的服务实例。
            var session = new SettingsSession(
                _settings,
                _settingsStore,
                _settingsStore?.FilePath,
                _capsuleComposition,
                _capsuleCoordinator,
                ApplySettingsFromSession,
                _storageLocator,
                TryRestartApplication);

            _settingsWindow = new SettingsWindow(session);
            _settingsWindow.Closed += (_, _) =>
            {
                _settingsWindow = null;
                if (_tray is null)
                {
                    Shutdown();
                }
            };
        }

        if (section is SettingsSection target)
        {
            _settingsWindow.NavigateTo(target);
        }

        if (_settingsWindow.WindowState == WindowState.Minimized)
        {
            _settingsWindow.WindowState = WindowState.Normal;
        }

        _settingsWindow.Show();
        _settingsWindow.Activate();
        WindowHost.TryBringToFront(new WindowInteropHelper(_settingsWindow).Handle);
    }

    private void OnActivationRequested(object? sender, EventArgs e)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            return;
        }

        Dispatcher.BeginInvoke(() =>
        {
            if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
            {
                OpenSettings();
            }
        });
    }

    private void ApplySettingsFromSession()
    {
        if (_settingsWindow is { } settingsWindow)
        {
            settingsWindow.PreserveScrollOffset(() => WindowMaterial.ApplyTheme(_settings.ThemeMode));
        }
        else
        {
            WindowMaterial.ApplyTheme(_settings.ThemeMode);
        }

        _shell?.ApplySettings();
    }

    private void OnExitRequested(object? sender, EventArgs e)
    {
        _settingsWindow?.Close();
        Shutdown();
    }

    [SuppressMessage("Performance", "CA1859:Use concrete types when possible for improved performance", Justification = "组合根有意按 ISettingsStore 取用，保留替换实现与测试替身的接缝。")]
    private static ISettingsStore CreateSettingsStore() => new JsonSettingsStore(PawlandPaths.SettingsFile);

    private static PawlandStorageLocator CreateStorageLocator() => new(
        PawlandPaths.DefaultSettingsDirectory,
        AppContext.BaseDirectory,
        StartupRegistration.IsPackagedEnvironment());

    private string? TryRestartApplication()
    {
        string? processPath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(processPath) || !File.Exists(processPath))
        {
            return "无法自动重启，请手动退出后重新启动 Pawland。";
        }

        if (_singleInstance is not null)
        {
            _singleInstance.ActivationRequested -= OnActivationRequested;
        }

        _shell?.Save();
        _shell?.Dispose();
        _shell = null;

        _capsuleCoordinator?.DisposeSynchronously();
        _capsuleCoordinator = null;

        _capsuleComposition?.Dispose();
        _capsuleComposition = null;

        _tray?.Dispose();
        _tray = null;

        _singleInstance?.Dispose();
        _singleInstance = null;

        try
        {
            var startInfo = new ProcessStartInfo(processPath)
            {
                UseShellExecute = false,
                WorkingDirectory = AppContext.BaseDirectory,
            };

            using Process? started = Process.Start(startInfo);
            if (started is null)
            {
                return "无法自动重启，请手动退出后重新启动 Pawland。";
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException
            or IOException or NotSupportedException)
        {
            return "无法自动重启，请手动退出后重新启动 Pawland。";
        }

        _settingsWindow?.Close();
        Shutdown();
        return null;
    }

    // 后台线程写入，切回界面线程写盘。
    private void PersistCurrentPlace(LocationPlace place, PlaceOrigin origin, DateTimeOffset? resolvedAt)
    {
        void Apply()
        {
            _settings.Island.Weather.ApplyPlace(place, origin, resolvedAt);
            _capsuleComposition?.Diagnostics.Write(
                DateTimeOffset.Now,
                LogLevel.Information,
                "location/place",
                string.Concat("当前城市：", place.FullName, "（", DescribeOrigin(origin), "）"));

            SaveSettingsToStore("location/persist");
        }

        if (Dispatcher.CheckAccess())
        {
            Apply();
        }
        else if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
        {
            Dispatcher.BeginInvoke(new Action(Apply));
        }
    }

    // 在界面线程原子写回当前配置，供桥接账号同步等后台路径持久化。
    private void PersistSettings()
    {
        void Save() => SaveSettingsToStore("settings/persist");

        if (Dispatcher.CheckAccess())
        {
            Save();
            return;
        }

        if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
        {
            try
            {
                Dispatcher.Invoke(Save);
            }
            catch (OperationCanceledException)
            {
                // 进程退出期间的正常取消。
            }
        }
    }

    private void SaveSettingsToStore(string logScope)
    {
        try
        {
            _settingsStore?.Save(_settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 写盘失败只影响下次启动。
            _capsuleComposition?.Diagnostics.Write(DateTimeOffset.Now, LogLevel.Warning, logScope, ex);
        }
    }

    private static string DescribeOrigin(PlaceOrigin origin) => origin switch
    {
        PlaceOrigin.Auto => "自动定位",
        PlaceOrigin.Manual => "手动选择",
        _ => "未确定",
    };
}
