using System.Windows.Controls;

namespace Pawland.App.SettingsUi;

/// <summary>
/// 设置窗口的第二个分组：陪伴外观（ADR-0006）。
/// </summary>
/// <remarks>
/// 本页功能暂未开放，界面当前仅展示静态说明与禁用态示意控件，
/// 不写入任何配置，避免用户误以为当前版本支持切换外观或键盘布局。
/// </remarks>
internal sealed partial class PetPage : UserControl, ISettingsPage
{
    /// <summary>初始化「陪伴外观」设置页。</summary>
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
