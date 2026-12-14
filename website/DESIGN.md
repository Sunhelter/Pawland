# Pawland — DESIGN.md

> 适用于 **Pawland · 爪爪岛**（C# + WPF + .NET 10 开源 Windows 11 原生灵动岛）官网（首页 `/`、隐私政策 `/privacy` 与支持页 `/support`）的极简编辑风设计规范（`Pawland Editorial Paper`）。

---

## 1. 设计理念与视觉方向

- **风格定位**：极简瑞士编辑风（Minimalist Swiss-Editorial），以大量留白、暖米白纸张底色与 `1px` 细线分割替代厚重阴影与玻璃拟态。
- **核心产品表达（v1.0.0）**：聚焦 Windows 11 原生双形态灵动岛（物理刘海附着态 / 悬浮岛态）与两页展开卡片（天气 / 6 源模型用量），动效仅在交互时触发，呼应客户端「静止 0% CPU」哲学；桌面小猫作为 v1.1.0 路线预告以独立轻量横卡呈现，不与 v1.0.0 已上线能力混淆。
- **语言与语气**：简体中文为主，克制、客观、无营销套话，技术参数与数值均以等宽字体呈现；对外文案统一遵循 `docs/coding-and-copy-standards.md`（使用 `「」` 引号，模块名统一「模型用量」，扩展称「篡改猴」，凭据保护称「Windows 本地加密」）。

---

## 2. 色彩系统（Colors）

主色采用 **赤陶红（Terracotta）**，搭配 **暖米白纸张底色（Warm Cream Paper）** 与 **暖炭黑文字（Warm Charcoal Ink）**，同时完整支持深色模式切换。

### 浅色模式（默认）

| 用途 | Token | 色值 | 说明 |
| :--- | :--- | :--- | :--- |
| 页面底色 | `surface` / `background` | `#FFF8F6` | 暖米白纸张背景 |
| 卡片 / 舞台容器 | `surface-container-lowest` | `#FFFFFF` | 纯白内层卡片 |
| 次级区域底色 | `surface-container-low` | `#FBF2F0` | 演示舞台与技术参数条 |
| 标签 / 胶囊底色 | `surface-container` | `#F5ECEA` | 选项卡槽位、技术栈标签 |
| 高阶容器底色 | `surface-container-high` / `highest` | `#EFE6E4` / `#E9E1DF` | 浅层嵌套与悬浮态底色 |
| 主强调色 | `primary` | `#9B2F00` | 主按钮、高亮标签、状态点 |
| 主强调悬浮色 | `primary-container` | `#C2410C` | 主按钮 Hover、高强调标签 |
| 信息强调色 | `tertiary` / `tertiary-container` | `#0051AF` / `#0069DE` | 辅助信息链接与天气图标参考 |
| 警戒 / 错误色 | `error` | `#BA1A1A` | 额度耗尽语义色与错误提示 |
| 主文字 | `on-surface` | `#1E1B1A` | 标题与核心文案 |
| 次级文字 | `on-surface-variant` | `#59413A` | 正文、说明、次级标签（对比度 > 4.5:1） |
| 细线边框 | `outline-variant` / `outline` | `#E1BFB5` / `#8D7168` | `1px` 卡片与区块分割线 |
| 灵动岛反色底 | `inverse-surface` | `#342F2E` | 深色灵动岛胶囊与激活态 Tab |
| 灵动岛反色文字 | `inverse-on-surface` | `#F8EFED` | 深色灵动岛内部文字 |
| 灵动岛高亮图标 | `inverse-primary` | `#FFB59D` | 深色灵动岛内天气与模型用量高亮 |

### 深色模式（支持顶栏一键切换）

| 用途 | Token | 色值 | 说明 |
| :--- | :--- | :--- | :--- |
| 页面底色 | `surface` / `background` | `#161312` | 深炭纸张底色（禁用纯黑 `#000000`） |
| 最深内层卡片 | `surface-container-lowest` | `#110D0D` | 对比内嵌容器 |
| 常规容器底色 | `surface-container-low` / `container` | `#1E1B1A` / `#231F1E` | 卡片与舞台底板 |
| 高阶容器底色 | `surface-container-high` / `highest` | `#2D2928` / `#383433` | 悬浮态与嵌套块 |
| 主强调色 | `primary` / `primary-container` | `#FFB59D` / `#C2410C` | 浅赤陶高亮与主按钮 |
| 主文字 / 次级文字 | `on-surface` / `on-surface-variant` | `#E9E1DF` / `#E1BFB5` | 高可读正文字色 |
| 细线边框 | `outline-variant` / `outline` | `#59413A` / `#A88A81` | `1px` 深色分割线 |
| 反转表面 | `inverse-surface` / `inverse-on-surface` | `#E9E1DF` / `#342F2E` | 深色模式浅色灵动岛演示与反转胶囊 |

### 演示舞台模型用量三档语义色（对齐客户端）

- **正常（`< 80%`）**：浅底 `#107C10` / 深底 `#4ADE80`
- **警戒（`80%–99%`）**：浅底 `#B45309`（圆弧 `#EAB308`）/ 深底 `#FACC15`
- **耗尽（`≥ 100%`）**：浅底 `#BA1A1A` / 深底 `#F87171`

---

## 3. 字体排版（Typography）

三字体协同：**DM Sans**（英文标题与数字）、**Noto Sans SC**（简体中文正文与界面标签）、**DM Mono**（技术栈、CPU 遥测、版本号与开源协议）。

| 层级 | 字体 | 字号 | 字重 | 行高 | 用途 |
| :--- | :--- | :--- | :--- | :--- | :--- |
| `display-lg` | DM Sans | `48px` | `700` | `56px` | 桌面端首屏主标题 |
| `display-lg-mobile` | DM Sans | `32px` | `700` | `38px` | 移动端首屏主标题 |
| `headline-lg` | DM Sans | `32px` | `600` | `40px` | 区块主标题 |
| `headline-md` | DM Sans | `24px` | `600` | `32px` | 重点特性卡片标题 |
| `title-md` | Noto Sans SC | `18px` | `600` | `26px` | 导航品牌名、小卡标题 |
| `body-lg` | Noto Sans SC | `16px` | `400` | `26px` | 首屏副标题、主卡片正文 |
| `body-md` | Noto Sans SC | `14px` | `400` | `22px` | 常规说明文案、页脚、隐私政策正文 |
| `label-lg` | Noto Sans SC | `14px` | `500` | `20px` | 按钮文字、导航链接、Tab |
| `label-sm` | Noto Sans SC | `12px` | `500` | `16px` | 触发胶囊、参数标签 |
| `mono-md` | DM Mono | `13px` | `500` | `18px` | `.NET 10`、CPU 占用、Eyebrow |

> 所有数字、温度、积分、余额与百分比指标均开启 `tabular-nums`，避免数值变化时发生横向抖动。

---

## 4. 页面架构与布局间距（Layout & Spacing）

- **容器宽度**：桌面端居中最大宽度 `1120px`，水平页面边距 `24px`。
- **间距基准**：严格遵循 `4px / 8px` 网格步长（`4px`、`8px`、`16px`、`24px`、`32px`、`64px`）。
- **首页（`/`，参考 `design/pawland.html`）**：
  1. **顶栏（64px）**：品牌标识、主导航（功能演示 / 核心特性 / 下载安装 / 隐私政策 / 使用支持）、浅/深主题切换按钮、GitHub 外链按钮。
  2. **首屏 Hero**：技术栈胶囊标签、主标题、副标题、主次操作按钮（获取 Pawland / 查看 GitHub 源码）。
  3. **交互演示舞台（`#demo`）**：支持「刘海附着态 / 悬浮岛态」切换、两页展开卡片（「天气」第 1 页与 6 列 Bento「模型用量」第 2 页）切换、「双环 / 数值」风格切换与「浅色 / 深色岛体」切换，并标注「静止 0% CPU · 置顶不抢焦点」。
  4. **核心特性不对称网格（`#features`）**：12 列不对称布局（7 + 5 与 5 + 7 两行），覆盖双形态原生灵动岛、6 源模型用量监控、双路径天气与 2,849 条离线区划表、原生 Mica 设置与极简运维；移动端折叠为单列。
  5. **下载安装与预告（`#download`）**：双渠道下载卡（Microsoft Store 推荐预留位 + GitHub Releases x64 便携版）、配套脚本「Pawland 额度同步桥接」GreasyFork 安装条，以及虚线细边框的「桌面小猫回归计划（v1.1.0 规划中）」预告条。
  6. **技术参数条与页脚**：4 列核心参数（Windows 11 64 位、C# · WPF · .NET 10、~0% CPU、零遥测 · Windows 本地加密）与合规/开源页脚链接。
- **隐私政策页（`/privacy`，参考 `design/privacy.html`）**：
  - 复用顶栏与页脚；页头展示版本与生效日期 + 3 列核心承诺摘要卡；主体采用左侧吸顶目录 + 右侧单栏卡片阅读区（含第三方网络服务清单表），面向 Microsoft Store 商店提审与用户直阅。
- **支持页（`/support`）**：延续 `/privacy` 单栏阅读卡片规范，集中提供安装指引、篡改猴脚本配对说明、常见问题与 GitHub Issues 反馈入口。

---

## 5. 圆角与层级（Shapes & Elevation）

- **扁平纸张层级**：主页面不使用重阴影与毛玻璃模糊（`backdrop-blur`），通过 `surface` → `surface-container-low` → `surface-container-lowest` 与 `1px` `outline-variant` 边框区分边界。
- **圆角克制**：
  - 按钮、技术参数卡片：`4px`（`rounded-sm`）
  - 内容卡片、展开卡片、演示舞台：`8px`–`12px`（`rounded-md` / `rounded-lg`）
  - 形态切换器、状态标签与交互胶囊：`9999px`（`rounded-full`）
  - 刘海附着态：底部 `8px` 圆角 + 顶部左右 `8px` 外凹反向圆角，`0px` 平齐贴紧画布顶边

---

## 6. 动效规范（Motion）

- **即时反馈**：按钮与 Tab 切换 `120ms ease-out`。
- **形态与切页过渡**：形态与展开卡片切换 `240ms cubic-bezier(0.2, 0, 0, 1)`，退场 `160ms cubic-bezier(0.3, 0, 1, 1)`，仅动画化 `transform` 与 `opacity`。
- **静默原则**：无无意义的循环呼吸动画；仅在用户触发互动时响应，严格尊重 `prefers-reduced-motion`。

---

## 7. 禁用清单（Don'ts）

- 禁止使用紫蓝渐变、霓虹光斑或标题渐变字。
- 禁止使用三等分对称图标卡片网格或卡片左侧粗色条。
- 禁止使用纯黑 `#000000` 作为大面积页面背景。
- 禁止在 v1.0.0 官网正文将 v1.1.0 桌面小猫宣传为已上线能力。
