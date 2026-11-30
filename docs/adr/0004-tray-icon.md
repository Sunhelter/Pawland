# ADR-0004：托盘图标使用 Shell_NotifyIcon 自封装

- 状态：已接受
- 日期：2026-12-01

## 背景

Phase 0 需要常驻的托盘图标，提供「显示/隐藏小猫、打开设置、退出」三个入口。WPF 自身没有托盘 API，可选的落地方式有三条：引入 WinForms 的 `NotifyIcon`、引入第三方托盘库（如 `H.NotifyIcon.Wpf`）、或在 `Pawland.Native` 里直接封装 Win32 的 `Shell_NotifyIcon`。

## 决策

- **图标壳放在 `Pawland.Native`**：`TrayIcon` 只声明 `Shell_NotifyIcon` 与 `LoadImage` 等最小 API，不创建窗口；图标消息投递到调用方传入的窗口句柄（`TrayIcon(IntPtr ownerHwnd, uint callbackMessage, string iconPath, string toolTip)`），由 `ProcessCallback` 解析 `wParam` / `lParam` 并抛出点击事件。
- **通知版本取 v4**：`NIM_SETVERSION` 切到 `NOTIFYICON_VERSION_4`，用 `NIN_SELECT` / `NIN_KEYSELECT` / `WM_CONTEXTMENU` 判定左右键，回调里直接携带屏幕坐标；同时注册 `TaskbarCreated` 消息，在资源管理器重启后重新添加图标。
- **窗口由 `Pawland.App` 提供**：`TrayIconHost` 建一个不可见的 `HwndSource` 承接回调，右键回调弹出 `Pawland.Native` 的 `TrayContextMenu`（原生 `TrackPopupMenuEx`）；菜单文案与动作留在 App 层，Native 不含任何中文文案与业务语义（原方案为 WPF `ContextMenu`，见文末变更记录）。
- **图标从磁盘读**：`assets/logo/pawland.ico` 以 `Content` 复制到输出目录 `Assets/pawland.ico`，运行时按 `SM_CXSMICON` 取系统小图标尺寸调用 `LoadImage`；文件缺失时退化到系统默认图标，不阻塞启动。
- **不引入 WinForms 与第三方托盘库**。

## 备选方案与取舍

- **WinForms `NotifyIcon`**：成熟度最高，几十行即可跑通，但需要给 WPF 主程序打开 `UseWindowsForms`，等于为一个图标混入第二套 UI 框架与消息泵，与「平台调用集中到 `Pawland.Native`」的分层冲突。
- **第三方库 `H.NotifyIcon.Wpf`**：功能齐全（气泡通知、动态菜单、DPI 处理），但给一个 Phase 0 的小需求引入长期外部依赖，升级与安全面都要跟着仓库走。
- **菜单用 WPF `ContextMenu`（原方案，已弃用）**：样式可与应用统一，后续也容易接 MVVM 命令，但从未激活的不可见窗口弹出时取不到前台与 mouse capture，鼠标点到其他窗口时菜单不收起，见文末变更记录。

## 后果

- 优点：仓库仍然零第三方依赖；托盘能力与后续的任务栏闪动、气泡通知共用同一套 P/Invoke 声明；菜单由系统绘制，浅色/深色与高 DPI 跟随系统，无需自行处理缩放。
- 代价：`Shell_NotifyIcon` 与 `TrackPopupMenuEx` 的细节（v4 回调编码、`TaskbarCreated` 重注册、`HICON` 生命周期、前台锁与 `WM_NULL` 收尾）由仓库自己维护；托盘行为无法用单元测试覆盖，只能靠运行期验证；菜单外观不做自定义皮肤。
- 退出语义随之改变：`ShutdownMode` 改为 `OnExplicitShutdown`，关闭主窗口只隐藏到托盘，真正退出走托盘菜单的「退出 Pawland」。

## 变更记录

- 2026-12-01：右键菜单由 WPF `ContextMenu` 改为原生 `TrackPopupMenuEx`（`Pawland.Native.Menu.TrayContextMenu`）。原因是实测从不可见窗口弹出的 WPF 菜单取不到前台与 mouse capture，鼠标点到其他窗口时菜单不消失；原生菜单由系统接管调度，配合弹出前 `SetForegroundWindow`、关闭后 `PostMessage(WM_NULL)` 恢复正常。菜单文案由 App 通过 `AddItem` 传入，分层约束不变。
