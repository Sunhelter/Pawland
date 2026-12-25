---

## Pawland · 爪爪岛 Design System

遵循 Fluent 2 Design Token 的 Windows 11 桌面灵动岛与桌宠小猫 UI 设计规范，涵盖 Mica 设置窗口、Acrylic 灵动岛胶囊与三花猫品牌视觉。

## Overview

**Pawland · 爪爪岛** 是一款基于 `.NET 10 + WPF` 构建的 Windows 10/11 原生桌面伴侣与灵动岛工具。桌面常驻一只随键鼠联动的默认**奶牛猫**（可选**三花猫**皮肤，搭配左侧动态白鼠标与 `65%`/`98`/`104` 机械键盘），拖至屏幕顶边后通过弹簧形变吸附为灵动岛，在不抢占前台焦点的前提下提供时间、天气与 AI 编码额度监控（本版本不实现电量模块）。

本设计系统严格遵循 **Microsoft Fluent 2 Design System** 语义化 Token 体系，并结合 Pawland 的品牌个性：

- **设计风格（Fluent 2 Native + Acrylic/Mica Glass + Minimalist Pet）**：设置窗口采用 Windows 11 原生 **Mica** 云母材质与克制的卡片层级；顶边灵动岛（收起态胶囊与展开态卡片）采用 **Acrylic** 亚克力半透明材质与高对比度描边；小猫与 Logo 保留高辨识度的黑白线稿/剪影风格，与系统深浅色及强调色自然融合。
- **品牌标识（Logo 使用规范）**：
  - 浅色模式（Light Mode）与亮色背景使用黑色描边/白底版本（`pawland-logo-black`），确保猫耳、爪印与胶囊轮廓清晰锐利。
  - 深色模式（Dark Mode）与暗色亚克力背景使用反白镂空版本（`pawland-logo-white`），保证在半透明深色表面上的可识别度。
  - Logo 周围保留至少 `1/4` 胶囊高度的安全留白，禁止拉伸变形或叠加高饱和度渐变。
- **目标受众与情绪体验**：面向高频使用 AI 编码工具与关注桌面效率的开发者及创作者——安静、不打扰、零压迫感，在需要时一瞥即得，闲置时零功耗静默。

## Colors

色彩体系遵循 **「中性材质主导 + 系统强调色动态派生 + 语义色严格隔离」** 的三层结构，使应用在用户选择**任意 Windows 系统强调色**时都能保持和谐与可读性：

- **Dynamic System Accent（跟随系统强调色，可选任意颜色）**：主强调色不写死单一品牌色，而是实时读取 Windows 系统个性化强调色（用于主操作按钮、选中指示条、开关激活态、页码激活横线与余额高亮）。在此基础上自动派生三档对比度安全色：`Accent`（控件填充）、`AccentText`（自动按亮度计算满足 WCAG AA `≥ 4.5:1` 的文本/前景色，自动适配深浅底色）以及 `AccentSubtle`（`12%` 不透明度浅底，用于悬停与标签高亮）。
- **Neutral Dominance（中性色主导，占 90%+ 面积）**：所有窗口底板、Mica/Acrylic 表面、边框与正文字体均使用纯粹中性灰阶——画布衬底 `#E9ECEF`、Light Mica `#F3F3F3`、设置卡片 `#FFFFFF`、Dark Acrylic `#202020`，确保任意系统强调色都不会与底色冲突。
- **Semantic Status（独立状态与额度语义色）**：严格独立于系统强调色之外，不随主题色改变——AI 额度按**已用百分比**着色：**已用 `< 80%`** 为绿色（Light `#107C10` / Dark `#4ADE80`），**已用 `80%–99%`** 为黄色（Light `#EAB308` / Dark `#FACC15`），**已用 `≥ 100%`** 为红色（Light `#BA1A1A` / Dark `#F87171`），确保即使用户把系统强调色设为红或绿，额度与告警状态依然清晰无歧义。

```yaml
colors:
  success: "#107C10"
  warning: "#BC4B09"
  brand-ink: "#191C21"
  brand-paper: "#FFFFFF"
  light:
    primary: "#A43D00"
    on-primary: "#FFFFFF"
    primary-container: "#F7630C"
    on-primary-container: "#4F1A00"
    secondary: "#974822"
    on-secondary: "#FFFFFF"
    secondary-container: "#FE996D"
    on-secondary-container: "#76300B"
    tertiary: "#0060AB"
    on-tertiary: "#FFFFFF"
    tertiary-container: "#4D95E8"
    on-tertiary-container: "#002C54"
    error: "#BA1A1A"
    on-error: "#FFFFFF"
    error-container: "#FFDAD5"
    on-error-container: "#930009"
    background: "#F9F9FF"
    on-background: "#161C25"
    surface: "#F9F9FF"
    surface-dim: "#D4DAE8"
    surface-bright: "#F9F9FF"
    surface-container-lowest: "#FFFFFF"
    surface-container-low: "#F0F3FF"
    surface-container: "#E8EEFC"
    surface-container-high: "#E3E8F6"
    surface-container-highest: "#DDE2F0"
    on-surface: "#161C25"
    surface-variant: "#FFDBCD"
    on-surface-variant: "#5A4137"
    outline: "#8E7165"
    outline-variant: "#E2BFB1"
    inverse-surface: "#2B313B"
    inverse-on-surface: "#EBF1FF"
    inverse-primary: "#FFB597"
    shadow: "#000000"
    scrim: "#000000"
  dark:
    primary: "#FFB597"
    on-primary: "#581D00"
    primary-container: "#F7630C"
    on-primary-container: "#4F1A00"
    secondary: "#FFB597"
    on-secondary: "#581D00"
    secondary-container: "#7B330F"
    on-secondary-container: "#FFA178"
    tertiary: "#A3C9FF"
    on-tertiary: "#00315C"
    tertiary-container: "#4D95E8"
    on-tertiary-container: "#002C54"
    error: "#FFB4AB"
    on-error: "#690004"
    error-container: "#930009"
    on-error-container: "#FFDAD5"
    background: "#0D141D"
    on-background: "#DDE2F0"
    surface: "#0D141D"
    surface-dim: "#0D141D"
    surface-bright: "#333944"
    surface-container-lowest: "#080E18"
    surface-container-low: "#161C25"
    surface-container: "#1A202A"
    surface-container-high: "#242A34"
    surface-container-highest: "#2F353F"
    on-surface: "#DDE2F0"
    surface-variant: "#5A4137"
    on-surface-variant: "#E2BFB1"
    outline: "#A98A7E"
    outline-variant: "#5A4137"
    inverse-surface: "#DDE2F0"
    inverse-on-surface: "#2B313B"
    inverse-primary: "#A43D00"
    shadow: "#000000"
    scrim: "#000000"
```

## Typography

在 Windows 原生环境中，Pawland 使用系统自带的 **Segoe UI Variable**（对应 Fluent 2 Type Ramp：`Display`、`Title 2`、`Subtitle 1`、`Body 1`、`Caption 1`）；在跨平台预览与 Web/Canvas 规范中，采用几何感清晰、中文与西文混排友好的 **Red Hat Display**（标题）、**Radio Canada Big**（正文与设置项）以及 **Red Hat Mono**（等宽数字与技术标识）。

- **等宽数字强制规范（Tabular Numerals）**：灵动岛收起态胶囊中的时间（`14:28`）、气温（`23°C`）与 AI 额度剩余比例（`78%`），以及展开态明细中的进度百分比，**必须**使用 `mono-md` / `mono-sm` 或开启 `tabular-nums`，确保数字跳变时胶囊固定宽度档位不发生任何水平抖动。
- **层级映射**：
  - `display-lg` / `headline-lg`：对应 Fluent 2 `Title 1 / Title 2`，用于设置窗口欢迎头图与关于页标题（均配有 `<= 32px` 的 `-mobile` 响应式档位）。
  - `headline-md` / `title-md`：对应 Fluent 2 `Subtitle 1 / Subtitle 2`，用于展开态岛屿卡片标题、设置分组标题。
  - `body-md`：对应 Fluent 2 `Body 1`（`14px / 20px`），用于设置项描述、天气详情与额度来源说明。
  - `label-lg` / `label-sm`：对应 Fluent 2 `Body 1 Strong` 与 `Caption 1 / Caption 2`，用于按钮文字、时间戳缓存标记与微弱状态标签。

```yaml
typography:
  display-lg:
    fontFamily: "Red Hat Display"
    fontSize: 40px
    fontWeight: 700
    lineHeight: 48px
    letterSpacing: -0.5px
  display-lg-mobile:
    fontFamily: "Red Hat Display"
    fontSize: 28px
    fontWeight: 700
    lineHeight: 36px
    letterSpacing: -0.25px
  headline-lg:
    fontFamily: "Red Hat Display"
    fontSize: 34px
    fontWeight: 600
    lineHeight: 42px
    letterSpacing: -0.25px
  headline-lg-mobile:
    fontFamily: "Red Hat Display"
    fontSize: 24px
    fontWeight: 600
    lineHeight: 32px
    letterSpacing: 0px
  headline-md:
    fontFamily: "Red Hat Display"
    fontSize: 20px
    fontWeight: 600
    lineHeight: 28px
    letterSpacing: 0px
  title-md:
    fontFamily: "Radio Canada Big"
    fontSize: 16px
    fontWeight: 600
    lineHeight: 22px
    letterSpacing: 0px
  body-md:
    fontFamily: "Radio Canada Big"
    fontSize: 14px
    fontWeight: 400
    lineHeight: 20px
    letterSpacing: 0px
  label-lg:
    fontFamily: "Radio Canada Big"
    fontSize: 14px
    fontWeight: 600
    lineHeight: 20px
    letterSpacing: 0.1px
  label-sm:
    fontFamily: "Radio Canada Big"
    fontSize: 12px
    fontWeight: 500
    lineHeight: 16px
    letterSpacing: 0.2px
  mono-md:
    fontFamily: "Red Hat Mono"
    fontSize: 14px
    fontWeight: 500
    lineHeight: 20px
    letterSpacing: 0px
    fontFeature: "tnum"
  mono-sm:
    fontFamily: "Red Hat Mono"
    fontSize: 12px
    fontWeight: 500
    lineHeight: 16px
    letterSpacing: 0px
    fontFeature: "tnum"
```

## Layout &amp; Spacing

遵循 Fluent 2 的 **4px 基础步进与 8px 主栅格系统**，针对 Pawland 的三类核心界面形态制定差异化布局规则：

1. **灵动岛收起态（Collapsed Island：形态 A 悬浮岛 / 形态 B 附着刘海）**：
   - **形态 A · 悬浮岛**：固定高度 `36px`，原生 Acrylic `8px` 系统圆角，拖离屏幕工作区边缘自由移动时自动启用（默认贴边吸附阈值 `25px`，可自定义）；内部槽位按「正式 Pawland 标识 · 天气 · 模型用量」排列（暂不含时间槽位），左右内边距 `14px`。模型用量支持「单源轮播（`24px` 迷你双环或余额数字）」与「全部铺开（`24px` 迷你双环 + 余额数字）」两种模式切换，宽度按模式与启用来源数一次性计算为偶数。
   - **形态 B · 附着刘海**：拖入工作区顶边 / 底边吸附阈值内时自动吸附为 `0px` 平齐贴边的刘海形态，高度 `40px`，外侧圆角 `8px` 并在贴边交界处各向外延伸 `8px` 内凹反圆角（Outward Notch Fillet，随停靠边方向自动翻转），两侧各预留 `8px` 反向圆角水平内边距，宽度在形态 A 档位基础上增加 `16px`，与屏幕边缘自然融为一体；内部信息与展示模式与形态 A 完全一致。
   - **高 DPI 与停靠边界**：跨混合 DPI 多屏拖拽时按归一化抓取比例锚点跟随系统指针并钳制至目标屏工作区，同屏移动帧与弹簧吸附全程只作纯位移，刘海虚影仅在首次显示或跨不同 DPI 屏幕时一次性对齐物理边界；屏幕插拔、缩放变化或任务栏工作区调整时自动重锚至有效工作区（副屏断开安全回退主屏）。
2. **灵动岛展开态卡片（Expanded Island Card）**：
   - 宽度固定 `400px`，高度按当前页内容取 `260–440px`（受目标屏 DPI 与工作区可用空间动态限高，切页或来源数量变化时重算一次，不遮挡岛体或越出屏幕），原生 Acrylic `8px` 系统圆角，内边距 `16px`，模块间距 `12px`；内容按两页幻灯片切换。
   - **切页与悬停交互**：支持左右按钮、底栏圆点与滚轮切换（滚轮具备刻度累计与冷却防抖，内容区可滚动时优先页内滚动），滑入方向与切换方向一致且连续点击基于最新目标页衔接；切页时延长悬停离开宽限，防止卡片变矮后指针瞬时离开导致误收起。
   - 第 1 页：顶部为「天气摘要 + 手动刷新」区，下方为天气主卡（当前温度与今日高低温）与三列指标（降水概率、风向风力、相对湿度）。
   - 第 2 页：6 列 Bento 积木网格，周期额度类按来源排成双环卡（外环短周期、内环每周，环心平台图标并带时间刻度），WorkBuddy 与 Gemini API 等积分 / 余额桶来源排成无时间刻度的双环卡（外环即将过期已用比例、内环剩余额度已用比例），DeepSeek 与 Google Flow 等纯余额来源为紧凑余额卡；每张卡默认占 2 列，行首连续两张余额卡时各占 3 列。
3. **原生设置窗口（Mica Settings Window）**：
   - 桌面端采用 `220px` 左侧导航栏 + 流式内容区（内容最大宽度 `768px`），窗口最小宽度 `640px`；窄屏或紧凑模式下折叠为顶部标签栏。
   - **分组内部（Intra-group）**：常规设置项在同一分组容器内以 `1px` 细横线垂直分割；当同一分组内包含多个独立卡片（如支持拖动排序的模块卡片）时，**分组内卡片间距**为 `6px`（仅用于分组内独立卡片之间，不应用于分组之间）。
   - **分组之间（Inter-group）**：不同设置分组之间的垂直间距为 `20px`，分组标题与卡片之间为 `8px`，页面外边距 `32px`。
   - **控件高度（Control Height）**：按钮、下拉框（ComboBox）、输入框（TextBox / PasswordBox）与分段选择器（Segmented）统一 `34px` 高，同一行内的控件顶边与底边对齐；开关（ToggleSwitch）固定 `40×20`，不参与这条规则。`34px` 由每个控件显式声明：`.NET 10` WPF 原生 Fluent 主题只提供完整的隐式类型样式，没有可继承的具名基样式（`AccentButtonStyle` 除外），在应用级再声明同名隐式样式会覆盖掉原生模板，因此不设全局默认值。
   - **内容区铺满（Content Fill）**：设置页内容区随窗口宽度铺满，上限 `768px`；卡片底板必须横向拉伸到内容区宽度，不允许按内容自然宽度收缩。

```yaml
spacing:
  gutter-xs: 4px
  gutter-sm: 8px
  gutter-md: 12px
  gutter-lg: 16px
  gutter-xl: 24px
  section: 32px
  page-margin: 32px
```

## Elevation &amp; Depth

Fluent 2 通过\*\*材质分层（Material Layering）**与**柔和环境阴影（Ambient Shadow）\*\*表达界面深度，而非厚重边框：

- **Mica（云母材质 — 设置窗口）**：设置窗口底板使用 `surface`（模拟系统桌面壁纸透色），其上的设置条目卡片使用 `surface-container-lowest`（浅色纯白 `#FFFFFF` / 深色 `#0B0E13` 之上或 `surface-container-low`），搭配 `1px` `outline-variant` 极细描边（对应 Fluent 2 `ColorNeutralStroke2`），不使用强投影。
- **Acrylic（亚克力材质 — 灵动岛胶囊与展开卡片）**：由于灵动岛悬浮于所有应用之上（`WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW`），必须具备清晰的背景分离度：
  - 使用半透明亚克力底色（浅色 `82%` 不透明度 / 深色 `78%` 不透明度）与 `24px` 高斯模糊。
  - 外框叠加 `1px` 高光内描边（浅色模式下为 `rgba(0,0,0,0.08)`，深色模式下为 `rgba(255,255,255,0.14)`）与 Fluent 2 `Shadow16`（收起态）/`Shadow28`（展开态）多层环境阴影，确保在纯白或纯黑壁纸上均清晰可辨。

## Shapes

遵循 Fluent 2 `CornerRadius` 阶梯规范，结合「岛屿胶囊」的圆润亲和气质：

- **胶囊与状态徽章（`full: 9999px`）**：灵动岛收起态、额度状态点、小猫毛色切换胶囊。
- **展开态卡片与弹窗（`md: 12px` / `lg: 16px`）**：对应 Fluent 2 `CornerRadiusXLarge` 与对话框圆角，展开态卡片使用 `16px` 大圆角以呼应收起态胶囊的几何延续性。
- **设置项卡片与按钮（`DEFAULT: 8px`）**：对应 Fluent 2 `CornerRadiusMedium`，用于设置分组容器、标准按钮与输入框。
- **微控件与进度条（`sm: 4px`）**：对应 Fluent 2 `CornerRadiusSmall`，用于 AI 额度进度条轨道、快捷键徽标与复选框。

```yaml
rounded:
  sm: 4px
  DEFAULT: 8px
  md: 12px
  lg: 16px
  xl: 24px
  full: 9999px
```

## Motion &amp; Micro-interaction

动效体系融合 **Fluent 2 精确减速曲线** 与 **Pawland.Core 弹簧物理引擎**：

- **即时反馈（`state-change`）**：按钮悬停、开关切换、列表行高亮在 `100ms` 内完成，保持桌面原生软件的利落感。
- **岛屿展开与收起（`surface-enter` / `surface-exit`）**：鼠标悬停展开卡片时使用 `250ms` 强减速曲线（Fluent `curveDecelerateMax`），赋予展开动作从容的物理惯性；移出收起或前台切换避让时使用 `150ms` 加速收拢，避免遮挡用户工作区。
- **拖边吸附弹簧（`spring-dock`）**：桌面小猫拖至屏幕顶边吸附成岛、或向下拖离还原为猫时，由 `Pawland.Core` 弹簧模型驱动位移与形变（`320ms` 轻过冲回弹），按 `Esc` 可立即取消。
- **零功耗与无障碍克制**：空闲时停止一切渲染帧更新（CPU 占用接近 0%）；严格响应系统 `prefers-reduced-motion`（关闭动画时降级为 `0ms` 瞬时状态切换）。

```yaml
motion:
  state-change:
    duration: 100ms
    delay: 0ms
    timingFunction: cubic-bezier(0.33, 0, 0.67, 1)
  surface-enter:
    duration: 250ms
    delay: 0ms
    timingFunction: cubic-bezier(0.1, 0.9, 0.2, 1)
  surface-exit:
    duration: 150ms
    delay: 0ms
    timingFunction: cubic-bezier(0.9, 0.1, 1, 0.2)
  spring-dock:
    duration: 320ms
    delay: 0ms
    timingFunction: cubic-bezier(0.34, 1.56, 0.64, 1)
```

## Voice &amp; Content Strategy

- **语调与人格（Tone of Voice）**：**温和、克制、技术可靠**。以爪爪岛小猫的轻量陪伴感为底色，但设置项与数据展示保持工具软件的精准与简练（例：用「已使用离线缓存 · 14:20」而非「糟糕，网络断开了哦\~」）。
- **术语统一（Terminology）**：
  - 统一使用「**小猫**」指代桌宠本体，「**灵动岛**」指代顶边吸附形态，「**信息胶囊**」指代时间/天气/AI 额度模块，「**设置**」而非「偏好设置/选项」。
  - 五个 AI 额度/余额来源的展示名统一为官方原文大小写、去掉网页来源的 `Web` 后缀：`Gemini`、`OpenCode Go`、`Antigravity`、`WorkBuddy`（积分余额）、`DeepSeek`（账户余额与时段用量）。同一来源在「已接入账号」卡片、「添加账号」服务下拉框与灵动岛「固定来源」下拉框里使用同一文案；卡片有备注时按 `来源名 · 备注` 拼接。
- **操作文案（Action Labels）**：按钮使用明确的「动词 + 对象」短语（如「立即刷新」「保存 Key」「恢复默认」「隐藏小猫」），避免使用模糊的「确定」「提交」。
- **空状态、降级与错误文案（States &amp; Resilience）**：
  - **未开启采集**：明确提示隐私与零请求原则——「浏览器远程调试采集默认关闭，开启前不会探测本地浏览器或建立 CDP 连接。」（天气默认免 Key 使用 Open-Meteo，开关默认开启。）
  - **断网/单源失败**：遵循单源隔离降级策略——失败项在各自条目内显示温和错误标签与最近一次成功缓存的时间戳（如 `缓存于 14:05`），并提供一键「重试」图标，绝不影响其他正常来源的展示。
  - **数字与时间格式**：时间使用 24 小时制等宽数字（`HH:mm`），温度统一带单位（`23°C`），额度同时支持剩余百分比（`78%`）与具体分项配额。

## Components

Component implementations live as individual HTML sticker sheet files in
`components/`. Each file contains the canonical, styled HTML components with
`<!-- COMPONENT: name -->` comment markers. Read each file before use.

- **Badge** → `@components/badge.html` — `badge-numeric`, `badge-dot`
- **Button** → `@components/button.html` — `button-primary`, `button-icon`, `button-with-icon`
- **Card** → `@components/card.html` — `card-elevated`, `card-action`, `card-interactive`, `card-interactive-2`
- **Toggle** → `@components/toggle.html` — `toggle-standard`, `toggle-label`, `toggle-description`
- **Typography** → `@components/typography.html` — `typography-display`, `typography-body`, `typography-label`

## Do's and Don'ts（强制设计约束清单）

- **Do**：灵动岛窗口始终保持非激活置顶（`WS_EX_NOACTIVATE`），轮廓外点击穿透，全屏应用覆盖时自动避让。
- **Do**：胶囊内所有动态数字（时间、温度、额度百分比）必须使用等宽数字（`mono-md` / `mono-sm`），防止宽度跳动。
- **Do**：任何设置中的 Key（和风天气 Key、OpenCode Go Key）输入框默认掩码隐藏，提示「经 DPAPI 本地加密存储」。
- **Don't**：严禁在灵动岛未开启对应胶囊时展示诱导性红点、弹窗或营销角标。
- **Don't**：严禁在界面中明文回显凭据、Token 或浏览器调试端口原始路径。

