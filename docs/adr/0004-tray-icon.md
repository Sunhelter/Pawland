# ADR-0004：托盘图标使用 Shell_NotifyIcon 自封装

- 状态：已接受
- 日期：2026-12-01

## 现状与约束

- **图标封装（`Pawland.Native`）**：`TrayIcon` 基于 `[LibraryImport]` 封装 `Shell_NotifyIcon` 与 `LoadImage`，启用 `NOTIFYICON_VERSION_4`（通过 `NIN_SELECT` / `NIN_KEYSELECT` / `WM_CONTEXTMENU` 判定左右键），并监听 `TaskbarCreated` 在资源管理器重启后自动重建图标。不引入 WinForms 或第三方托盘库。
- **原生菜单（`Pawland.Native`）**：`TrayContextMenu` 封装原生 `TrackPopupMenuEx`，弹出前调用 `SetForegroundWindow`、关闭后投递 `WM_NULL` 保证失焦自动收起，外观与 DPI 自动跟随系统。
- **职责分层**：`Pawland.Native` 严禁包含中文菜单文案或业务语义；`Pawland.App` 的 `TrayIconHost` 持有不可见 `HwndSource` 承接回调，并通过 `AddItem` 注入文案与动作。
- **图标与退出语义**：`assets/logo/pawland.ico` 输出至 `Assets/pawland.ico`，按 `SM_CXSMICON` 加载（缺失时回退系统默认图标）；应用采用 `ShutdownMode="OnExplicitShutdown"`，关闭设置窗口仅隐藏至托盘，退出由托盘菜单触发。
