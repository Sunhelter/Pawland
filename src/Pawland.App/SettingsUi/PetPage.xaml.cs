using System.Windows.Controls;

namespace Pawland.App.SettingsUi;

/// <summary>
/// 设置窗口的第二个分组：小猫外观与模型（ADR-0006）。
/// </summary>
/// <remarks>
/// 本页内容全部属于 Phase 3 的规划项，界面上只做静态说明与置灰的示意控件，
/// 不写任何会改变配置的交互，避免用户以为当前版本可以换毛色或键盘布局。
/// </remarks>
internal sealed partial class PetPage : UserControl, ISettingsPage
{
    /// <summary>创建只读的规划项页面。</summary>
    public PetPage() => InitializeComponent();

    /// <inheritdoc />
    public void Refresh()
    {
        // 本页没有随运行期变化的展示项。
    }

    /// <inheritdoc />
    public void Detach()
    {
        // 无事件订阅与敏感输入。
    }
}
