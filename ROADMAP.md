# Pawland 开发路线图（ROADMAP）

本路线图按「先完善灵动岛核心体验并上架 Microsoft Store v1.0.0、再以功能更新上线桌面小猫与进阶能力」的节奏推进。

---

## 已完成阶段（v0.0.1 – v0.2.x）

- [x] **Phase 0：工程基建与配置持久化（v0.0.1）**：四层工程拆分（ADR-0001）、系统托盘与原生菜单（ADR-0004）、`settings.json` 原子写入与日志按天自动清理（ADR-0005）。
- [x] **Phase 1：灵动岛骨架与形态机制（v0.1.0）**：原生 Acrylic 悬浮胶囊 / 自绘反向圆角刘海附着态 / 展开卡片、四边停靠与工作区自由移动、非激活置顶与全屏自动避让、二阶阻尼弹簧引擎与占位小猫形态切换骨架（ADR-0002、ADR-0006）。
- [x] **Phase 2：天气与模型用量胶囊（v0.2.0）**：接入 Open-Meteo（免 Key）与和风天气（专属 Host + DPAPI Key + 月度配额），以及 6 源模型用量监控（Gemini / Antigravity / Stitch / WorkBuddy / DeepSeek / OpenCode Go）与收起态单源轮播（ADR-0007）。
- [x] **Phase 2.5（模型用量闭环与工程统一）**：
  - [x] 篡改猴脚本本地回环桥接（`script/pawland-quota-bridge.user.js`，GreasyFork ID `608986`），凭据不离开浏览器，支持 `/settings` 可视化控制台、0 秒主动同步、排队触发倒计时与统一「Google 账号」聚合卡片（ADR-0008）。
  - [x] 全仓代码、注释与文案风格统一（[docs/coding-and-copy-standards.md](./docs/coding-and-copy-standards.md)）。

---

## Phase 2.5（已完成）：双路径位置架构与自动定位解耦（ADR-0007）

**目标**：完成「中国大陆内置对照表 + 其他地区公共服务源」双路径与独立自动定位服务的端到端落地，使天气与模型用量两大胶囊全部就绪。

- [x] **① Core 定位层与内置中国大陆区划坐标表**：离线生成并嵌入 2,849 条中国大陆区县级 `WGS-84` 坐标与拼音对照表，落地 `SystemLocaleProvider`、`MainlandRegionCatalog`、`OpenMeteoPlaceSearchService`、`IpWhoisLocationLookup` / `GeoJsLocationLookup`、`LocationSearchService` 与独立 `AutoLocationService`（状态机、6 小时缓存、单飞去重与双向纠偏）。
- [x] **② Core 天气层改造**：和风天气改为按 `WGS-84` 坐标反查官方 `LocationID`（`Provider` / `ProviderRemark` 缓存与硬失败不回退），Open-Meteo 直接复用基础位置坐标，`WeatherSettings` 与 `WeatherCapsuleService` 切换至统一 `LocationPlace` 与 `IAutoLocationService`。
- [x] **③ 彻底清理弃用旧代码与旧天气 UI**：先完整移除已废弃的在线行政区划目录（`McaRegionCatalogService`、`AdministrativeRegion`、`OpenMeteoGeocodingService`、`AutoLocationCacheState` 等）、`WeatherSettings` 旧区划字段、`WeatherCapsuleService` / `WeatherLocationResolver` 旧过渡重载，以及 `WeatherPage` 旧城市搜索框与底部 `StatusText`，将天气定位接入处收口为干净的未实现最小骨架，避免旧逻辑误导重写。
- [x] **④ App 层全新接入双路径定位与重写天气设置页**：在干净基线上接入 `CapsuleComposition` / `CapsuleCoordinator`（有消费方时按需探测，天气关闭时网络静默），重写 `WeatherPage` 单行可编辑 `CityBox`（大陆内置表优先 + 无命中防抖查其他地区）、`AutoCityRow` 订阅 `AutoLocationService` 状态与顶部浮层 `SettingsWindow.ShowHint`，并核对灵动岛末级短地名展示。

## Phase 3：灵动岛 UI 优化与 v1.0.0 上架前收口（v0.9.0）

**目标**：在桌面小猫正式建模前，将灵动岛的视觉展示、基础系统能力与界面完整度打磨至满足 Microsoft Store 首版上架标准。

- [x] **灵动岛收起态与展开态 UI 优化（ADR-0006）**：收起态完成悬浮胶囊与刘海附着态双形态、自动贴边吸附与单源轮播 / 全部铺开双展示模式；展开态完成两页幻灯片卡片、天气主卡与三列指标、6 列 Bento 模型用量积木网格与双环时间刻度、切页控件与降级空态。
- [x] **高 DPI 与停靠边界交互打磨**：补齐多屏缩放、贴边吸附边界与切页手感打磨，同步更新设计稿与文档。
- [x] **外观主题切换（ADR-0006）**：基于 Windows 11 Fluent 2 主题实现「跟随系统 / 浅色 / 深色」手动切换，覆盖设置窗口、灵动岛收起态与展开态卡片。
- [x] **开机自启动**：MSIX 打包环境接入 `Windows.ApplicationModel.StartupTask`（`windows.startupTask`），非打包/便携环境兼容当前用户 Windows 启动项。
- [x] **单实例防多开**：启动时检测已有实例，重复启动自动唤起现有实例设置窗口并退出新进程，避免多开岛体或本机回环桥接端口冲突。
- [x] **开发版与正式版隔离（`#if DEBUG`）**：使用 `#if DEBUG` 区分开发版与正式版，在设置页版本号、窗口标题与托盘文案标注开发标识，并隔离调试配置目录、单实例锁与本机回环桥接端口，避免与本机商店正式版或便携版冲突。
- [x] **配置文件夹自定义（便携版适配）**：在「通用设置」中支持自定义配置与数据存储目录（含浏览选择目录与恢复默认 `%APPDATA%\Pawland\`），满足便携版将配置随程序目录携带的需求。
- [x] **v1.0.0 界面无占位收口（面向商店审核）**：默认直接以灵动岛态启动；界面层隐藏占位小猫视图、通用设置页「桌面小猫」卡片、托盘「显示/隐藏小猫」入口与「陪伴外观」设置页，并清理设置页内面向未实现功能的「即将推出」占位控件与无引用样式（`Pawland.Pet` 与形态状态机底层代码保留，待 Phase 6 开放）。
- [x] **设置页引导与文案细节优化**：完善各配置页操作提示与引导说明（含和风天气「专属 Host」与「API Key」的控制台获取引导、数据来源声明随实际生效数据源切换），统一发版前交互细节与提示口径。

## Phase 4：官网重构与商店合规页（`website/`）

**目标**：按 v1.0.0 实际产品形态与全新 UI 设计重构官网（`pawland.yysubs.com`），替代当前占位页，并为 Microsoft Store 提审提供正式的产品主页与隐私政策页面。

- [x] **官网视觉重设计与设计稿归档**：基于 Phase 3 定型后的灵动岛实际画面与功能重新设计官网 UI，同步更新 `website/DESIGN.md` 与 `website/design/`（含首页 `pawland.html` 与隐私政策页 `privacy.html`）。
- [x] **真实功能展示与下载引导重构**：在 `website/`（Vue 3 + Vite + TypeScript）按 v1.0.0 真实能力重构页面，接入 `@yysubs/vue-fluent-kit` 并完成首页交互演示、不对称特性网格与双渠道下载引导（预留 Microsoft Store 直链与 v1.1.0 桌面小猫预告）。
- [ ] **隐私政策与商店合规页**：补齐独立隐私政策页面（供 Microsoft Store 提审填写）与支持入口，通过 `pnpm build` 并经 Cloudflare Workers 发布上线。

## Phase 5：v1.0.0 正式发布与 Microsoft Store 上架（v1.0.0）

**目标**：完成 MSIX 打包、商店提审与首版上架，建立稳定的商店分发与自动更新通道。

- [ ] **MSIX 打包与兼容性验证**：配置 x64 MSIX 打包工程（`runFullTrust`、`windows.startupTask`、应用图标与 Visual Assets），在 Windows 11 真机验证 `%APPDATA%\Pawland\` 读写、DPAPI 本地加密、`127.0.0.1` 回环桥接与开机自启动。
- [ ] **CI 构建与双渠道产物**：配置 GitHub Actions 自动构建 MSIX 上传包与便携 ZIP，规范版本号与 Release 发布流程。
- [ ] **Microsoft Store 提审与上架**：关联已上线的官网隐私政策页，准备商店描述、真机截图与年龄分级，完成端到端验收并提交审核上架；过审后在官网回填商店直链。

## Phase 6：桌面小猫本体上线（v1.1.0）

**目标**：v1.0.0 上架后，以功能更新形式逐步上线正式 2D 矢量桌面小猫，与灵动岛共享形态状态机（ADR-0002、ADR-0003）。

- [ ] **2D 矢量小猫视图**：按 [7paws](https://github.com/7wdn/7paws) 造型比例用 `Path` / `Ellipse` 绘制身体与配件，`TransformGroup` 驱动关节旋转，平涂配色；接入既有顶边弹簧吸附/拖离还原，重新开放「陪伴外观」设置页与小猫入口。
- [ ] **动作驱动**：在 `Pawland.Native` 实现 `WH_KEYBOARD_LL` / `WH_MOUSE_LL` + `Channel<T>` 异步分发，映射为抬爪、歪头、甩尾、打盹动作，支持隐私模式。
- [ ] **轮廓穿透与全屏置顶守卫**：按当前姿态输出屏幕空间包围盒驱动 `WM_NCHITTEST` 穿透，支持按住 `Alt` 临时接管拖拽/右键菜单，无边框全屏游戏下置顶不抢焦点。
- [ ] **回收与个性化**：关闭小猫时停止渲染并释放缓存；支持毛色切换（奶牛猫 / 三花猫）、键盘布局（65% / 98 / 104）、呼噜声开关与大小调节。

## Phase 7：进阶体验演进（v1.x+）

- [ ] **多屏与停靠定制**：支持跟随主屏或固定显示器、岛体缩放比例与水平偏移调节。
- [ ] **模型用量展示扩展**：支持已接入账号卡片拖动排序。
- [ ] **同一服务多账号**：改为「账号」一等公民（服务 + 备注 + 独立开关与独立凭据槽位），旧配置自动迁移成单账号。
- [ ] **便携版更新检查**：为非 Microsoft Store 便携版提供启动检查更新（商店版由 Microsoft Store 自动托管更新）。

---

## 已知问题

- **每个来源只能保存一个账号**：当前服务与凭据一一对应，同一服务无法同时保存多个账号（改造见 Phase 7）。
