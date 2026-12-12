using System.Windows;
using Pawland.App.Shell;
using Pawland.Core.Settings;
using Pawland.Native.Windowing;

namespace Pawland.App.SettingsUi;

/// <summary>
/// 存储目录切换确认与重启提示弹窗
/// </summary>
internal sealed partial class StoragePromptDialog : Window
{
    private ExistingTargetConfigPolicy? _selectedPolicy;

    private StoragePromptDialog()
    {
        InitializeComponent();
    }

    /// <summary>
    /// 询问目标目录已存在配置时的合并策略
    /// </summary>
    public static ExistingTargetConfigPolicy? PromptConflict(Window? owner, string targetDirectory)
    {
        var dialog = new StoragePromptDialog
        {
            Title = "目标目录已存在配置",
        };
        dialog.HeaderText.Text = "目标目录已存在配置";
        dialog.MessageText.Text = $"目标目录「{targetDirectory}」中已存在配置文件。请选择要保留的配置来源：";
        dialog.CancelActionButton.Content = "取消";
        dialog.SecondaryActionButton.Content = "使用目标目录已有配置";
        dialog.SecondaryActionButton.Visibility = Visibility.Visible;
        dialog.PrimaryActionButton.Content = "以当前配置覆盖";

        if (owner is not null)
        {
            dialog.Owner = owner;
        }

        return dialog.ShowDialog() == true ? dialog._selectedPolicy : null;
    }

    /// <summary>
    /// 提示迁移完成后重启应用以切换到新目录
    /// </summary>
    public static bool PromptRestart(Window? owner, string message)
    {
        var dialog = new StoragePromptDialog
        {
            Title = "需要重启 Pawland",
        };
        dialog.HeaderText.Text = "需要重启 Pawland";
        dialog.MessageText.Text = message;
        dialog.CancelActionButton.Content = "稍后重启";
        dialog.SecondaryActionButton.Visibility = Visibility.Collapsed;
        dialog.PrimaryActionButton.Content = "立即重启";

        if (owner is not null)
        {
            dialog.Owner = owner;
        }

        return dialog.ShowDialog() == true;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        WindowMaterial.ApplyBackdrop(this, SystemBackdropType.MainWindow);
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        _selectedPolicy = null;
        DialogResult = false;
    }

    private void OnSecondaryClick(object sender, RoutedEventArgs e)
    {
        _selectedPolicy = ExistingTargetConfigPolicy.UseExistingTarget;
        DialogResult = true;
    }

    private void OnPrimaryClick(object sender, RoutedEventArgs e)
    {
        _selectedPolicy = ExistingTargetConfigPolicy.OverwriteWithCurrent;
        DialogResult = true;
    }
}
