using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Pawland.App.Capsules;
using Pawland.App.SettingsUi;
using Pawland.App.Shell;
using Pawland.App.Tray;
using Pawland.Core.Diagnostics;
using Pawland.Core.Location;
using Pawland.Core.Settings;

namespace Pawland.App;

/// <summary>
/// 应用入口与组合根：持有托盘图标、信息胶囊容器与调度器、设置窗口与灵动岛协调器，负责它们的生命周期编排。
/// 退出由托盘菜单触发（ADR-0004、ADR-0005）；对外可见的形态与位置由
/// <see cref="AppShellController"/> 统一管理（ADR-0002）；胶囊服务由
/// <see cref="CapsuleComposition"/> 装配、<see cref="CapsuleCoordinator"/> 调度（ADR-0007）。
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
    private PawlandSettings _settings = PawlandSettings.CreateDefault();

    /// <inheritdoc />
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 额度三档语义色独立于系统强调色，这里按当前系统深浅色先装载对应的那一份。
        QuotaTonePalette.SyncWithSystem();

        // 配置读取失败时存储会回退默认值，启动流程不因配置文件异常中断。
        _settingsStore = CreateSettingsStore();
        _settings = _settingsStore.Load();

        // 胶囊服务与协调器由 App 持有，供设置窗口复用，避免重复创建 HttpClient 与安全存储实例。
        _capsuleComposition = new CapsuleComposition(_settings, PersistCurrentPlace);
        _capsuleCoordinator = new CapsuleCoordinator(_settings, _capsuleComposition, Dispatcher);

        // 界面线程、后台任务与进程级未捕获异常均写入日志，便于定位未显示在界面上的异常。
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;

        _tray = new TrayIconHost(Path.Combine(AppContext.BaseDirectory, "Assets", "pawland.ico"));
        _tray.TogglePetRequested += OnTogglePetRequested;
        _tray.OpenSettingsRequested += OnOpenSettingsRequested;
        _tray.ExitRequested += OnExitRequested;
        _tray.Show();

        _shell = new AppShellController(_settings, _settingsStore, _capsuleCoordinator);
        _shell.PetVisibilityChanged += OnPetVisibilityChanged;

        // 恢复上次的形态与位置：小猫落在右下角或记忆位置，岛态则直接显示胶囊。
        _shell.Start();
        _tray.UpdatePetVisibility(_shell.IsPetVisible);
    }

    /// <inheritdoc />
    protected override void OnExit(ExitEventArgs e)
    {
        _shell?.Save();
        _shell?.Dispose();
        _capsuleCoordinator?.Dispose();
        _capsuleComposition?.Dispose();
        _tray?.Dispose();

        base.OnExit(e);
    }

    private void OnTogglePetRequested(object? sender, EventArgs e) => _shell?.SetPetVisible(!(_shell?.IsPetVisible ?? false));

    /// <summary>界面线程上未处理的异常：先落日志，再交给默认处理（进程随后退出）。</summary>
    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        => _capsuleComposition?.Diagnostics.Write(DateTimeOffset.Now, LogLevel.Error, "app/dispatcher", e.Exception);

    /// <summary>未被观察的任务异常：记录后标记为已观察，避免影响进程。</summary>
    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        _capsuleComposition?.Diagnostics.Write(DateTimeOffset.Now, LogLevel.Error, "app/task", e.Exception);
        e.SetObserved();
    }

    /// <summary>进程级未捕获异常回调，尽力写入错误日志。</summary>
    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception exception)
        {
            _capsuleComposition?.Diagnostics.Write(DateTimeOffset.Now, LogLevel.Error, "app/domain", exception);
        }
    }

    private void OnPetVisibilityChanged(object? sender, EventArgs e)
    {
        bool visible = _shell?.IsPetVisible ?? false;

        _tray?.UpdatePetVisibility(visible);
        _settingsWindow?.UpdatePetState(visible);
    }

    private void OnOpenSettingsRequested(object? sender, EventArgs e)
    {
        if (_settingsWindow is null)
        {
            // 设置会话复用宿主已装配的胶囊组合根与调度器：不重复建 HttpClient 与凭据存储。
            var session = new SettingsSession(
                _settings,
                _settingsStore,
                _settingsStore?.FilePath,
                _capsuleComposition,
                _capsuleCoordinator,
                () => _shell?.ApplySettings(),
                () => _shell?.IsPetVisible ?? _settings.Pet.Visible,
                visible => _shell?.SetPetVisible(visible));

            _settingsWindow = new SettingsWindow(session);
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        }

        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    private void OnExitRequested(object? sender, EventArgs e)
    {
        _settingsWindow?.Close();
        Shutdown();
    }

    /// <summary>构造默认存储。经工厂返回契约类型，替换实现时不用改调用方。</summary>
    [SuppressMessage("Performance", "CA1859:Use concrete types when possible for improved performance", Justification = "组合根有意按 ISettingsStore 取用，保留替换实现与测试替身的接缝。")]
    private static ISettingsStore CreateSettingsStore() => new JsonSettingsStore(PawlandPaths.SettingsFile);

    /// <summary>把当前城市写回配置。</summary>
    /// <param name="place">当前城市。</param>
    /// <param name="origin">确定来源。</param>
    /// <param name="resolvedAt">确定时刻；<see langword="null"/> 表示该自动定位结果已失效。</param>
    /// <remarks>自动探测在后台线程写入，这里切回界面线程再写盘，避免与设置页的保存互相覆盖。</remarks>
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

            try
            {
                _settingsStore?.Save(_settings);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 写盘失败只影响下次启动的恢复值，本次会话仍以内存中的城市为准。
                _capsuleComposition?.Diagnostics.Write(DateTimeOffset.Now, LogLevel.Warning, "location/persist", ex);
            }
        }

        if (Dispatcher.CheckAccess())
        {
            Apply();
        }
        else
        {
            Dispatcher.BeginInvoke(new Action(Apply));
        }
    }

    /// <summary>把城市来源转成日志用的短标签。</summary>
    /// <param name="origin">城市来源。</param>
    /// <returns>中文短标签。</returns>
    private static string DescribeOrigin(PlaceOrigin origin) => origin switch
    {
        PlaceOrigin.Auto => "自动定位",
        PlaceOrigin.Manual => "手动选择",
        _ => "未确定",
    };
}
