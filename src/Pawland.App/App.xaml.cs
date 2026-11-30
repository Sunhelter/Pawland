using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Windows;
using Pawland.App.Tray;

namespace Pawland.App;

/// <summary>
/// 应用入口与组合根：持有主窗口、设置窗口与托盘图标，负责三者的生命周期编排。
/// 关闭主窗口只隐藏到托盘，退出走托盘菜单（ADR-0004）。
/// </summary>
[SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "App 生命周期与进程一致，托盘资源在 OnExit 中释放。")]
public partial class App : Application
{
    private MainWindow? _mainWindow;
    private SettingsWindow? _settingsWindow;
    private TrayIconHost? _tray;
    private bool _isExiting;

    /// <inheritdoc />
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _tray = new TrayIconHost(Path.Combine(AppContext.BaseDirectory, "Assets", "pawland.ico"));
        _tray.TogglePetRequested += OnTogglePetRequested;
        _tray.OpenSettingsRequested += OnOpenSettingsRequested;
        _tray.ExitRequested += OnExitRequested;
        _tray.Show();

        _mainWindow = new MainWindow();
        _mainWindow.Closing += OnMainWindowClosing;
        _mainWindow.Show();
        _tray.UpdatePetVisibility(true);
    }

    /// <inheritdoc />
    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        base.OnExit(e);
    }

    private void OnTogglePetRequested(object? sender, EventArgs e)
    {
        if (_mainWindow is null)
        {
            return;
        }

        if (_mainWindow.IsVisible)
        {
            _mainWindow.Hide();
        }
        else
        {
            // 从托盘唤回时窗口可能仍处于最小化，先还原再显示。
            if (_mainWindow.WindowState == WindowState.Minimized)
            {
                _mainWindow.WindowState = WindowState.Normal;
            }

            _mainWindow.Show();
            _mainWindow.Activate();
        }

        _tray?.UpdatePetVisibility(_mainWindow.IsVisible);
    }

    private void OnOpenSettingsRequested(object? sender, EventArgs e)
    {
        if (_settingsWindow is null)
        {
            _settingsWindow = new SettingsWindow();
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

        e.Cancel = true;
        _mainWindow?.Hide();
        _tray?.UpdatePetVisibility(false);
    }
}

