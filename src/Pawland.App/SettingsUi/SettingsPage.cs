using Pawland.Core.Capsules;

namespace Pawland.App.SettingsUi;

/// <summary>
/// 设置窗口的一个导航分组：切到该分组时刷新展示，窗口关闭时解绑事件并清空敏感输入。
/// </summary>
internal interface ISettingsPage
{
    /// <summary>按当前配置与最新快照重绘页面。</summary>
    void Refresh();

    /// <summary>解绑事件订阅、清空密码框，并放弃在途异步结果。</summary>
    void Detach();
}
