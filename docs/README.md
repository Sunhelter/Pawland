# 文档索引

本目录存放 Pawland 的设计文档与架构决策记录（ADR）。修改代码前先更新对应文档。

## 文档列表

| 文档 | 内容 |
| --- | --- |
| [adr/0001-project-layers.md](./adr/0001-project-layers.md) | 四层工程拆分与依赖方向 |
| [adr/0002-pet-forms.md](./adr/0002-pet-forms.md) | 小猫与灵动岛的形态模型（自由 / 拖拽 / 吸附 / 岛态） |
| [adr/0003-pet-visual-layer.md](./adr/0003-pet-visual-layer.md) | 小猫视图层：2D 矢量实现与视图接口隔离 |
| [adr/0004-tray-icon.md](./adr/0004-tray-icon.md) | 托盘图标：Shell_NotifyIcon 自封装与菜单分层 |
| [adr/0005-settings-persistence.md](./adr/0005-settings-persistence.md) | 本地配置：Core 层模型与 JSON 存储、原子写入与损坏回退 |
| [adr/0006-fluent2-ui-design.md](./adr/0006-fluent2-ui-design.md) | UI 设计规范：Windows 11 Fluent 2（原生 Fluent 主题 + Mica / Acrylic） |
| [adr/0007-info-capsules.md](./adr/0007-info-capsules.md) | 信息胶囊：天气（Open-Meteo / 和风）与 AI 额度监控、DPAPI 凭据加密 |
| [adr/0008-userscript-quota-bridge.md](./adr/0008-userscript-quota-bridge.md) | AI 额度采集：篡改猴脚本 + 本地回环桥接，已彻底移除 CDP |
| [coding-and-copy-standards.md](./coding-and-copy-standards.md) | 代码、注释与文案规范（工程红线、注释口径、术语表与标点规范） |
| [../README.md](../README.md) | 项目定位、技术栈与开发环境 |
| [../ROADMAP.md](../ROADMAP.md) | 分阶段路线图与里程碑 |
| [../AGENTS.md](../AGENTS.md) | 架构约束、工程红线与协作规范 |

## 约定

- ADR 使用 `adr/NNNN-<topic>.md` 命名，编号递增，一经接受不删除，只追加「状态变更」。
- 文档中的路径相对仓库根目录；命令统一以仓库根目录为工作目录。
