# Pawland 开发路线图（ROADMAP）

本路线图按“先跑通最小骨架、再按需叠加模块”的节奏推进，每个阶段都有可直接日常使用的版本。

---

## Phase 0：仓库与工程初始化（v0.0.1）

**目标**：建立干净的 .NET 10 + WPF 多项目解决方案与开发基础设施。

- [x] 初始化 Git 仓库，配置 `.gitignore`、`.editorconfig`、`LICENSE`（MIT）与 `THIRD_PARTY_NOTICES.md`
- [x] 创建 `Pawland.sln` 及 4 个核心工程：`Pawland.Core`、`Pawland.Native`、`Pawland.App`、`Pawland.Pet` + `Pawland.Tests`
- [x] 记录架构决策：分层与依赖（ADR-0001）、形态模型（ADR-0002）、小猫视图层（ADR-0003）
- [x] 实现基础系统托盘图标（显示/隐藏小猫、打开设置、退出）
- [x] 实现本地配置持久化（`%APPDATA%\Pawland\settings.json`，基于 `System.Text.Json`）（ADR-0005）

## Phase 1：灵动岛最小可用骨架（v0.1.0）

**目标**：做出位于屏幕顶边的灵动岛外壳，交互跟手、不抢前台焦点。

- [x] **非激活原生亚克力岛窗**：`WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW` + Windows 11 原生 Acrylic（`DWMSBT_TRANSIENTWINDOW`）与原生圆角，收起胶囊与展开 Flyout 固定规整尺寸、平滑淡入/位移切换（ADR-0006）
- [x] **透明穿透宿主（小猫本体）**：异形透明窗口 + `WM_NCHITTEST` 轮廓包围盒穿透，供小猫本体态使用，轮廓外返回 `HTTRANSPARENT`
- [x] **二阶阻尼弹簧引擎**：在 `Pawland.Core` 实现固定子步长 `Spring` 物理模型，驱动小猫拖拽吸附/归位位移与交互动效，并在收敛后停止渲染循环
- [x] **智能避让与收起**：通过 `SetWinEventHook(EVENT_SYSTEM_FOREGROUND)` 实现切窗自动收起，及全屏/指定应用遮挡时自动贴边隐藏
- [x] **基础常驻态与 Fluent 2 视觉基线**：收起态胶囊显示时间（等宽数字），悬停平滑弹出原生 Acrylic 展开卡片框架；设置窗口启用 `.NET 10` WPF 原生 Fluent 主题 + Mica（ADR-0006）
- [x] **形态骨架（占位小猫）**：用 2D 占位小猫跑通“自由拖拽 ↔ 顶边吸附成岛 ↔ 向下拖离还原”，吸附手感与 `WM_NCHITTEST` 穿透打磨到位后再换 Phase 3 的正式视图（ADR-0002）

## Phase 2：基础信息胶囊（v0.2.0，已完成）

**目标**：接入 AI 额度与天气两个信息胶囊，各自支持独立开关（ADR-0007）。

> 本阶段的后续体验补强见 Phase 2.5，当前已知局限见文末「已知问题」。

- [x] **AI 额度监控**：以通用 Chromium 远程调试（CDP，优先支持 Microsoft Edge，兼容 Chrome 与自定义目录）作为唯一浏览器入口，仅在「添加账号」时**一次性**读取已登录页面的会话（凭据经 DPAPI 保存），之后的后台错峰轮询与手动刷新全部走**纯 HTTP 刷新**，不再连接浏览器、不产生远程调试授权弹窗；采集 **Gemini Web / WorkBuddy / OpenCode Go / Antigravity Web / DeepSeek Web** 五个来源的当期额度、积分余额与消耗进度，收起态显示最紧周期剩余比例或余额，展开态给出分源/分组明细与重置时间
- [x] **天气**：默认使用免 Key 的 **Open-Meteo**，并支持自备 Key 的 **和风天气（QWeather）**（含专属 Host 校验、DPAPI 密钥保护与月度请求计数上限）；收起态以图标 + 温度呈现，展开态显示今日高低温、降水与风力概览；城市支持手动指定或自动定位，网络失败时展示上次缓存并标注更新时间

## Phase 2.5：信息胶囊体验补强（v0.2.x）

**目标**：将 Phase 2 合入后遗留的闭环与演进项拆为独立小 PR 逐项收敛。

- [ ] **IP 自动定位 → 坐标与天气闭环**：基于已落地的 `ItdogIpCityLookup` 出口 IP 城市名，接通 Open-Meteo / 和风城市地理编码与自动刷新闭环（含匹配失败回退与缓存）
- [x] **AI 额度篡改猴脚本桥接与去 CDP 化（ADR-0008）**：在独立 `script/` 目录发布篡改猴脚本（默认仅匹配 4 个 AI 站点 + 本地配对页，支持用户在篡改猴「用户匹配」中添加哔哩哔哩等常驻网页触发；脚本每分钟轮询本地 `GET /v1/bridge/plan` 按需刷新并预留 `accountId` 兼容多账号，根治 Google `SIDTS` 过期且零 Cookie 导出）；三步小 PR 已全部落地：① Core 本地回环桥接与快照摄入（PR #13） → ② Core 刷新计划端点 + `script/` 脚本 + App 宿主联调并发布 GreasyFork（PR #14，脚本地址 `https://greasyfork.org/zh-CN/scripts/608986`） → ③ 设置页改为篡改猴安装/一键配对/端口与状态展示，并彻底删除 CDP 代码与网页 Cookie 外部复放链路（PR #15）
- [x] **统一 Google 会话聚合与接入 Google Stitch（ADR-0008 演进）**：基于 `.google.com` 同域共享登录态，将 Gemini / Antigravity / Stitch 统一为单一「Google」账号入口与聚合卡片（引导勾选已开通服务），并新增 Google Stitch 今日积分额度监控；两步均已落地：① Core 层 `StitchWeb` 解析器、Google 家族辅助与篡改猴脚本 `0.2.0`（PR #16） → ② App 设置页统一 Google 添加弹窗与聚合卡片、Stitch/Google 矢量图标与灵动岛适配
- [ ] **灵动岛收起态视觉定型与细节打磨**：敲定收起态最终形态（维持当前「平台图标 + 百分比」或按 ADR-0006 切换为 22px 双环）并统一文档与实现口径；补齐高 DPI 与多场景边界交互打磨

## Phase 3：小猫本体实现（v0.3.0）

**目标**：把 Phase 1 的占位小猫替换为 2D 矢量实现，形态模型与岛态共用。

- [ ] **2D 矢量小猫视图**：按 [7paws](https://github.com/7wdn/7paws) 的造型比例用 `Path` / `Ellipse` 绘制身体与配件，`TransformGroup` 驱动关节旋转，平涂配色；替换占位视图时状态机与吸附判定不动
- [ ] **动作驱动**：在 `Pawland.Native` 实现 `WH_KEYBOARD_LL` / `WH_MOUSE_LL` + `Channel<T>` 异步分发，映射为关节旋转角度（抬爪、歪头、甩尾、打盹）；逐帧只改 `Transform`，支持隐私模式
- [ ] **轮廓穿透与全屏置顶守卫**：按当前姿态输出屏幕空间包围盒驱动 `WM_NCHITTEST` 穿透，支持按住 `Alt` 临时接管拖拽/右键菜单，无边框全屏游戏下保持置顶不抢焦点
- [ ] **回收与个性化**：关闭小猫时停止渲染循环并释放视图缓存；支持内置毛色切换、键盘布局（65% / 98 / 104）、呼噜声开关与大小调节

## Phase 4：体验打磨与正式发布（v1.0.0）

**目标**：完善多屏适配、视觉细节与分发体验。

- [ ] **开机自启动**：将 `Startup.RunAtStartup` 接入当前用户 Windows 启动项，与通用设置页对齐
- [ ] **多屏与停靠位置**：支持跟随主屏或固定显示器、岛体缩放比例与水平偏移调节
- [ ] **外观主题切换**：基于 Windows 11 Fluent 2 主题提供跟随系统 / 浅色 / 深色切换（ADR-0006）
- [ ] **同一服务多账号**：取消每个来源只能存一份凭据的限制，改为「账号」一等公民（服务 + 备注 + 独立开关），每条账号一个凭据槽位；账号卡片、错峰轮询、岛内轮播与「固定来源」都按账号，旧配置自动迁移成单账号
- [ ] **打包与分发**：配置 GitHub Actions 自动构建、便携 ZIP 与安装包发布、启动检查更新

---

## 已知问题

- **每个来源只能保存一个账号**：服务与凭据一一对应，同一服务无法同时保存多个账号（多账号改造见 Phase 4）。
