using System.IO;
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

    private void OnLogLevelChecked(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        if (sender is not FrameworkElement { Tag: string tag } || !Enum.TryParse(tag, out LogLevel level))
        {
            return;
        }

        _session.Settings.Diagnostics.MinimumLevel = level;

        // 不用重启即生效：同一份日志实例改最低级别即可。
        if (_session.Composition is { } composition)
        {
            composition.Diagnostics.MinimumLevel = level;
        }

        string? error = _session.SaveAndApply();
        if (!string.IsNullOrEmpty(error))
        {
            DirectoryStatusText.Text = error;
        }
    }

    private void SelectLogLevel(LogLevel level)
    {
        _loading = true;

        LogErrorOption.IsChecked = level == LogLevel.Error;
        LogWarningOption.IsChecked = level == LogLevel.Warning;
        LogInformationOption.IsChecked = level == LogLevel.Information;
        LogDebugOption.IsChecked = level == LogLevel.Debug;

        _loading = false;
    }

    private void OnOpenSettingsDirectoryClick(object sender, RoutedEventArgs e)
        => DirectoryStatusText.Text = SettingsSession.TryOpenDirectory(PawlandPaths.SettingsDirectory) ?? string.Empty;

    private void OnOpenLogsDirectoryClick(object sender, RoutedEventArgs e)
    {
        string? error = SettingsSession.TryOpenDirectory(PawlandPaths.LogsDirectory);
        DirectoryStatusText.Text = error
            ?? (File.Exists(PawlandPaths.ErrorLogFile)
                ? "已在资源管理器中打开日志目录。"
                : "日志目录已打开：还没有 pawland-errors.log，说明暂时没有记录到失败。");
    }
}
