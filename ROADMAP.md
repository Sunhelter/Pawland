# Pawland 开发路线图（ROADMAP）

本路线图按「先跑通最小骨架、再按需叠加模块」的节奏推进，每个阶段都有可直接日常使用的版本。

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
- [x] **形态骨架（占位小猫）**：用 2D 占位小猫跑通「自由拖拽 ↔ 顶边吸附成岛 ↔ 向下拖离还原」，吸附手感与 `WM_NCHITTEST` 穿透打磨到位后再换 Phase 3 的正式视图（ADR-0002）

## Phase 2：基础信息胶囊（v0.2.0，已完成）

**目标**：接入 AI 额度与天气两个信息胶囊，各自支持独立开关（ADR-0007）。

> 本阶段的后续体验补强见 Phase 2.5，当前已知局限见文末「已知问题」。

- [x] **AI 额度监控**：以通用 Chromium 远程调试（CDP，优先支持 Microsoft Edge，兼容 Chrome 与自定义目录）作为唯一浏览器入口，仅在「添加账号」时**一次性**读取已登录页面的会话（凭据经 DPAPI 保存），之后的后台错峰轮询与手动刷新全部走**纯 HTTP 刷新**，不再连接浏览器、不产生远程调试授权弹窗；采集 **Gemini Web / WorkBuddy / OpenCode Go / Antigravity Web / DeepSeek Web** 五个来源的当期额度、积分余额与消耗进度，收起态显示最紧周期剩余比例或余额，展开态给出分源/分组明细与重置时间
- [x] **天气**：默认使用免 Key 的 **Open-Meteo**，并支持自备 Key 的 **和风天气（QWeather）**（含专属 Host 校验、DPAPI 密钥保护与月度请求计数上限）；收起态以图标 + 温度呈现，展开态显示今日高低温、降水与风力概览；城市支持手动指定或自动定位，网络失败时展示上次缓存并标注更新时间

## Phase 2.5：信息胶囊体验补强与天气收尾（v0.2.x，进行中）

**目标**：将 Phase 2 合入后遗留的闭环与演进项拆为独立小 PR 逐项收敛；本阶段收尾后，模型用量与天气两大胶囊即全部就绪。

- [ ] **双路径位置架构与自动定位解耦（ADR-0007）**：拆分为「中国大陆内置对照表 + 其他地区公共服务源」两条路径，并将自动定位抽离为独立基础设施服务：
  - [x] ① **Core 定位层与内置中国大陆区划坐标表（PR #4）**：基于 `AreaCity-JsSpider-StatsGov`（MIT）离线生成并嵌入 2,849 条中国大陆区县级 `WGS-84` 坐标与拼音对照表，落地 `SystemLocaleProvider`、`MainlandRegionCatalog`、`OpenMeteoPlaceSearchService`、`IpWhoisLocationLookup` / `GeoJsLocationLookup`、`LocationSearchService` 与独立 `AutoLocationService` 状态机（`Idle / Locating / Resolved / Failed`、6 小时缓存、单飞去重与双向纠偏）
  - [ ] ② **Core 天气层改造**：和风天气改为按 `WGS-84` 坐标调用 `/geo/v2/city/lookup` 反查官方 `LocationID`（记入 `Provider` 与 `ProviderRemark` 并持久化缓存），Open-Meteo 直接复用基础位置坐标，`WeatherSettings` 与 `WeatherCapsuleService` 切换至统一位置模型并消费独立定位服务，移除 `dmfw.mca.gov.cn` 在线拉取与旧 `McaRegionCatalogService`
  - [ ] ③ **App 层接入**：更新组合根、调度器与设置页单行可编辑 `CityBox`（大陆内置表 + 其他地区接口）、`AutoCityRow` 订阅定位状态与顶部浮层 `SettingsWindow.ShowHint`（移除底部 `StatusText`），按有消费方时按需探测（天气默认开启、关闭后静默）并核对灵动岛末级短地名展示
- [x] **AI 额度篡改猴脚本桥接与去 CDP 化（ADR-0008）**：在独立 `script/` 目录发布篡改猴脚本（默认仅匹配 4 个 AI 站点 + 本地配对页，支持用户在篡改猴「用户匹配」中添加哔哩哔哩等常驻网页触发；脚本每分钟轮询本地 `GET /v1/bridge/plan` 按需刷新并预留 `accountId` 兼容多账号，根治 Google `SIDTS` 过期且零 Cookie 导出）；三步小 PR 已全部落地：① Core 本地回环桥接与快照摄入（PR #13） → ② Core 刷新计划端点 + `script/` 脚本 + App 宿主联调并发布 GreasyFork（PR #14，脚本地址 `https://greasyfork.org/zh-CN/scripts/608986`） → ③ 设置页改为篡改猴安装/一键配对/端口与状态展示，并彻底删除 CDP 代码与网页 Cookie 外部复放链路（PR #15）
- [x] **统一 Google 会话聚合与接入 Google Stitch（ADR-0008 演进）**：基于 `.google.com` 同域共享登录态，将 Gemini / Antigravity / Stitch 统一为单一「Google」账号入口与聚合卡片（引导勾选已开通服务），并新增 Google Stitch 今日积分额度监控；两步均已落地：① Core 层 `StitchWeb` 解析器、Google 家族辅助与篡改猴脚本 `0.2.0`（PR #16） → ② App 设置页统一 Google 添加弹窗与聚合卡片、Stitch/Google 矢量图标与灵动岛适配（PR #17）
- [x] **浏览器脚本设置页与主动同步（ADR-0008 演进）**：将「更新间隔」（默认 2 分钟，轮流更新已启用来源）迁入「模型用量」页，并根据脚本最近轮询时间与上报间隔计算卡片「立即刷新」触发倒计时；新增本地 `GET /settings` 壳页并由篡改猴脚本接管为统一可视化设置页（合并原 4 个菜单项），支持调整轮询间隔（默认 60 秒）、查看状态与同步日志，并按已接入账号直连触发即时同步；两步均已落地：① Core 层壳页、账号只读端点、轮询间隔上报与错峰门控（PR #18） → ② 脚本 `0.3.0` 可视化设置页与 WPF 设置页联动（PR #19，单菜单「打开脚本设置」、四个分区控制台、账号 0 秒直连同步与最近 30 条同步日志，模型用量页迁入更新间隔并新增「脚本设置」入口，账号卡片排队态接入按秒倒计时）
- [x] **全仓文案与注释风格统一**：编写 [docs/coding-and-copy-standards.md](./docs/coding-and-copy-standards.md) 规范，并按范围分批完成 `Pawland.Core`、`Pawland.Native`、`Pawland.Pet`、`Pawland.App`、`script/`、测试套件与活跃文档的代码、注释与文案统一整改及 `.editorconfig` 补全

## Phase 3：灵动岛 UI 优化与 v1.0.0 上架前收口（v0.9.0）

**目标**：在桌面小猫正式建模前，先把灵动岛的展示体验、基础系统能力与界面完整度打磨到满足 Microsoft Store 首版上架标准。

- [ ] **灵动岛收起态与展开态 UI 全面优化（ADR-0006）**：敲定收起态最终形态（刘海附着态与悬浮胶囊态的视觉比例、槽位排版、双环/数值展示与动效）与展开态 Flyout 卡片布局（日期时间、天气与模型用量模块的信息层级与交互细节）；补齐高 DPI 与停靠边界打磨，同步更新设计稿与文档口径
- [ ] **外观主题切换（ADR-0006）**：基于 Windows 11 Fluent 2 主题实现「跟随系统 / 浅色 / 深色」手动切换，覆盖设置窗口、灵动岛收起态与展开态卡片，并移除通用设置页的「即将推出」占位
- [ ] **开机自启动**：在 MSIX 打包运行环境接入 `Windows.ApplicationModel.StartupTask`（`windows.startupTask`），在非打包/便携环境兼容当前用户 Windows 启动项，与通用设置页对齐
- [ ] **单实例防多开**：进程启动时检测已有实例，重复启动自动唤起现有实例设置窗口并退出新进程，避免多开岛体或本机回环桥接端口冲突
- [ ] **v1.0.0 界面无占位收口（面向商店审核）**：默认直接以灵动岛态启动；界面层隐藏占位小猫视图、通用设置页「桌面小猫」卡片、托盘「显示/隐藏小猫」入口与「陪伴外观」设置页，同时清理设置页内面向未实现功能的「即将推出」占位控件（`Pawland.Pet` 与形态状态机底层代码继续保留，待 Phase 6 重新开放）

## Phase 4：官网重构与商店合规页（`website/`）

**目标**：按 v1.0.0 实际落地的产品形态与全新 UI 设计重构官网（`pawland.yysubs.com`），替代当前占位页，并为 Microsoft Store 提审提供正式的产品主页与隐私政策页面。

- [ ] **官网视觉重设计与设计稿归档**：基于 Phase 3 定型后的灵动岛实际画面与功能重新设计官网 UI，同步更新 `website/DESIGN.md` 与 `website/design/`
- [ ] **真实功能展示与下载引导重构**：在 `website/`（Vue 3 + Vite + TypeScript）按 v1.0.0 实际能力重构页面（灵动岛刘海附着/悬浮胶囊与展开卡片、天气服务、模型用量与篡改猴脚本桥接、Windows 本地加密与零数据上传说明），预留 Microsoft Store 与 GitHub Release 下载入口及桌面小猫后续更新预告
- [ ] **隐私政策与商店合规页**：补齐独立隐私政策页面（供 Microsoft Store 提审填写）与问题反馈/支持入口，对齐全仓术语与 `「」` 引号规范，通过 `pnpm build` 并经 Cloudflare Workers 发布上线

## Phase 5：v1.0.0 正式发布与 Microsoft Store 上架（v1.0.0）

**目标**：完成 MSIX 打包、商店提审与首版上架，建立稳定的商店分发与自动更新通道。

- [ ] **MSIX 打包与兼容性验证**：配置 x64 MSIX 打包工程（`runFullTrust`、`windows.startupTask`、应用图标与 Visual Assets），在 Windows 11 真机验证打包环境下的 `%APPDATA%\Pawland\` 读写、DPAPI 本地加密、`127.0.0.1` 回环桥接与开机自启动
- [ ] **CI 构建与双渠道产物**：配置 GitHub Actions 自动构建 MSIX 上传包与便携 ZIP，规范版本号与 Release 发布流程
- [ ] **Microsoft Store 提审与上架**：关联已上线的官网隐私政策页，准备商店应用描述、真机截图与年龄分级，完成端到端验收并提交审核上架；过审后在官网回填商店直链

## Phase 6：桌面小猫本体上线（v1.1.0，原 Phase 3）

**目标**：v1.0.0 上架后，以功能更新形式逐步上线正式 2D 矢量桌面小猫，把占位视图替换为正式实现，形态模型与岛态共用（ADR-0002、ADR-0003）。

- [ ] **2D 矢量小猫视图**：按 [7paws](https://github.com/7wdn/7paws) 的造型比例用 `Path` / `Ellipse` 绘制身体与配件，`TransformGroup` 驱动关节旋转，平涂配色；接入既有状态机与顶边弹簧吸附/拖离还原，重新开放「陪伴外观」设置页与小猫显示入口
- [ ] **动作驱动**：在 `Pawland.Native` 实现 `WH_KEYBOARD_LL` / `WH_MOUSE_LL` + `Channel<T>` 异步分发，映射为关节旋转角度（抬爪、歪头、甩尾、打盹）；逐帧只改 `Transform`，支持隐私模式
- [ ] **轮廓穿透与全屏置顶守卫**：按当前姿态输出屏幕空间包围盒驱动 `WM_NCHITTEST` 穿透，支持按住 `Alt` 临时接管拖拽/右键菜单，无边框全屏游戏下保持置顶不抢焦点
- [ ] **回收与个性化**：关闭小猫时停止渲染循环并释放视图缓存；支持内置毛色切换、键盘布局（65% / 98 / 104）、呼噜声开关与大小调节

## Phase 7：进阶体验演进（v1.x+）

**目标**：在灵动岛与桌面小猫稳定运行后，按需迭代多屏定制、用量视图扩展与多账号能力。

- [ ] **多屏与停靠定制**：支持跟随主屏或固定显示器、岛体缩放比例与水平偏移调节
- [ ] **模型用量展示扩展**：补齐展开态「数值」展示风格，以及账号卡片拖动排序（同步决定展开态卡片与收起态轮播顺序）
- [ ] **同一服务多账号**：取消每个来源只能存一份凭据的限制，改为「账号」一等公民（服务 + 备注 + 独立开关），每条账号一个凭据槽位；账号卡片、错峰轮询、岛内轮播与「固定来源」都按账号，旧配置自动迁移成单账号
- [ ] **便携版更新检查**：为非 Microsoft Store 的便携版提供启动检查更新（商店版由 Microsoft Store 自动托管更新）

---

## 已知问题

- **每个来源只能保存一个账号**：服务与凭据一一对应，同一服务无法同时保存多个账号（多账号改造见 Phase 7）。
