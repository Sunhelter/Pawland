# ADR-0006：采用 Windows 11 Fluent 2 设计规范（原生 Mica / Acrylic）

- 状态：已接受
- 日期：2026-12-01

## 背景

前期架构与路线图聚焦在功能拆解与工程红线，尚未固定视觉设计语言。进入 Phase 1（灵动岛骨架）与后续设置页、信息胶囊开发前，需要明确统一的设计基准：Pawland 面向 Windows 11 日常桌面场景，应以 **Windows 11 Fluent 2** 为设计准绳，直接使用系统原生材质（Mica 云母与 Acrylic 亚克力）和控件风格，不为了迁就旧参考方案的异形连续形变而增加项目复杂度。

## 决策

全应用 UI 统一遵循 **Windows 11 Fluent 2 设计规范**，优先使用系统与 `.NET 10` WPF 原生能力，不引入重型第三方 UI 组件库：

- **标准窗口（设置窗口等）采用原生 Fluent 主题 + Mica（云母）**：
  - 在 `Pawland.App` 启用 `.NET 10` WPF 原生 Fluent 主题（`ThemeMode="System"`），窗口背景采用 Windows 11 原生 **Mica**（`DWMWA_SYSTEMBACKDROP_TYPE = DWMSBT_MAINWINDOW`），自动跟随系统深/浅色模式与强调色。
  - 在不支持 Mica 的旧系统环境下由系统自动回退为标准实色背景，不手写额外兼容层。
- **灵动岛（收起态胶囊 & 展开态 Flyout 卡片）采用原生 Acrylic（亚克力）**：
  - 灵动岛窗口不使用 `AllowsTransparency="True"`（分层透明窗口与 Windows 11 原生 DWM Backdrop 互斥），改用无边框规整矩形窗口配合 Windows 11 原生 **Acrylic** 材质（`DWMWA_SYSTEMBACKDROP_TYPE = DWMSBT_TRANSIENTWINDOW`）与系统原生圆角（`DWMWA_WINDOW_CORNER_PREFERENCE`），呈现与 Windows 11 系统快捷设置 / 通知面板一致的通透质感。
  - 仍保持 `WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW` 置顶、不入任务栏、不抢前台焦点。
  - **收起态与展开态各自采用固定规整尺寸**（收起态顶边胶囊 + 展开态原生 Acrylic Flyout 卡片），展开与收起采用 Fluent 2 风格的平滑淡入与轻量位移过渡，**禁止每帧调用 `SetWindowPos` 改尺寸**，彻底避免 DWM 亚克力重绘闪烁与额外复杂度。
- **小猫本体窗口与亚克力岛窗解耦**：
  - 小猫本体属于异形轮廓（含耳朵、尾巴与镂空区域），本体态继续使用透明分层窗口 + 轮廓包围盒 `WM_NCHITTEST` 穿透。
  - 两种形态仍由 `Pawland.Core` 的同一套形态状态机与吸附判定驱动（见 ADR-0002）；拖拽释放后的吸附/归位位移可由 `Spring` 物理引擎驱动，收敛后立即停止渲染循环。
- **排版、间距与外观切换**：
  - 字体使用 Windows 11 原生 `Segoe UI Variable`；时间、百分比、温度等动态数值统一启用等宽数字（`Typography.NumeralAlignment="Tabular"`），避免数值跳动抖动。
  - 间距遵循 4px / 8px 布局网格；语义化画刷与控件资源跟随系统深/浅色自动切换。
  - Phase 1–3 不做额外皮肤系统；Phase 4 的外观切换仅提供基于 Fluent 2 主题的 **跟随系统 / 浅色 / 深色** 切换。

## 备选方案与取舍

- **固定大透明画布 + 连续宽/高/圆角弹簧形变**：能复刻苹果灵动岛式的揉捏拉伸动效，但 `AllowsTransparency="True"` 导致无法使用 Windows 11 原生 Acrylic 实时模糊，且需额外维护整套画布穿透与自绘阴影；以 Fluent 2 原生体验为准时，改用规整原生 Acrylic 窗口 + Flyout 展开更简洁自然。
- **引入第三方 WPF Fluent 组件库（如 WPF-UI / ModernWpf）**：`.NET 10` WPF 已内置原生 Fluent 主题，引入第三方库会增加样式覆盖与升级维护成本，故不引入。

## 后果

- 优点：设置窗口直接获得原生 Mica 云母，灵动岛胶囊与展开卡片获得原生 Acrylic 亚克力与系统圆角，视觉与 Windows 11 浑然一体；无需在透明画布上做复杂模糊 hack，也没有每帧改窗口尺寸的 DWM 闪烁风险。
- 代价：灵动岛展开/收起放弃连续宽/高揉捏形变，改为 Fluent 2 风格的平滑弹出与淡入过渡；小猫本体与灵动岛在窗口宿主层面分开承载（状态机与位置判定依然共享）。
