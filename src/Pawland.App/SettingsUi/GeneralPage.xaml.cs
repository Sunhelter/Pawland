using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Pawland.Core.Diagnostics;
using Pawland.Core.Settings;

namespace Pawland.App.SettingsUi;

/// <summary>
/// 设置窗口的第一个分组：通用设置（ADR-0006）。
/// </summary>
/// <remarks>
/// 只承载已落地的能力：小猫显隐、配置路径与数据/日志目录、版本信息。
/// 开机自启动与主题切换尚未实现，界面上明确标注「随 Phase 4 提供」而不做成无效控件。
/// </remarks>
internal sealed partial class GeneralPage : UserControl, ISettingsPage
{
    private readonly SettingsSession _session;

    private bool _loading = true;

    /// <param name="session">设置会话，提供配置路径、小猫显隐与目录入口。</param>
    public GeneralPage(SettingsSession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        InitializeComponent();

        _session = session;
        _session.PetVisibilityChanged += OnPetVisibilityChanged;

        ConfigPathText.Text = string.IsNullOrEmpty(session.SettingsFilePath)
            ? "本次会话未启用配置存储，改动只在本次运行内生效。"
            : session.SettingsFilePath;

        VersionText.Text = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.1";
        Refresh();
        _loading = false;
    }

    /// <inheritdoc />
    public void Refresh()
    {
        bool visible = _session.IsPetVisible;
        PetStateText.Text = visible
            ? "显示中：拖动小猫到屏幕边缘可吸附成灵动岛。"
            : "已隐藏：灵动岛与托盘仍在运行，可随时从这里的按钮或托盘菜单恢复。";
        PetToggleButton.Content = visible ? "隐藏小猫" : "显示小猫";

        SelectLogLevel(_session.Settings.Diagnostics.MinimumLevel);
    }

    /// <inheritdoc />
    public void Detach() => _session.PetVisibilityChanged -= OnPetVisibilityChanged;

    private void OnPetVisibilityChanged(object? sender, EventArgs e) => Refresh();

    private void OnPetToggleClick(object sender, RoutedEventArgs e)
    {
        _session.SetPetVisible(!_session.IsPetVisible);
        Refresh();
    }

    private void OnLogLevelChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || LogLevelBox.SelectedItem is not ComboBoxItem { Tag: string tag })
        {
            return;
        }

        if (!Enum.TryParse(tag, out LogLevel level))
        {
            return;
        }

        _session.Settings.Diagnostics.MinimumLevel = level;

        // 不用重启即生效：改内存里同一份日志实例的最低级别即可。
        if (_session.Composition is { } composition)
        {
            composition.Diagnostics.MinimumLevel = level;
        }

        ShowError(_session.SaveAndApply());
    }

    private void SelectLogLevel(LogLevel level)
    {
        _loading = true;

        LogLevelBox.SelectedIndex = level switch
        {
            LogLevel.Warning => 1,
            LogLevel.Information => 2,
            LogLevel.Debug => 3,
            _ => 0,
        };

        _loading = false;
    }

    private void OnOpenSettingsDirectoryClick(object sender, RoutedEventArgs e)
        => ShowError(SettingsSession.TryOpenDirectory(PawlandPaths.SettingsDirectory));

    private void OnOpenLogsDirectoryClick(object sender, RoutedEventArgs e)
        => ShowError(SettingsSession.TryOpenDirectory(PawlandPaths.LogsDirectory));

    // 只有失败才提示，成功不打扰。
    private static void ShowError(string? error)
    {
        if (!string.IsNullOrEmpty(error))
        {
            MessageBox.Show(error, "Pawland", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
