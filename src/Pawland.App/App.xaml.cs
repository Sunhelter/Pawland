using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Pawland.App.Capsules;
using Pawland.App.SettingsUi;
using Pawland.App.Shell;
using Pawland.App.Tray;
using Pawland.Core.Diagnostics;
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

        // 胶囊服务与协调器由 App 持有：Phase 2C 的设置窗口复用同一组实例，不重复建 HttpClient 与凭据存储。
        _capsuleComposition = new CapsuleComposition(_settings);
        _capsuleCoordinator = new CapsuleCoordinator(_settings, _capsuleComposition, Dispatcher);

        // 界面线程、后台任务与进程级兜底异常都落日志，避免出现「VS 里有异常、日志里没有」。
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;

        _tray = new TrayIconHost(Path.Combine(AppContext.BaseDirectory, "Assets", "pawland.ico"));
        _tray.TogglePetRequested += OnTogglePetRequested;
        _tray.OpenSettingsRequested += OnOpenSettingsRequested;
        _tray.PairScriptRequested += OnPairScriptRequested;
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

    /// <summary>进程级兜底异常：只尽力写一条日志。</summary>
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
            // 设置会话复用宿主已装配的胶囊组合根与调度器：不重复建 HttpClient、凭据存储与浏览器定位器。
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

    /// <summary>
    /// 临时联调入口（ADR-0008 PR 2 实机联调用）：签发一次性配对码并用默认浏览器打开配对页。
    /// 设置页的正式入口落地后删除。
    /// </summary>
    /// <param name="sender">托盘图标宿主。</param>
    /// <param name="e">事件参数。</param>
    private void OnPairScriptRequested(object? sender, EventArgs e)
    {
        Log? log = _capsuleComposition?.Diagnostics;
        log?.Write(DateTimeOffset.Now, LogLevel.Information, "quota/bridge", "托盘菜单触发配对：正在签发一次性配对码。");

        Uri? uri = _capsuleCoordinator?.IssueBridgePairingUri();
        if (uri is null)
        {
            log?.Write(DateTimeOffset.Now, LogLevel.Warning, "quota/bridge", "托盘菜单配对失败：本地桥接服务未运行，无法签发配对码。");
            MessageBox.Show(
                "本地桥接服务未运行，暂时无法配对。请查看日志里 quota/bridge 的绑定失败原因。",
                "Pawland",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        // 配对码是一次性凭据：日志只记终点与端口，不落码本身。
        log?.Write(
            DateTimeOffset.Now,
            LogLevel.Information,
            "quota/bridge",
            string.Concat("已签发配对码，配对页：", uri.GetLeftPart(UriPartial.Path), "（查询串含一次性配对码，不写日志）"));

        try
        {
            using Process? process = Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            log?.Write(
                DateTimeOffset.Now,
                LogLevel.Information,
                "quota/bridge",
                process is null ? "默认浏览器启动返回空句柄，配对页可能未打开。" : "已把配对页交给默认浏览器打开。");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            log?.Write(DateTimeOffset.Now, LogLevel.Warning, "quota/bridge", string.Concat("打开配对页失败：", ex.Message));
        }
    }

    /// <summary>构造默认存储。经工厂返回契约类型，替换实现时不用改调用方。</summary>
    [SuppressMessage("Performance", "CA1859:Use concrete types when possible for improved performance", Justification = "组合根有意按 ISettingsStore 取用，保留替换实现与测试替身的接缝。")]
    private static ISettingsStore CreateSettingsStore() => new JsonSettingsStore(PawlandPaths.SettingsFile);
}
