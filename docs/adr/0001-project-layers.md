# ADR-0001：四层工程拆分与依赖方向

- 状态：已接受
- 日期：2026-11-30

## 背景

Pawland 由“灵动岛 / 桌面小猫”这一实体的两种形态和大量 Win32 / WinRT 平台能力组成。若全部塞进单一 WPF 工程，弹簧物理、形态状态机、吸附判定与配置模型等纯逻辑将无法脱离 GUI 测试，平台调用也会散落各处，难以审查隐私边界。

## 决策

按职责拆分为四个工程，依赖方向单向：

```
Pawland.App ──> Pawland.Native ──> Pawland.Core
      │                                  ▲
      └────────> Pawland.Pet ────────────┘
```

- `Pawland.Core`：`net10.0`，纯逻辑（弹簧物理、形态状态机、吸附判定、配置模型、接口定义），不引用 WPF 与 Win32，可被单元测试直接引用。
- `Pawland.Native`：`net10.0-windows10.0.19041.0`，Win32 / WinRT 封装（窗口样式、命中穿透、显示器与 DPI、全局键鼠钩子、SMTC、任务栏闪动）。
- `Pawland.App`：WPF 主程序与组合根，负责托盘、灵动岛窗口、设置窗口及生命周期编排。
- `Pawland.Pet`：WPF 类库形式的小猫视图，XAML 矢量 2D 实现，经接口与状态机解耦（ADR-0003）；由 `App` 层创建，关闭宠物模块时释放。
- `tests/Pawland.Tests`：`net10.0`，xUnit，仅引用 `Pawland.Core`，保证不启动 GUI 即可运行。

目标框架统一为 `net10.0-windows10.0.19041.0`（Windows 专属工程），以使用较新的 WinRT 与 Win32 API；`Pawland.Core` 与测试工程保持 `net10.0` 以便跨平台编译与快速测试。

## 后果

- 优点：物理、状态与吸附判定可无 GUI 测试；平台调用集中，便于审查 P/Invoke 与隐私边界；小猫视图与灵动岛共用同一套位置与穿透实现（见 ADR-0002）。
- 代价：跨层新增类型需要同时改动接口与实现；`Pawland.Pet` 是 WPF 类库，若后续要独立进程运行需调整宿主方式。

## 变更记录

- 2026-12-01：新增 `tests/Pawland.Native.Tests`（`net10.0-windows10.0.19041.0`，x64，引用 `Pawland.Native`），覆盖托盘回调编码、菜单命令分配这类不依赖窗口与外壳的封装逻辑。`tests/Pawland.Tests` 仍只引用 `Pawland.Core` 并保持 `AnyCPU`，「不启动 GUI 即可测试」的约束不变；两个测试工程统一用 `dotnet test` 驱动。
