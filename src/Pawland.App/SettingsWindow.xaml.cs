using System.Windows;

namespace Pawland.App;

/// <summary>
/// 设置窗口。Phase 0 仅有占位说明与配置文件位置，选项随各信息胶囊逐步接入。
/// </summary>
public partial class SettingsWindow : Window
{
    /// <param name="settingsFilePath">当前使用的配置文件路径，用于告诉用户配置存在哪里。</param>
    public SettingsWindow(string? settingsFilePath = null)
    {
        InitializeComponent();

        ConfigPathText.Text = string.IsNullOrEmpty(settingsFilePath)
            ? string.Empty
            : $"配置文件：{settingsFilePath}";
    }
}
