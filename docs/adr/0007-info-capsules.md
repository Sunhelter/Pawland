# ADR-0007：信息胶囊架构（天气与 AI 额度监控）

- 状态：已接受
- 日期：2026-12-01

## 背景

Phase 1 已落成 Windows 11 Fluent 2 风格的灵动岛收起态胶囊与展开态 Flyout 卡片骨架（ADR-0006），配置持久化与不存明文凭据的红线也已确立（ADR-0005）。Phase 2 需要接入 **天气** 与 **AI 额度监控** 两个信息胶囊，并满足以下工程约束：

1. **零门槛开箱即用**：天气默认无需申请 API Key，同时允许需要更高精度或国内线路的用户自备和风天气 Key。
2. **AI 额度全走 Web + 跨 Chromium 浏览器**：目标工具包含 **Gemini Web**、**WorkBuddy**、**OpenCode Go**、**Antigravity Web**；不强制用户安装官方 CLI 或逐个申请/维护 API Key，且不能像参考方案那样写死 Google Chrome，必须优先支持 **Microsoft Edge**，同时兼容 Chrome 与自定义 Chromium 目录。
3. **凭据与隐私红线**：和风天气 Key 与网页会话凭据均不得落入明文 `settings.json`，必须经 Windows DPAPI 加密保护；网络或浏览器不可用时优雅降级为带时间戳的本地缓存，不阻断主流程。
4. **分层可测性**：核心模型、解析器、缓存回退、CDP 协议编解码与聚合逻辑全部留在 `Pawland.Core`，可在不依赖 WPF 或真机的前提下通过 `Pawland.Tests` 完整单测；Win32 DPAPI 与本地浏览器路径发现归入 `Pawland.Native`。

## 决策

### 1. 凭据加密与本地缓存基础设施

- **`ISecretStore` 抽象在 `Pawland.Core`，DPAPI 实现在 `Pawland.Native`**：
  - `Pawland.Core` 定义 `ISecretStore`（按逻辑槽位键 `slot` 读写/删除字节或 UTF-8 密文），不依赖任何 Windows API。
  - `Pawland.Native` 实现 `DpapiSecretStore`，通过 `LibraryImport` 源生成 P/Invoke 调用 `CryptProtectData` / `CryptUnprotectData`（`CRYPTPROTECT_UI_FORBIDDEN`，当前用户作用域），密文按槽位独立原子写入 `%APPDATA%\Pawland\credentials\<hash>.bin`，不触碰 `settings.json`。
  - `PawlandSettings` / `IslandSettings` 只保存非敏感元信息（开关、天气源、城市、和风专属 Host、首选浏览器类型、自定义目录、启用的 AI 源及可选控制台地址），绝不包含 Key/Cookie/Token/Session 等敏感字段（持续受 `PawlandSettingsTests.SettingsModel_ContainsNoCredentialFields` 约束）。
- **离线磁盘缓存**：
  - 天气与 AI 额度快照按模块原子写入 `%APPDATA%\Pawland\cache\`（沿用 `JsonSettingsStore` 的临时文件 + 原子替换策略，源生成 `System.Text.Json` 序列化）。
  - 拉取失败、断网或浏览器未开启远程调试时，保留上次成功快照并在 UI 标注更新时间与错误摘要（`IsStale = true`），绝不把未知或失败误展示为 `0%` 或清空页面。

### 2. 天气胶囊（Open-Meteo 默认 + 和风天气自备 Key）

- **默认数据源：Open-Meteo**（免 Key）：
  - 实时天气与当日预报（温度、天气代码、今日高低温、降水概率/降水量、风速/风向）；
  - 城市搜索走 Open-Meteo Geocoding API，自动定位支持 IP 地理定位回退（失败时提示手动选择城市，不静默卡死）。
- **可选数据源：和风天气（QWeather，自备 Key）**：
  - 用户在设置中填写官方分配的专属 `*.qweatherapi.com` Host 与 API Key（Key 存入 `ISecretStore`，Host 经严格域名校验：仅允许 `https://` 或裸域名、后缀 `.qweatherapi.com`、无路径/端口/查询参数）。
  - 借鉴 `xiaotang-daozai` 的防超额机制：在本地持久化当月出站请求计数，超过月度上限（默认 5,000 次/月）或触发 401/429 时立即停止自动重试并提示用户切换回 Open-Meteo 或手动刷新；实况与逐日预报分层缓存，降低无效请求频率。
- **统一快照模型 `WeatherSnapshot`**：
  - 包含来源标识、城市名、当前温度（°C）、天气状态枚举与描述、今日最高/最低温、降水概览、风力概览、数据拉取时间 `FetchedAt` 与是否来自过期缓存。

### 3. AI 额度监控（全 Web + 通用 Chromium CDP）

- **通用 Chromium 远程调试（CDP）引擎**：
  - `Pawland.Native` 提供 `ChromiumBrowserLocator`，按优先级探测用户已开启原生远程调试的 Chromium 浏览器 `DevToolsActivePort` 文件：
    1. **Microsoft Edge**：`%LOCALAPPDATA%\Microsoft\Edge\User Data\DevToolsActivePort`（用户在 `edge://inspect/#remote-debugging` 开启）
    2. **Google Chrome**：`%LOCALAPPDATA%\Google\Chrome\User Data\DevToolsActivePort`（用户在 `chrome://inspect/#remote-debugging` 开启）
    3. **自定义目录**：支持用户在设置中指定自定义 Chromium `User Data` 目录或显式调试端口
  - `Pawland.Core` 基于 .NET 内置 `ClientWebSocket` 实现轻量只读 CDP 客户端（`IChromiumCdpClient`），零第三方 WebSocket 依赖；仅做页面匹配、会话提取或只读 DOM/同源接口查询，**绝不启动/关闭用户浏览器进程，不修改页面状态，不读取无关标签页内容**。
- **首批 4 个 Web 适配器与采集策略**：
  1. **Gemini Web**（`https://gemini.google.com/usage` 及 `/u/<n>/usage`）：通过 CDP 连接已打开的 Gemini 用量页读取会话 Cookie 与账号标识并经 DPAPI 保存，后续定时刷新直接走后台 HTTP 网页接口；会话过期时提示重新连接。
  2. **WorkBuddy**（`https://www.workbuddy.cn/profile/plans-usage#usage-detail`）：通过 CDP 匹配已登录的 WorkBuddy/CodeBuddy 页面，提取会话或页面内读取 `/billing/meter/get-user-resource-summary`，汇总剩余积分与资源包明细（支持 DPAPI 缓存会话静默刷新）。
  3. **OpenCode Go**（动态匹配 `https://opencode.ai/console/*/go`）：不硬编码具体组织 ID，自动识别当前已打开的 OpenCode Go 用量页（也允许用户在设置中保存自己的控制台页 URL），通过 CDP 只读提取滚动/周/月周期的剩余比例与重置时间。
  4. **Antigravity Web**（`https://antigravity.google.com/remote`，设置弹窗内 **Models & Usage** 面板）：无独立额度 URL，通过 CDP 匹配 `antigravity.google.com/remote` 页面，读取套餐名（如 `Google AI Pro`）与各模型分组（如 `Gemini Models`、`Claude and GPT models`）下的周/5 小时剩余百分比与刷新倒计时。
- **统一快照模型与多源聚合**：
  - `AiQuotaSnapshot` 表示单个来源的快照：`Provider`、`DisplayName`、`PlanName`、`AccountLabel`、`FetchedAt`、`Windows`（列表项含可选 `Group`、窗口标签、`RemainingPercent` 或 `RemainingAmount` + `Unit`、`ResetsAt` / `ResetInText`）。
  - 聚合器并发刷新已启用源并**隔离单源故障**（某一个源未登录、浏览器未开或超时，不影响其余源展示）；收起态胶囊展示所有启用源中百分比窗口的**最紧剩余比例**（等宽数字），展开态 Flyout 按源卡片展示分组进度条、分项明细、重置时间与手动刷新按钮。

### 4. UI 与性能边界（遵循 ADR-0006）

- 灵动岛收起态与展开态仍维持固定规整尺寸的原生 Acrylic 窗口，**禁止每帧改窗体尺寸**；仅在用户切换胶囊开关导致收起态槽位增减时按固定预设宽度档位更新，动画仍仅作用于内容淡入与位移。
- 数值（温度、百分比、倒计时、时间）统一启用 `Typography.NumeralAlignment="Tabular"` 等宽数字。
- 后台定时刷新使用 `PeriodicTimer` 异步执行，不占用 UI 线程；小猫/岛体隐藏或退出时取消 `CancellationToken` 并停止轮询，保持空闲零功耗。

## 备选方案与取舍

- **为 OpenCode Go / Antigravity / WorkBuddy 分别接入 API Key、官方 CLI 与独立 OAuth 授权**：需要用户分别维护 Key、安装并验证签名 CLI、维护多套差异极大的接入流程；统一走 Chromium CDP（优先 Edge）后用户只需在常用浏览器里保持登录并开启远程调试即可，接入体验一致且不增加额外外部工具依赖。
- **引入第三方 WebSocket / Playwright / Puppeteer 库**：体积大、依赖重，且会额外拉起浏览器或驱动进程；`DevToolsActivePort` + .NET 内置 `ClientWebSocket` 足够轻量，且完全满足只读采集需求。
- **把和风天气 Key 或 Cookie 放进 `settings.json`**：违反 ADR-0005 与 `AGENTS.md` 安全红线，直接否决。

## 后果

- **优点**：Edge 与 Chrome 用户均可零 API Key 接入 4 个常用 AI Web 额度；天气默认免配置且兼容和风自备 Key；Core/Native 职责边界清晰，全部解析/缓存/计数/聚合逻辑可在 CI 离线单测；敏感凭据全量走 DPAPI 加密。
- **代价**：CDP 采集依赖用户手动在 `edge://inspect/#remote-debugging`（或 Chrome 对应页面）开启远程调试，且依赖站点网页结构或内部接口的稳定性（需通过良好的解析容错、过期缓存回退与清晰错误文案兜底）。
- **开源合规**：本方案在和风天气专属 Host 校验、月度请求计数保护、CDP `DevToolsActivePort` 连接思路与 WorkBuddy 积分接口路径上参考了 `xiaotang-daozai`（MIT），同步在 `THIRD_PARTY_NOTICES.md` 中补充声明。

## 变更记录

- 2026-12-02：`Pawland.Native` 侧落地 DPAPI 凭据存储与 Chromium 端口探测，实现细节补充如下：
  - `DpapiSecretStore` 的密文文件名固定为 `<sha256(槽位名)>.bin`（小写十六进制），槽位名只作哈希输入，不参与路径拼接；明文加密前加 1 字节格式版本，使空凭据也能走 DPAPI，读取时校验并剥离。
  - 加密解密统一使用默认应用级熵 `Pawland.SecretStore.v1`，提供不同熵的实例无法互相解密；读写删在实例内串行，落盘走「同目录唯一 `.tmp` + 刷盘 + `File.Move(overwrite)`」，写入超过 1 MB 的密文直接失败，避免写出自己读不回的文件。
  - `ChromiumBrowserLocator` 的候选顺序为「用户选择的浏览器 → 另一款默认浏览器」，自定义目录只认用户填写的路径、不回退；端口文件用共享读写方式打开，被独占时单列 `PortFileUnreadable` 而不是误报未开启远程调试；端口文件超过 4 KB 或内容为空归为格式无效，`DevToolsActivePort` 只接受 `(1024, 65535]` 的端口与 `/devtools/browser/<36 位 UUID>`。
- 2026-12-02：`Pawland.Core` 落地通用 CDP 客户端与四源 AI 额度采集（Phase 2 核心层）：
  - 端点抽象的 `IChromiumEndpointResolver` 只产出本机回环的 `ws` 地址，非回环或非 WebSocket 一律在 `ChromiumEndpointResult.Found` 处拒绝——远程调试端口没有鉴权，连到非本机等于把浏览器会话交出去。
  - `CdpJsonRpcChannel` 负责分配递增 `id`、按 `id` 匹配响应、把事件通知（无 `id`）直接丢弃、把 `error` 翻译成 `CdpCommandException`；单条消息上限 2 MB（超限立即失败而不是撑大内存），单条指令默认 20 秒超时，读取任务失败后所有在途指令以同一异常结束，避免调用方悬挂。
  - `WebSocketCdpClient` 只暴露 `GetTargets` / `AttachToTarget`（`flatten: true`）/ `DetachFromTarget` / `GetCookies` / `Evaluate`（`returnByValue` + `awaitPromise`）五个只读动作；断开只 detach 会话，不关闭标签页，也不提供导航或写入入口。
  - 四个适配器的页面匹配固定为：Gemini `/usage` 与 `/u/<数字>/usage`、WorkBuddy `workbuddy.cn/profile/plans-usage` 与 `codebuddy.cn` 任意页、OpenCode `/console/<组织>/go`（自定义地址非空时改为精确匹配该页）、Antigravity `/remote`。解析全部拆成静态纯函数，可直接用合成 JSON / 文本离线单测。
  - 会话只写 `ISecretStore`：Gemini 仅保存 `.google.com` 与 `.gemini.google.com` 两域的 Cookie 与脱敏邮箱（`SecretSlots.GeminiSession`）；WorkBuddy 保存同源 Cookie 与站点根地址（`SecretSlots.WorkBuddySession`），接口返回 401 时再走 CDP 同源 `fetch` 重新取会话。OpenCode 与 Antigravity 不落任何凭据。
  - `AiQuotaCapsuleService` 单源 30 秒超时、按来源隔离异常；失败时回退该来源上次成功快照并保留原始 `FetchedAt`、标记 `IsStale = true`，缓存只写成功快照；并发刷新沿用天气胶囊的共享 `PendingRefresh` + 等待方引用计数，每个调用方按自身令牌独立取消。
- 2026-12-02：OpenCode Go 改为走官方额度接口，移除该源的 CDP 文本解析：
  - `GET https://opencode.ai/inference/go/v1/usage`（Bearer 个人 API Key）返回 `rolling` / `weekly` / `monthly` 的 `percent`（**已用**百分比 0–100）与 `resetsAt`；快照统一按剩余比例表达，写入前换算为 `100 - percent`。
  - 该接口没有独立的订阅续期信息，月度额度重置时刻只保留在 `monthly` 窗口的 `ResetsAt` 上，不额外引入续期字段；`status` 为 `rate-limited` 且缺 `percent` 时按已用满处理。
  - Key 存入 `SecretSlots.OpenCodeGoApiKey`（DPAPI 加密），不落 `settings.json`；401 提示 Key 失效、403 透出服务端的 `error.message`、429 提示限流。
  - 同步删除已失效的 `AiQuotaSettings.OpenCodeConsoleUrl` 与 `SecretSlots.OpenCodeGoSession`，避免留下不再起作用的配置与槽位。
  - 该接口不提供套餐档位（Go / Go Plus）与账户余额，故 `PlanName` 与信用额度字段留空，不用猜测值填充。
- 2026-12-02：WorkBuddy 积分解析按真实接口响应校正：
  - 汇总接口 `POST /billing/meter/get-user-resource-summary` 的真实结构为 `{ code, msg, requestId, data: { Packages[], TotalCredits, SubscriptionPackageName, CreditGroups[] } }`，额度字段是 `CycleTotalCapacity` / `CycleRemainCapacity`（字符串形式的数值），单位 `credits`。
  - `Packages`（按积分包）与 `CreditGroups`（按 `plan_base` / `plan_bonus` / `addon` / `benefit` 分类）是同一笔额度的两种视图，两者求和一致；只取 `CreditGroups` 生成窗口，避免同一额度被算两次。
  - 标签直接用分组自带的 `Name`（接口已给中文名），接口给几项就展示几项，包括当前为 0 的类别；不做 `TotalCredits`、`Packages` 或 `used/total` 反推等兜底，避免用推测值替代接口字段。
- 2026-12-02：Gemini 用量页解析按真实页面校正：
  - 该页是纯 DOM 渲染，页面脚本里没有可用的结构化 JSON，额度只有「当前用量」与「每周限额」两段，百分比是**已使用**，重置信息是时间点（`15:36`、`12月8日13:36`）而不是倒计时。
  - 窗口标签取自额度块首行的页面原文，不翻译成「5 小时」这类需要推断的文案。
  - 时间点按当天 / 当年补齐时区与日期，已过则顺延到次日 / 次年，避免展示已经过去的重置时刻。
  - 套餐名取页面上单独一行的 `Pro` / `PRO`；页面不提供邮箱，账号栏位留空，不从昵称推测。
- 2026-12-02：Antigravity 的 Models & Usage 面板解析按真实页面校正：
  - `/remote` 是对话页，整页 `innerText` 会混进对话正文（正文里也可能出现 `Weekly Limit Remaining` 这类字样），改为在页面内定位同时包含「Models & Usage」「Your plan:」「Weekly Limit Remaining」的最小容器，只解析该容器文本；整页直读会多出无归属的 0% 窗口。
  - 套餐名只取「Your plan:」后面那一段；面板里的「You can upgrade to a Google AI Ultra plan」是升级建议，不能当成当前套餐，否则会把 Pro 误读为 Ultra。
  - 额度按面板原文的 `Weekly Limit Remaining` / `Five Hour Limit Remaining` 两段识别，窗口标签直接使用原文，不做翻译；刷新文案（`it will fully refresh in 6 days, 4 hours`）换算成重置时刻，没有刷新文案的窗口（如仅 `100%`）不填重置时间。
- 2026-12-02：额度窗口新增重置倒计时与精度标记：
  - `QuotaWindow` 增加 `ResetCountdown` 与 `ResetPrecision`（`Unknown` / `Day` / `Hour` / `Minute` / `Second`），界面据精度决定倒计时怎么展示。
  - OpenCode Go 的 `resetsAt` 是接口 ISO 时间戳，标记 `Second`；Gemini 与 Antigravity 只有页面文案（`15:36`、`in 6 days, 4 hours`），分别标 `Minute` / `Hour`，倒计时按该精度向下取整，不展示页面并未提供的秒级精度。
  - 窗口已用满且页面没有刷新文案时（例如 Antigravity 的 `Five Hour Limit Remaining 100%`），重置时刻、倒计时与精度全部留空，不补猜测值。
- 2026-12-02：两个页面的界面语言差异按各自实际情况处理：
  - Gemini 界面跟随用户语言，且页面没有 `data-*`、aria 这类与语言无关的标识，class 名是构建期哈希，不能当选择器。改为按「含百分比 + 含时间点」定位额度块，块首行作为窗口标签（页面原文），含百分比的行取数值，含时间点的行取重置；标签随界面语言变化，不做翻译。
  - Gemini 用量页固定展示「已使用」（中文「已使用 7%」、英文 `7% used` 均已验证），因此默认按已使用换算，只有行内明确写「剩余 / remaining」时才把数值直接当剩余量，未知语言不会把方向弄反。Antigravity 固定展示剩余（`Weekly Limit Remaining`），沿用相反判断。
  - 时间点支持中文「12月8日13:36」、24 小时制「15:36」与英文「Dec 8, 1:36 PM」。
  - Antigravity 只有英文界面，保持英文关键词（`Weekly Limit Remaining` / `Five Hour Limit Remaining`），不引入多余的多语言分支。
  - 中文界面下页面只给到分钟（`15:36`、`12月8日13:36`），英文界面的 12 小时制同样只到分钟，因此这两处精度统一标 `Minute`；Gemini 会话过期时直接清空对应凭据槽位，避免继续用失效 Cookie 反复请求。
- 2026-12-02：Phase 2 收官，落地组合根、后台轮询与两块窗口的真实数据：
  - `Pawland.App/Capsules` 承担组合根职责：`CapsuleComposition` 装配 DPAPI 凭据、共享 `HttpClient`、城市搜索、浏览器定位器与两个服务；`NativeChromiumEndpointResolver` 把 `ChromiumBrowserLocator` 的探测结果直接转成 Core 的端点结果，端点仍由 `ChromiumDebugEndpoint.WebSocketUri` 拼装，不在这里重复拼地址。
  - 天气与额度的服务实例由组合根创建，切数据源时按「数据源 + 专属 Host」签名判断是否需要重建；和风缺合法 Host 时退回 Open-Meteo（`QWeatherProvider` 构造即校验 Host，退回比在运行期抛异常合适），设置页会同步提示当前实际使用的数据源。
  - `CapsulePollingHost` 用 `PeriodicTimer`（固定 20 秒判定一次「是否到期」）驱动刷新，真实节奏仍由服务自身的 `IsRefreshDue`（含失败退避）决定，因此改刷新间隔不需要重建定时器。两个胶囊各跑一条独立循环，开关关闭时只取消对应循环；退出时统一取消 `CancellationTokenSource`。
  - 启动顺序固定为「先 `RestoreFromCache()` 展示上次数据 → 再按到期判定首次刷新」，避免冷启动时卡片空白；所有刷新结果经 `Dispatcher.BeginInvoke` 回到 UI 线程，后台线程不直接触碰控件。
  - 收起态宽度改为查表的固定档位（仅有时间 136 / 时间+额度 184 / 时间+天气 196 / 三槽位 244 DIP），只在开关变化导致槽位增减时切换一次并重新居中；数据刷新只改文本，不动窗口尺寸。槽位与档位的映射抽到 `CapsuleLayout`（`Pawland.Core.Forms`），可离线单测。
  - 倒计时格式化成 `QuotaResetFormatter`：优先用 `ResetsAt` 与当前时刻实时换算（快照里的 `ResetCountdown` 只是采集时的存量，卡片开着不会自己减少），按 `ResetPrecision` 收敛到天/小时/分/秒，`Unknown` 且无重置时刻时返回空串由界面隐藏；已过重置时刻同样返回空串，交给「缓存时间」标注。
  - 额度卡片按来源分区，单源失败或过期只在该卡片内联展示原因；`WorkBuddy` 的积分窗口即使同时带百分比，也按「数值 + 单位」展示，因为积分口径下没有可信的配额上限，进度条会暗示一个不存在的刻度。
  - 设置页把和风 Host 的即时校验与落盘分开：输入时只更新提示，失焦才写配置，避免每敲一个字符写一次 `settings.json`；Key 只写 `DpapiSecretStore`，界面仅回显「已保存 / 未设置」，关闭窗口时清空密码框。任一配置保存后立即通知协调器重建数据源、同步槽位并触发一次手动刷新。
- 2026-12-02：两个信息胶囊改为默认关闭，并按范围触发刷新：
  - 原先 `WeatherCapsuleEnabled` / `AiQuotaCapsuleEnabled` 默认 `true`，应用启动即按到期判定发起首次刷新，AI 额度那边会直接探测并连接浏览器的远程调试端口——用户还没做任何配置就被连上浏览器，还会看到调试提示。默认值改为 `false`：开启前不产生任何出站请求、不探测端口，由用户在设置里显式打开。
  - 设置页保存改为携带 `CapsuleRefreshScope`：只有确实影响某个胶囊的改动才刷新它（改天气间隔不再顺带连一次浏览器），关闭窗口时的补存只落盘不刷新（`None`）。这样「保存即生效」不会变成「保存就连浏览器」。
