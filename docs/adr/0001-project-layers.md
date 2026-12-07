# ADR-0001：四层工程拆分与依赖方向

- 状态：已接受
- 日期：2026-11-30

## 架构现状

按职责拆分为四个核心工程与两个测试工程，依赖方向单向：

```
Pawland.App ──> Pawland.Native ──> Pawland.Core
      │                                  ▲
      └────────> Pawland.Pet ────────────┘
```

- `Pawland.Core`（`net10.0`，AnyCPU）：纯逻辑层（弹簧物理、形态状态机、配置模型、定位与天气、模型用量解析与本地回环桥接、接口定义），不引用 WPF 与 Win32。
- `Pawland.Native`（`net10.0-windows10.0.19041.0`，x64）：Win32 / WinRT 封装（窗口样式、命中穿透、显示器与 DPI、托盘图标与菜单、DPAPI 凭据保护、后续全局键鼠钩子）。
- `Pawland.App`（`net10.0-windows10.0.19041.0`，x64）：WPF 主程序与组合根，负责托盘、灵动岛窗口、设置窗口及生命周期编排。
- `Pawland.Pet`（`net10.0-windows10.0.19041.0`，x64）：WPF 类库形式的小猫视图，仅经接口暴露给 `App`（ADR-0003）。
- `tests/Pawland.Tests`（`net10.0`，AnyCPU）：xunit.v3 单元测试，仅引用 `Pawland.Core`，脱离 GUI 直接运行。
- `tests/Pawland.Native.Tests`（`net10.0-windows10.0.19041.0`，x64）：xunit.v3 单元测试，引用 `Pawland.Native`，覆盖不依赖窗口的纯封装逻辑。
