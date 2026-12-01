using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Windows;
using Pawland.App.Tray;
using Pawland.Core.Settings;

namespace Pawland.App;

/// <summary>
/// 应用入口与组合根：持有主窗口、设置窗口、托盘图标与配置存储，负责它们的生命周期编排。
/// 关闭主窗口只隐藏到托盘（可在配置里改），退出走托盘菜单（ADR-0004、ADR-0005）。
/// </summary>
[SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "App 生命周期与进程一致，托盘资源在 OnExit 中释放。")]
public partial class App : Application
{
    private MainWindow? _mainWindow;
    private SettingsWindow? _settingsWindow;
    private TrayIconHost? _tray;
    private ISettingsStore? _settingsStore;
    private PawlandSettings _settings = PawlandSettings.CreateDefault();

    // 只有应用内真正改过配置才允许落盘：避免退出时把用户在运行期手改的文件用旧副本覆盖。
    private bool _settingsDirty;
    private bool _isExiting;

    /// <inheritdoc />
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 配置读取失败时存储会回退默认值，启动流程不因配置文件异常中断。
        _settingsStore = CreateSettingsStore();
        _settings = _settingsStore.Load();

        _tray = new TrayIconHost(Path.Combine(AppContext.BaseDirectory, "Assets", "pawland.ico"));
        _tray.TogglePetRequested += OnTogglePetRequested;
        _tray.OpenSettingsRequested += OnOpenSettingsRequested;
        _tray.ExitRequested += OnExitRequested;
        _tray.Show();

        _mainWindow = new MainWindow();
        _mainWindow.Closing += OnMainWindowClosing;

        // 上次退出时小猫是隐藏的，本轮启动保持隐藏，等用户从托盘唤回。
        if (_settings.Pet.Visible)
        {
            _mainWindow.Show();
        }

        _tray.UpdatePetVisibility(_mainWindow.IsVisible);
    }

    /// <inheritdoc />
    protected override void OnExit(ExitEventArgs e)
    {
        PersistSettings();
        _tray?.Dispose();
        base.OnExit(e);
    }

    private void OnTogglePetRequested(object? sender, EventArgs e)
    {
        if (_mainWindow is null)
        {
            return;
        }

        SetPetVisible(!_mainWindow.IsVisible);
    }

    private void OnOpenSettingsRequested(object? sender, EventArgs e)
    {
        if (_settingsWindow is null)
        {
            _settingsWindow = new SettingsWindow(_settingsStore?.FilePath);
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        }

        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    private void OnExitRequested(object? sender, EventArgs e)
    {
        _isExiting = true;
        _settingsWindow?.Close();
        _mainWindow?.Close();
        Shutdown();
    }

    private void OnMainWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_isExiting)
        {
            return;
        }

        if (!_settings.Startup.CloseToTray)
        {
            // 配置要求关闭即退出：当前消息处理里再调 Shutdown 会打断关闭流程，推迟到下一轮消息。
            _isExiting = true;
            Dispatcher.InvokeAsync(Shutdown);
            return;
        }

        e.Cancel = true;
        SetPetVisible(false);
    }

    /// <summary>切换小猫显示状态，同步托盘菜单文案；状态确实变化时才落盘。</summary>
    private void SetPetVisible(bool visible)
    {
        if (_mainWindow is null)
        {
            return;
        }

        if (visible)
        {
            // 从托盘唤回时窗口可能仍处于最小化，先还原再显示。
            if (_mainWindow.WindowState == WindowState.Minimized)
            {
                _mainWindow.WindowState = WindowState.Normal;
            }

            _mainWindow.Show();
            _mainWindow.Activate();
        }
        else
        {
            _mainWindow.Hide();
        }

        _tray?.UpdatePetVisibility(_mainWindow.IsVisible);

        if (_settings.Pet.Visible == _mainWindow.IsVisible)
        {
            return;
        }

        _settings.Pet.Visible = _mainWindow.IsVisible;
        _settingsDirty = true;
        PersistSettings();
    }

    /// <summary>
    /// 保存配置。没有应用内改动时不写盘，避免覆盖用户手改的文件或把备份刷成同一份内容；
    /// 磁盘或权限异常只记录并保留待保存标记，不让退出与托盘操作崩在用户面前。
    /// </summary>
    private void PersistSettings()
    {
        if (_settingsStore is null || !_settingsDirty)
        {
            return;
        }

        try
        {
            _settingsStore.Save(_settings);
            _settingsDirty = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"保存配置失败：{ex.Message}");
        }
    }

    /// <summary>构造默认存储。经工厂返回契约类型，替换实现时不用改调用方。</summary>
    [SuppressMessage("Performance", "CA1859:Use concrete types when possible for improved performance", Justification = "组合根有意按 ISettingsStore 取用，保留替换实现与测试替身的接缝。")]
    private static ISettingsStore CreateSettingsStore() => new JsonSettingsStore(PawlandPaths.SettingsFile);
}
