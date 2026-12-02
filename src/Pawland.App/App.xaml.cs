using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Windows;
using Pawland.App.Capsules;
using Pawland.App.Shell;
using Pawland.App.Tray;
using Pawland.Core.Settings;
using Pawland.Native.Security;

namespace Pawland.App;

/// <summary>
/// 应用入口与组合根：持有托盘图标、设置窗口、灵动岛/小猫协调器与胶囊轮询宿主，负责它们的生命周期编排。
/// 退出走托盘菜单（ADR-0004、ADR-0005）；对外可见的形态与位置由
/// <see cref="AppShellController"/> 统一管理（ADR-0002），天气与额度服务由
/// <see cref="CapsuleComposition"/> 装配（ADR-0007）。
/// </summary>
[SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "App 生命周期与进程一致，托盘、协调器、轮询宿主与 HTTP 客户端在 OnExit 中释放。")]
public partial class App : Application
{
    private SettingsWindow? _settingsWindow;
    private TrayIconHost? _tray;
    private AppShellController? _shell;
    private CapsuleComposition? _composition;
    private CapsulePollingHost? _polling;
    private ISettingsStore? _settingsStore;
    private PawlandSettings _settings = PawlandSettings.CreateDefault();

    /// <inheritdoc />
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 配置读取失败时存储会回退默认值，启动流程不因配置文件异常中断。
        _settingsStore = CreateSettingsStore();
        _settings = _settingsStore.Load();

        // 凭据固定在 DPAPI 加密目录，不经过 settings.json（ADR-0007）。
        _composition = new CapsuleComposition(
            _settings,
            new DpapiSecretStore(PawlandPaths.CredentialsDirectory));

        _polling = new CapsulePollingHost(_settings, _composition, Dispatcher);

        _tray = new TrayIconHost(Path.Combine(AppContext.BaseDirectory, "Assets", "pawland.ico"));
        _tray.TogglePetRequested += OnTogglePetRequested;
        _tray.OpenSettingsRequested += OnOpenSettingsRequested;
        _tray.ExitRequested += OnExitRequested;
        _tray.Show();

        _shell = new AppShellController(_settings, _settingsStore, _polling);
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
        _polling?.Dispose();
        _composition?.Dispose();
        _tray?.Dispose();

        base.OnExit(e);
    }

    private void OnTogglePetRequested(object? sender, EventArgs e) => _shell?.SetPetVisible(!(_shell?.IsPetVisible ?? false));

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
            _settingsWindow = new SettingsWindow(_settings, _settingsStore, _settingsStore?.FilePath, _composition);
            _settingsWindow.SettingsChanged += OnSettingsChanged;
            _settingsWindow.Closed += OnSettingsWindowClosed;
        }

        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    /// <summary>设置页改了配置：重建数据源、调整槽位，并按改动范围立即刷新对应胶囊。</summary>
    private void OnSettingsChanged(object? sender, CapsuleRefreshScope scope) => _shell?.ApplySettings(scope);

    private void OnSettingsWindowClosed(object? sender, EventArgs e)
    {
        if (_settingsWindow is null)
        {
            return;
        }

        _settingsWindow.SettingsChanged -= OnSettingsChanged;
        _settingsWindow.Closed -= OnSettingsWindowClosed;
        _settingsWindow = null;
    }

    private void OnExitRequested(object? sender, EventArgs e)
    {
        _settingsWindow?.Close();
        Shutdown();
    }

    /// <summary>构造默认存储。经工厂返回契约类型，替换实现时不用改调用方。</summary>
    [SuppressMessage("Performance", "CA1859:Use concrete types when possible for improved performance", Justification = "组合根有意按 ISettingsStore 取用，保留替换实现与测试替身的接缝。")]
    private static ISettingsStore CreateSettingsStore() => new JsonSettingsStore(PawlandPaths.SettingsFile);
}
