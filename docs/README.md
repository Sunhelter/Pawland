# 文档索引

本目录存放 Pawland 的架构决策文档（ADR）与工程规范。修改架构或 UI 方案前先同步更新对应文档。

## 文档列表

| 文档 | 内容 |
| --- | --- |
| [adr/0001-project-layers.md](./adr/0001-project-layers.md) | 四层工程拆分与依赖方向 |
| [adr/0002-pet-forms.md](./adr/0002-pet-forms.md) | 小猫与灵动岛的形态模型、停靠与自由移动 |
| [adr/0003-pet-visual-layer.md](./adr/0003-pet-visual-layer.md) | 小猫视图层：2D 矢量实现与接口隔离 |
| [adr/0004-tray-icon.md](./adr/0004-tray-icon.md) | 托盘图标与原生菜单封装 |
| [adr/0005-settings-persistence.md](./adr/0005-settings-persistence.md) | 本地配置持久化、原子写入与容错归一化 |
| [adr/0006-fluent2-ui-design.md](./adr/0006-fluent2-ui-design.md) | Windows 11 Fluent 2 设计规范（Mica / Acrylic） |
| [adr/0007-info-capsules.md](./adr/0007-info-capsules.md) | 信息胶囊架构（双路径定位、天气与模型用量） |
| [adr/0008-userscript-quota-bridge.md](./adr/0008-userscript-quota-bridge.md) | 模型用量篡改猴脚本与本地回环桥接 |
| [adr/0009-msix-packaging.md](./adr/0009-msix-packaging.md) | MSIX 打包与 Microsoft Store 分发架构 |
| [store/browser-extension-store-submission.md](./store/browser-extension-store-submission.md) | 浏览器同步扩展商店提审材料（Chrome / Edge） |
| [coding-and-copy-standards.md](./coding-and-copy-standards.md) | 代码、注释与文案规范 |
| [../README.md](../README.md) | 项目介绍、当前能力与开发环境 |
| [../ROADMAP.md](../ROADMAP.md) | 开发路线图与里程碑 |
| [../AGENTS.md](../AGENTS.md) | 工程红线与协作规范 |

## 维护约定

- **只保留当前现状**：架构与规范文档作为当前实现的真源维护；方案演进时直接更新正文，清理已作废方案、讨论过程与修改历史（变更轨迹以 Git 提交记录为准）。
- ADR 按 `adr/NNNN-<topic>.md` 递增编号；文档中的路径相对仓库根目录，命令统一以仓库根目录为工作目录。
