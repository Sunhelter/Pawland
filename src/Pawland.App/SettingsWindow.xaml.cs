using System.Reflection;
using System.Windows;
using Pawland.App.Shell;
using Pawland.Core.Settings;
using Pawland.Native.Windowing;

namespace Pawland.App;

/// <summary>
/// 设置窗口：Windows 11 原生 Mica 材质 + Fluent 2 排版（ADR-0006）。
/// </summary>
/// <remarks>
/// 本期只读展示当前生效的配置与版本信息，毛色、天气城市等可编辑项随对应胶囊落地后接入。
/// Mica 与沉浸深色在 <see cref="OnSourceInitialized"/> 里通过 DWM 应用，
/// 系统不支持时由系统回退为实色背景，这里不写兼容层。
/// </remarks>
public partial class SettingsWindow : Window
{
    /// <param name="settings">当前生效的配置，用于展示小猫与托盘行为。</param>
    /// <param name="settingsFilePath">配置文件路径，用于告诉用户配置存在哪里。</param>
    public SettingsWindow(PawlandSettings? settings = null, string? settingsFilePath = null)
    {
        InitializeComponent();

        UpdatePetState(settings?.Pet.Visible ?? true);
        VersionText.Text = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.1";

        ConfigPathText.Text = string.IsNullOrEmpty(settingsFilePath)
            ? "本次会话未启用配置存储。"
            : settingsFilePath;
    }

    /// <summary>同步「小猫」一行的状态文案，托盘切换可见性后由组合根调用。</summary>
    /// <param name="visible">小猫当前是否显示。</param>
    public void UpdatePetState(bool visible) => PetStateText.Text = visible ? "显示中" : "已隐藏";

    /// <inheritdoc />
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        WindowMaterial.ApplyBackdrop(this, SystemBackdropType.MainWindow);
    }
}
