# Pawland — DESIGN.md

> 适用于 **Pawland**（C# + WPF + .NET 10 开源 Windows 桌面伴侣）官网及后续界面开发的极简编辑风设计规范。

---

## 1. 设计理念与视觉方向

- **风格定位**：极简瑞士编辑风（Minimalist Swiss-Editorial），以大量留白、暖纸张底色与 `1px` 细线分割替代厚重阴影与玻璃拟态。
- **核心隐喻**：桌面上的陪伴小猫（活跃）与屏幕边缘的灵动岛（克制），动效仅在交互时触发，呼应应用本身的“空闲 0% CPU”哲学。
- **语言与语气**：简体中文为主，克制、准确、无营销套话，技术参数直接用等宽字体呈现。

---

## 2. 色彩系统（Colors）

主色采用 **赤陶红（Terracotta）**，搭配 **暖米白纸张底色（Warm Cream Paper）** 与 **暖炭黑文字（Warm Charcoal Ink）**。

### 浅色模式（默认）

| 用途 | Token | 色值 | 说明 |
| :--- | :--- | :--- | :--- |
| 页面底色 | `surface` / `background` | `#FFF8F6` | 暖米白纸张背景 |
| 卡片 / 舞台容器 | `surface-container-lowest` | `#FFFFFF` | 纯白内层卡片 |
| 次级区域底色 | `surface-container-low` | `#FBF2F0` | 演示舞台与技术参数条 |
| 标签 / 胶囊底色 | `surface-container` | `#F5ECEA` | 选项卡槽位、技术栈标签 |
| 主强调色 | `primary` | `#9B2F00` | 主按钮、高亮标签、状态点 |
| 主强调悬浮色 | `primary-container` | `#C2410C` | 主按钮 Hover |
| 主文字 | `on-surface` | `#1E1B1A` | 标题与核心文案 |
| 次级文字 | `on-surface-variant` | `#59413A` | 正文、说明、次级标签（对比度 > 4.5:1） |
| 细线边框 | `outline-variant` | `#E1BFB5` | `1px` 卡片与区块分割线 |
| 灵动岛反色底 | `inverse-surface` | `#342F2E` | 边缘灵动岛胶囊、激活态 Tab |
| 灵动岛反色文字 | `inverse-on-surface` | `#F8EFED` | 灵动岛内部文字 |
| 灵动岛高亮图标 | `inverse-primary` | `#FFB59D` | 灵动岛内天气与 AI 额度图标 |

### 深色模式（扩展支持）

| 用途 | Token | 色值 |
| :--- | :--- | :--- |
| 页面底色 | `surface` | `#161312` |
| 容器底色 | `surface-container-low` | `#1E1B1A` |
| 主强调色 | `primary` | `#FFB59D` |
| 主文字 | `on-surface` | `#E9E1DF` |
| 细线边框 | `outline-variant` | `#59413A` |

---

## 3. 字体排版（Typography）

三字体协同：**DM Sans**（英文标题与数字）、**Noto Sans SC**（简体中文正文与界面标签）、**DM Mono**（技术栈、CPU 遥测、开源协议）。

| 层级 | 字体 | 字号 | 字重 | 行高 | 用途 |
| :--- | :--- | :--- | :--- | :--- | :--- |
| `display-lg` | DM Sans | `48px` | `700` | `56px` | 桌面端首屏主标题 |
| `display-lg-mobile` | DM Sans | `32px` | `700` | `38px` | 移动端首屏主标题 |
| `headline-lg` | DM Sans | `32px` | `600` | `40px` | 区块主标题 |
| `headline-md` | DM Sans | `24px` | `600` | `32px` | 重点特性卡片标题 |
| `title-md` | Noto Sans SC | `18px` | `600` | `26px` | 导航品牌名、小卡标题 |
| `body-lg` | Noto Sans SC | `16px` | `400` | `26px` | 首屏副标题、主卡片正文 |
| `body-md` | Noto Sans SC | `14px` | `400` | `22px` | 常规说明文案、页脚 |
| `label-lg` | Noto Sans SC | `14px` | `500` | `20px` | 按钮文字、导航链接、Tab |
| `label-sm` | Noto Sans SC | `12px` | `500` | `16px` | 触发胶囊、参数标签 |
| `mono-md` | DM Mono | `13px` | `500` | `18px` | `.NET 10`、CPU 占用、Eyebrow |

> 所有数字、温度与百分比指标均开启 `tabular-nums`，避免数值变化时发生横向抖动。

---

## 4. 布局与间距（Layout & Spacing）

- **容器宽度**：桌面端居中最大宽度 `1120px`，水平页面边距 `24px`。
- **间距基准**：严格遵循 `4px / 8px` 网格步长（`4px`、`8px`、`16px`、`24px`、`32px`、`64px`）。
- **网格优先**：特性区块采用不对称 12 列网格（左侧 `7` 列大卡 + 右侧 `5` 列双卡堆叠），移动端自动折叠为单列。

---

## 5. 圆角与层级（Shapes & Elevation）

- **扁平纸张层级**：不使用投影与毛玻璃模糊（`backdrop-blur`），通过 `surface` → `surface-container-low` → `surface-container-lowest` 与 `1px` `outline-variant` 边框区分边界。
- **圆角克制**：
  - 按钮、技术参数卡片：`4px`（`rounded-sm`）
  - 内容卡片、演示舞台：`8px`–`12px`（`rounded-md` / `rounded-lg`）
  - 灵动岛胶囊、形态切换器、触发标签：`9999px`（`rounded-full`）

---

## 6. 动效规范（Motion）

- **即时反馈**：按钮与 Tab 切换 `120ms ease-out`。
- **形态切换**：桌面小猫与灵动岛切换 `240ms cubic-bezier(0.2, 0, 0, 1)`，仅动画化 `transform` 与 `opacity`。
- **静默原则**：无任何无意义的循环呼吸动画；仅在用户触发互动时响应，尊重 `prefers-reduced-motion`。

---

## 7. 禁用清单（Don'ts）

- 禁止使用紫蓝渐变、霓虹光斑或标题渐变字。
- 禁止使用 `01 / 02 / 03` 装饰性序号徽章或卡片左侧粗色条。
- 禁止使用三等分对称图标卡片网格。
- 禁止使用纯黑 `#000000` 作为大面积背景。
