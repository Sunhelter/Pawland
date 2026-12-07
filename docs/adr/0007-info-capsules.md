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
  - 聚合器并发刷新已启用源并**隔离单源故障**（某一个源未登录、浏览器未开或超时，不影响其余源展示）；收起态胶囊展示所有启用源中百分比窗口的**最紧窗口的已用比例**（等宽数字，与双环弧长、三档语义色同一口径；快照内部仍以剩余比例存储），展开态 Flyout 按源卡片展示分组进度条、分项明细、重置时间与手动刷新按钮。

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
- 2026-12-02：基于 UI 设计定稿补充第 5 源、展示分类、错峰轮询与收起态轮播策略：
  - **5 源两类展示分类**：
    - **额度百分比类（3 源）**：`Gemini Web`、`OpenCode Go`、`Antigravity Web`。灵动岛（收起态附着/胶囊与展开态卡片）采用双层运动圆环（外环 5 小时滚动、内环每周）展示，设置页采用横向进度条展示详细配额与重置时间。
    - **余额/积分类（2 源）**：`WorkBuddy`（积分余额，含赠分）、新增 **`DeepSeek Web`**（通过 CDP 采集 `https://platform.deepseek.com/usage`，读取账户余额及按时间段的用量统计，免填 API Key），在灵动岛展开态以紧凑余额/用量卡片展示。
  - **错峰轮询（Staggered Polling）**：
    - 后台定时刷新由每周期并发全量拉取演进为**按源错峰轮询**——默认每 **2 分钟**（可配置）仅刷新队列中的下 1 个已启用 AI 源（5 源全轮完一轮约 10 分钟），兼顾数据持续新鲜与单源低频防限流；用户手动刷新时仍支持单源或全量立即拉取。
  - **收起态单源轮播（替代“最紧剩余比例”）**：
    - 收起态 AI 槽位改为展示单个已启用来源，支持两种模式：**按最新更新切换（默认）**——每当某个源完成错峰刷新时平滑切至该源，其余时间静默零重绘；以及**自定义间隔轮播**或**固定单源**。
    - AI 槽位设定固定 `MinWidth`，避免百分比（`84%`）、积分（`1,280分`）与余额（`¥24.5`）长度差异引发灵动岛宽度跳变。
  - **AI 额度设置页**：交互与配置项布局参考 `xiaotang-daozai`（MIT），提供浏览器类型/远程调试状态检测与引导、5 源独立开关、OpenCode Go API Key 掩码输入（DPAPI）、横向进度条明细与单源立即刷新/测试入口（落地代码时同步在 `THIRD_PARTY_NOTICES.md` 补充说明）。
- 2026-12-02：新增第 5 源 `DeepSeek Web`，采集与解析按真实页面联调校正（只读 CDP + 同源只读接口，不解析 DOM）：
  - 联调方式：通过浏览器 `DevToolsActivePort` 给出的本机 WebSocket 端点附加到已打开的 `https://platform.deepseek.com/usage` 页，只读枚举 `performance.getEntriesByType('resource')` 得到接口地址，再在页面内以只读 GET 取得响应样本。全程不导航、不写入页面、不关闭标签页；端点只接受本机回环。
  - 凭据位置是页面 `localStorage.userToken`（联调时确认存在），作为 `Authorization: Bearer <token>` 使用；只写 `SecretSlots.DeepSeekWebSession` 并经 `ISecretStore` 加密，不进 `settings.json` 与缓存。401 语义体现在响应体 `code = 40002`（`Missing Token`）：命中即清空槽位并提示重新登录，避免带着失效凭据反复请求。
  - 三个只读接口的真实结构与用法：
    - `GET /api/v0/users/get_user_summary`：`{ code, msg, data: { biz_code, biz_msg, biz_data } }`，`biz_data.normal_wallets[]` / `bonus_wallets[]` 的 `balance` 是字符串形式的金额，`total_costs[].amount` 是累计消费；`currency` 为 `CNY`。成功时 `code` 与 `biz_code` 都为 `0`。
    - `GET /api/v0/usage/by_api_key/amount?start=<unix秒>&end=<unix秒>&tz=<UTC偏移秒>`：`biz_data` 给出 `start` / `end` / `bucket` / `series[].buckets[].usage`，用量字段名按接口原文保留（`RESPONSE_TOKEN`、`REQUEST`、`PROMPT_CACHE_HIT_TOKEN`、`PROMPT_CACHE_MISS_TOKEN`）；`function_series[].buckets[].usage.FUNCTION_CALL` 另带 `unit`。
    - `GET /api/v0/usage/by_api_key/cost?...`：`biz_data.data[].currency` 与 `series[].buckets[].cost`（字符串金额）给出同时段的消费。
  - 区间按页面同款口径构造：当地零点到次日零点，`tz` 取当前时区相对 UTC 的秒数（GMT+8 为 `28800`），页面提示所有日期按 GMT+8 显示且数据可能延迟 5 分钟。过宽区间（联调时试过一个月）返回 `biz_code = 1` / `INVALID_PARAM`，不做区间猜测，固定用「今天」；时段标签由接口自带的 `start` / `end` 推导，接口未给时间则不填。
  - 解析全部拆成静态纯函数：钱包与累计消费转成余额窗口，时段用量按接口字段名动态累加成窗口（指标名不翻译），单位取接口 `currency` 或由字段名给出（`REQUEST` 为「次」、`TOKEN` 为「Tokens」）；失败、缺字段、非有限数与错误码都返回带中文原因的失败快照，不把未知金额当成 0。
  - 离线单测使用上述联调响应的脱敏样本（API Key 名称与 tracking id 已打码），覆盖余额、时段用量、错误码、会话失效清槽与浏览器不可用引导。

- 2026-12-02：`Pawland.App` 接入信息胶囊与后台调度：
  - 组合根 `CapsuleComposition` 统一装配 `DpapiSecretStore`（`PawlandPaths.CredentialsDirectory`）、共享 `HttpClient`、Chromium 端点解析器、天气服务与五源额度服务；由 `App` 持有，Phase 2C 的设置窗口复用同一组实例。
  - `CapsuleCoordinator` 负责天气定时刷新、AI 错峰轮询与收起态轮播：天气与额度各一条 `PeriodicTimer` 循环，轮播在「按最新更新」模式下由刷新完成事件推进、自定义间隔模式由 `DispatcherTimer` 调用 `Tick`；岛体隐藏、全屏避让与退出时取消本会话令牌并停掉轮播定时器，重新可见后恢复。轮播状态由互斥锁串行化，后台刷新与 UI 定时器不会同时改它。
  - 双环窗口按标签语义挑选外环（5 小时 / 滚动）与内环（每周），Antigravity 多分组时取剩余最紧的分组；余额类来源展示主余额与至多两条辅助用量，失败或过期只展示中文原因与缓存时间，绝不写成 `0%`。
- 2026-12-02：浏览器采集（CDP）改为用户显式开启，默认关闭：
  - `AiQuotaSettings.BrowserCollectionEnabled` 默认 `false`。关闭时调度层不探测 `DevToolsActivePort`、不建立 CDP 连接、不读取任何标签页；WorkBuddy、DeepSeek、OpenCode Go 仍可用已保存的 DPAPI 会话或 API Key 刷新，Gemini 与 Antigravity 因为只有页面 DOM / 面板文本，整轮跳过刷新，仅展示上次缓存并标记过期。
  - CDP 连接改为按需惰性建立：`AiQuotaFetchContext.GetCdpAsync` 只在来源确实需要时执行一次连接，本轮内复用；WorkBuddy / DeepSeek 有有效会话时刷新完全不经过浏览器，只有会话失效才连一次续期。连接预算限制在单源超时的一半，握手卡住时先拿到「连接超时」原因，来源仍有余量回退缓存。
  - 设置窗口新增「AI 额度采集」分组：采集开关、只读端口探测状态（只读 `DevToolsActivePort` 文件）、调试页地址复制、按已启用来源打开采集页面、重新检测。内置页（`edge://` / `chrome://`）无法从外部程序直接跳转，因此提供复制地址而不是强行拉起浏览器。
- 2026-12-02：修正 Gemini 与 Antigravity 的采集路径，确立「后台错峰轮询零 CDP 弹窗」原则（PR #11 修订）：
  - **问题**：PR #11 把 Gemini 直接标成 `BrowserOnly`，调度层在浏览器采集关闭时整轮跳过它，同时在开启采集时每个后台轮询周期都可能重新连接浏览器，用户在桌面端每隔几分钟就被远程调试授权弹窗打断一次。
  - **Gemini 改为「一次 CDP 取会话 + 后续纯 HTTP GraphQL 静默刷新」**（接口方案参考 `xiaotang-daozai`（MIT）记录的 Gemini Web GraphQL 用法，其来源为 CodexBar，出处见 `THIRD_PARTY_NOTICES.md`）：
    - 只有用户显式连接时才连一次 CDP，从已打开的 `gemini.google.com/usage`（含 `/u/<n>/usage`）读取登录邮箱与限定域 Cookie（仅 `.google.com` / `.gemini.google.com`），并要求命中 `SID` / `__Secure-1PSID` / `__Secure-3PSID` 之一，否则不写槽位；Cookie 与邮箱一起经 `ISecretStore` 加密存入 `SecretSlots.GeminiSession`，邮箱只用于拼 `authuser`，界面仍只展示脱敏账号。
    - 之后定时刷新与手动刷新都直接 `GET https://gemini.google.com/_/BardChatUi/graphql/schemas/GEMINI_WEB_GRAPHQL/executeQuery`，参数为固定的 `query_signature` / `variables` 与保存的 `authuser`；请求头带 `Cookie`、`Accept: application/json`、`Referer: https://gemini.google.com/usage`。
    - 携带 Cookie 的请求必须关掉自动重定向：`GeminiWebQuotaProvider.CreateHttpClient` 固定 `AllowAutoRedirect = false`，由来源逐跳校验，只放行同源 `https://gemini.google.com` 上的同一个 executeQuery 路径，最多 3 跳，其他目标一律中止并给出「已中止请求以免凭据被带到别处」。
    - 解析拆成静态纯函数：先剥 `)]}'` 前缀；响应以 `<` 开头、HTTP 401/403 或 GraphQL `errors[].extensions.status.code == 16` 判为会话失效并清空槽位；`code == 7` 判为无权限（不清槽，会话本身可用）；429 判为限流。
    - 窗口取自 `data.viewer.rpcs.getUsageInfo.pools[]`：`GXU_FIVE_HOURLY` → 「5 小时」、`GXU_WEEKLY` → 「本周」，`percentageUsed`（0–1 浮点）按 `(1 - used) * 100` 换算成剩余百分比，`gxu.windowRefreshesAt` 作为重置时刻并标 `Second`；`subscriptionTier == "TIER1"` 时套餐名填 `AI Pro`，其余档位留空不猜。
    - 旧的 `/usage` DOM 文本解析（额度块扫描、随界面语言变化的标题与方向词）与 `BrowserOnly => true` 一并删除：Gemini 现在属于「有 DPAPI 会话即可后台静默刷新」的来源，即使浏览器采集开关关闭，只要会话还在就继续参与错峰轮询。
  - **Antigravity 联调结论：可纯 HTTP 复放，改为与 Gemini 同一结构，不引入 CLI**：
    - 联调方式：开发者已登录并打开 `antigravity.google.com/remote`，经本机 `DevToolsActivePort` 附加到该页，只读枚举 `performance.getEntriesByType('resource')` 找到 `GetUserQuotaSummary`，再在页面内只读点击「设置 → Models」由 CDP 抓取真实请求与响应；全程不导航、不写入站点数据、不关闭标签页。
    - 接口：`POST https://aicode.clients6.google.com/$rpc/google.gca.aicode.v1alpha.JetskiRemoteAgentProxyService/GetUserQuotaSummary`，空 body，`Content-Type: application/json+protobuf`，带 `Origin: https://antigravity.google.com`、页面内置的公开 `x-goog-api-key`、`x-user-agent: grpc-web-javascript/0.1`、`x-goog-authuser: 0` 与 `Authorization: SAPISIDHASH <ts>_<sha1>`（同值再给 `SAPISID1PHASH` / `SAPISID3PHASH`）。
    - 复放验证：外部只用 Cookie 或 Cookie + API Key 都是 401；补上 `sha1("<ts> <SAPISID> <https://antigravity.google.com>")` 计算出的 `SAPISIDHASH` 得到 200。摘要按请求现算，因此不需要保存任何短期令牌，也不需要页面 JS 或 Antigravity CLI。
    - 因此改为：显式连接时连一次 CDP，从 `/remote`（含 `/remote/<id>` 子路径）读取 `.google.com` 域 Cookie（要求命中 `SID` / `__Secure-1PSID` / `__Secure-3PSID` 之一且含 `SAPISID`），经 `ISecretStore` 存入 `SecretSlots.AntigravityWebSession`；之后定时与手动刷新全部走纯 HTTP，`BrowserOnly` 不再为真，Antigravity 重新参与后台错峰轮询。
    - 解析同 Gemini 一样拆静态纯函数：响应形态为 `[[[null, [groups], "说明"]]]`，每组是「额度行数组 + 分组名 + 说明」，行的字段为 `[id, 标签, 窗口类型, 剩余比例(0–1), null, [重置 Unix 秒], 说明文案]`，直接换算成剩余百分比并标 `Second`；接口不给套餐名与账号，`PlanName` 与账号栏留空、不猜。
    - 旧的 Models & Usage 面板 DOM 文本解析与 `QuotaTextLines` 随之删除，避免留下两套互相矛盾的口径。
  - **后台零 CDP 落实在上下文层，而不是各来源自觉遵守**：
    - `AiQuotaFetchContext.AllowInteractiveBrowserConnect` 为 `false` 时，`GetCdpAsync` 直接返回 `null` 并给出统一原因「后台静默刷新不会连接浏览器，只使用已保存的会话」，连端口探测都不会发生。
    - `AiQuotaCapsuleService.RefreshNextAsync`（`PeriodicTimer` 错峰轮询的唯一入口）恒以 `false` 创建上下文；`RefreshAsync` / `RefreshProviderAsync` 由调用方显式传 `allowInteractiveBrowserConnect: true`，只有 `CapsuleCoordinator` 的手动刷新与单源刷新入口这样做。在途刷新的去重键也包含该标记，后台与显式请求不会互相复用。
    - 调度层删除「浏览器采集关闭就跳过 `BrowserOnly`」的判定，改为按本轮是否允许交互选择来源：纯 HTTP 轮次跳过只有页面的来源，显式轮次才把它们纳入；`BrowserCollectionEnabled` 仍是最外层开关，关闭时即便显式刷新也拿不到连接，只给出「浏览器采集未开启」的原因。

- 2026-12-03：设置页视觉与交互以 `docs/design/03-5-settings-model-usage.html` 为准，页面与导航统一叫「模型用量」，采集与解析口径不变：
  - **页面结构**：左侧 Mica 导航五项（通用设置 / 陪伴外观 / 灵动岛 / 天气服务 / 模型用量），本页标题「模型用量」；右侧内容区顶部一张卡片放两个全局项，下面「已接入账号」列表。
  - **两个全局项**：`显示额度或余额` 开关（控制灵动岛是否展示额度/余额槽位，设计稿默认关闭）；`额度展示风格` 分段控件「双环 / 数值」，默认双环，只影响灵动岛展开态，进度条始终在下方分项明细里。本轮只落地双环，`数值` 对照要等展开态第二个版式，因此分段控件里 `双环` 选中、`数值` 置灰。
  - **账号卡片**：每张卡包含平台图标、来源名（`Gemini` / `OpenCode Go` / `Antigravity` / `WorkBuddy` / `DeepSeek`，有备注时显示为 `来源名 · 备注`）、一行摘要（如 `5 小时 64% · 每周 92%`、`积分余额 · 1,280 积分`、`网页会话 · 账户余额 ¥ 24.50`）、启用开关、展开箭头；展开后按窗口列横向进度条（轨道 `6 px`、圆角 `4 px`），末尾两个按钮「立即刷新」与「断开会话 / 清空 Key」。
  - **拖动排序**：卡片可拖动调整显示顺序，顺序决定灵动岛展开态卡片顺序与收起态轮播顺序，排序结果作为非敏感字段随设置落 `settings.json`。排序会牵动灵动岛卡片与收起态轮播的取用顺序，随灵动岛侧改动一起落地；本轮列表按来源固定顺序展示，页面上不摆拖动把手。
  - **默认不接入任何来源**：五个来源的开关默认全部关闭，「已接入账号」初始为空；后台错峰轮询只刷新已接入的来源，因此首次安装不产生任何站点请求。用户通过「添加账号」启用来源并从那一刻开始自动刷新。卡片开关与「断开会话 / 清空 Key」职责分工见下一条；重新配置走同一个弹窗（重复添加视为覆盖凭据）。
  - **备注别名存 `accountLabels`**：键为来源枚举名，值为最多 24 字的备注，只用于界面区分同名账号，与开关一起落 `settings.json`，不属于敏感信息。
  - **添加账号弹窗**：Win11 ContentDialog。`服务` 下拉（Gemini / OpenCode Go / Antigravity / WorkBuddy / DeepSeek）与 `备注` 别名同一行；网页来源走「浏览器远程调试」区：`浏览器` 下拉（Microsoft Edge / Google Chrome）、开启步骤三步文案、`调试页` 地址与「复制调试页地址」「打开日志目录」、只读声明、`端口检测` 与「重新检测」，底部按钮「打开采集页面」与「从浏览器连接并保存」；OpenCode Go 切换到 API Key 密码输入框，标注「经 Windows DPAPI 加密存储，不进入 settings.json」，底部换成「取消」与「保存并添加」。
  - **删除浏览器采集开关，浏览器连接收进「添加账号」**：`AiQuotaSettings.BrowserCollectionEnabled` 与「浏览器采集未开启」这道门控一并移除（2026-12-02 条目的默认关闭口径随之作废）。新规则是「刷新路径零浏览器」：`AiQuotaCapsuleService` 的全量、单源与后台错峰三条刷新路径都只读已保存的会话或 API Key，上下文里没有 CDP 客户端，也不会探测 `DevToolsActivePort`。
  - **`AiQuotaSessionConnector` 是唯一的浏览器入口**：只在「添加账号」弹窗里由用户点「从浏览器连接并保存」时调用，探测端点、连一次 CDP、让来源读取页面会话并立刻取一次额度，随后立即断开；成功即落配置并关闭弹窗，失败在弹窗内显示原因、不写入账号。只有「添加账号」弹窗打开、切换浏览器或点「重新检测」时读取端口文件，其余时刻不碰。
  - **「从浏览器连接并保存」缺页面时自动补开**：CDP 连上后先看调试目标里有没有该来源的采集页面；首次采集因为没有页面失败时，由连接器通过 `Target.createTarget` 在同一个调试浏览器里新开采集页面标签页（不占用、不导航已有标签页），等它出现在目标列表（最多 20 秒，出现后再留 1 秒加载）再采集一次。CDP 是唯一入口：弹窗的「打开采集页面」按钮同样只走 CDP，调试端口检测失败时按钮直接置灰，连不上端口不打开任何页面、也不退回默认浏览器。读不到会话时不再教用户逐步操作，失败文案统一为「没有读到 X 页面会话，请确认浏览器里已登录该账号。」。
  - **「立即刷新」在凭据失效时弹出「编辑账号」**：卡片的「立即刷新」仍是纯 HTTP；结果失败且原因像是会话/凭据问题（`会话`、`登录`、`Cookie`、`凭据`、`未连接`）时，直接弹出「编辑账号」弹窗——服务锁定，只允许改备注与重新连接，点「从浏览器连接并保存」后写入新凭据并立刻再拉一次，不必回到列表从头添加。
  - **WorkBuddy 额度接口照抄网页版请求**：`POST /billing/meter/get-user-resource-summary`，空 body（`Content-Length: 0`），并带 `X-Client-Platform: web`；Cookie、`Origin`、`Referer`、UA 由页面请求自动带上，不手工拼会话字段。网页版把 `session` / `session_2` 的 `Path` 限定在 `/billing`，读 Cookie 时必须以 `https://<host>/billing/` 作为范围，只按站点根取会漏掉登录态，表现为 401。
  - **连接阶段失败一律留痕**：`AiQuotaSessionConnector` 把端口探测失败、连接异常或超时、来源返回的失败原因写进日志（scope `quota/connect/<来源>`，Warning），不只是弹窗提示。WorkBuddy 在页面读到 Cookie 后先把会话写进 DPAPI，再调积分接口；接口失败也保留凭据，并把「没读到 Cookie / 接口 HTTP 状态 / 数据不可解析」分别作为失败原因返回。
  - **只读声明文案**：弹窗内固定说明「Pawland 只读页面与同源接口，不写入页面、不关闭标签页；后台定时轮询恒为纯 HTTP」。需要补开采集页面时由用户点「从浏览器连接并保存」触发，属于用户显式动作，与 2026-12-02 的零 CDP 后台口径一致。
  - **命名与文案替换**：导航与页面标题的「AI 额度采集」改为「模型用量」；设置页的来源展示名统一为 `Gemini` / `OpenCode Go` / `Antigravity` / `WorkBuddy` / `DeepSeek`，去掉网页来源的 `Web` 后缀（快照里的 `Provider` 标识不变）；按钮统一为「动词 + 对象」（`立即刷新`、`断开会话`、`清空 Key`、`重新检测`），不用「确定 / 提交」。
  - **卡片开关与「断开会话」职责互换**：
    - **卡片开关 = 是否参与更新**：打开时正常参与错峰轮询与手动刷新，并在打开瞬间立刻拉一次；关闭即停止对该来源的一切请求，卡片仍留在「已接入账号」列表里，额度区、摘要、更新时间与图标降到 45% 不透明度，状态行显示「已暂停更新，显示 HH:mm 的数据」，「立即刷新」置灰。列表是否出现卡片改由「凭据还在或配置仍启用」决定，不再由开关决定。
    - **「断开会话 / 清空 Key」= 删除账号**：先清空凭据（网页会话或 API Key），再关闭该来源的启用标记、清掉备注别名，并丢弃它在内存与磁盘缓存里的额度快照，卡片随即从列表移除；没有账号时回到空状态。
    - 灵动岛的取用口径不变：仍只展示已启用来源，被暂停的账号不参与轮播，也不参与收起态聚合。
  - **来源展示名与顺序共用一份**：`AiQuotaSettingsText.ProviderName` 提供展示名、`ProviderDisplayOrder` 提供排列顺序，账号卡片、「添加账号」的服务下拉框与灵动岛「固定来源」下拉框都从这两个成员取值，不再各自硬编码。卡片标题在有备注时按 `来源名 · 备注` 拼接。

- 2026-12-03：修复 WorkBuddy 后台纯 HTTP 刷新 401，统一带 Cookie 请求的处理器配置：
  - **问题**：页内 `fetch` 能拿到额度，后台纯 HTTP 刷新恒 401。三个叠加原因：组合根的共享 `HttpClient` 用的是默认 `HttpClientHandler`（`UseCookies = true`、`AllowAutoRedirect = true`），`CookieContainer` 与手工写的 `Cookie` 头抢同一个请求头；`StringContent` 会给 `Content-Type` 追加 `; charset=utf-8`，与网页版 fetch 不一致；裸 `HttpClient` 没有 `User-Agent`。此外 `CdpPageFinder` 拼 Cookie 头时按名称去重、只留路径最长的一条，网页版限定在 `/billing` 的会话 Cookie 与站点根的同名 Cookie 只剩一条，容易读到旧值。
  - **`QuotaHttpClientFactory` 成为带凭据请求的唯一入口**：`UseCookies = false`（手工 Cookie 头不与容器共存）与 `AllowAutoRedirect = false`（凭据不被自动带去其他站点）固定写死；Gemini、Antigravity、WorkBuddy 共用同一个实例，`GeminiWebQuotaProvider.CreateHttpClient` 转调该工厂，行为不变。WorkBuddy 遇到 3xx 直接中止并提示「已中止请求」，不跟随、不重试。
  - **Cookie 筛选与排序按 RFC 6265 §5.4**：`CdpPageFinder.SelectForRequest` 先按域与路径筛选并丢弃已过期条目，再按路径长度降序排列；同名不同路径（如 `/billing` 与 `/`）、不同域的条目全部保留并依次发送，只有 `(Name, Domain, Path)` 完全一致才去重；路径相同时精确主机匹配排在通配父域前，再按域与名称定序，结果与 CDP 返回顺序无关。
  - **`ChromiumCookie` 带上 `Expires`**：解析 `Network.getCookies` 的 `expires` 字段（浮点秒或字符串两种形态都认），`expires <= 0` 视为会话 Cookie 不过期，已过期的条目在解析阶段就丢弃，不再拿旧会话去打接口。
  - **请求特征对齐网页版**：空 `ByteArrayContent` 配精确的 `Content-Type: application/json`（保留 `Content-Length: 0`，不追加 charset），补上浏览器 `User-Agent` 与 `Accept: application/json, text/plain, */*`；`X-Client-Platform`、`Origin`、`Referer` 保持原样。
  - **诊断日志（Debug）**：请求日志记最终写入 `Cookie` 头的条目摘要「名称@域路径:值长度」与非 2xx 响应的状态码、脱敏错误码（只取 `code` / `errorCode` / `errno` 一类的短标识，不落 `msg` 正文）；Cookie 值、令牌与 API Key 一律不落盘。
  - **单次连接可验证**：采集后回读凭据槽位确认会话真的可读（`AiQuotaSession.Save` 在内容未变时也会返回 `false`，不能据此判断失败），写入失败记 Error；随后用这份 Cookie 立刻走一次纯 HTTP 刷新作为自检，成功即返回并在日志标 `result=http`，失败则退回页内 `fetch` 并标 `result=page-fetch`，401/403 这种「页内能过、HTTP 过不去」的组合固定记 Error，避免凭据落盘失败或无效时完全无感。

- 2026-12-03：四个网页来源的凭据只在用户动作下变更，不再因 401/403 自动清槽：
  - **刷新不再清槽**：WorkBuddy / Gemini / Antigravity / DeepSeek 在后台、全量与单源刷新里遇到 HTTP 401/403（含 Gemini 的登录页 HTML 与 GraphQL 状态码 16、Antigravity 缺 `SAPISID`、DeepSeek 任一接口返回 `code = 40002`）时，只返回带失效原因的失败快照，DPAPI 里的会话槽位原样保留。
  - **清理入口收窄为两个**：设置页卡片上的「断开会话 / 清空 Key」（`Disconnect()` / `AiQuotaSessionMetadata.ClearSession`），以及「添加账号」重新连接时用新会话覆盖写入。后台刷新与失败重试都不再触碰凭据槽位。
  - **理由**：刷新路径已经零浏览器（同日上一条），401 后即便删掉凭据也无法自动续期，只会把「已接入但需要重连」变成「凭空消失的账号」，连备注与接入状态一起丢掉；保留凭据让失败原因可解释、重试可复现，用户重新连接时自然覆盖。
  - **文案统一**：`AiQuotaSession.ExpiredHint` 固定为「请在设置页「模型用量」中重新连接该账号」，四个来源的失效提示统一成「<来源> 网页会话已失效，请在设置页「模型用量」中重新连接该账号」；删除「请点『刷新』重新连接」这类与架构不符的引导（普通刷新已不会连浏览器）。DeepSeek 的瞬时失败提示同步改为「若会话已失效，请在设置页…」。
  - **测试**：四个来源都补了「401/403 后凭据仍在」的断言（WorkBuddy 与 Antigravity 覆盖 401 与 403，Gemini 覆盖 401 与 GraphQL 状态码 16，DeepSeek 覆盖 `40002`、HTTP 401 与「新凭据也被拒」三条路径），并各自断言 `Disconnect()` 仍能清空槽位；提示文案断言不再包含「刷新」。

- 2026-12-03：修复「会话失效但设置页卡片不提示」：
  - **现象**：Gemini 与 Antigravity 刷新失败（日志分别为 GraphQL 状态码 7 无权限、HTTP 401 会话失效），设置页卡片状态行仍显示「显示 19:05 的缓存数据」，没有任何失效提示，「立即刷新」也不弹「编辑账号」。
  - **根因**：失败结果经 `AiQuotaCapsuleService.ApplyResults` 合成为「上次成功快照的过期副本」（`CloneSnapshot(..., isStale: true, errorMessage: message)`），而克隆会原样复制 `Succeeded = true`，失效原因只落在 `ErrorMessage`；卡片状态行 `AiQuotaSettingsText.FormatSnapshotStatus` 与 `ProviderCard.NeedsReconnect` 都以 `Succeeded` 为第一判据，于是错误分支永远走不到。启动时 `LoadCache` 也会填充「上次成功」，因此重启后同样看不到原因。
  - **修复（仅设置页卡片）**：`FormatSnapshotStatus` 在数据过期且带 `ErrorMessage` 时优先给出失效原因，并保留数据时刻，形如「Antigravity 网页会话已失效，请在设置页「模型用量」中重新连接该账号；当前显示 19:05 的数据。」。
  - **取消刷新失败自动弹窗**：「立即刷新」失败后不再弹「编辑账号」——原来按失败原因关键字决定是否弹窗，导致 Antigravity（消息含「会话」）弹、Gemini（GraphQL 状态码 7 的无权限说明）不弹，行为不一致且打断用户；现在刷新只把原因写在卡片状态行，重新连接统一由用户主动点「添加账号」。此条取代同一天设置页条目里「「立即刷新」在凭据失效时弹出「编辑账号」」的口径。
  - **未改**：灵动岛展开态（`CapsuleFlyoutModel.BuildSourceStatus`）与收起态摘要（`CapsuleSummary`）仍只显示「缓存数据 / 数据已过期」，本次不动。

- 2026-12-03：定位并修复 WorkBuddy 纯 HTTP 刷新恒 401（根因是 UA 与服务端绑定）：
  - **排查过程**：页内 `fetch` 200、纯 HTTP 恒 401。先确认 Cookie 无误——CDP 返回 12 条，`codebuddy.cn` 域的 4 条被正确过滤，实际发送的 8 条与浏览器完全一致（含 `session` / `session_2` / `qcloud_from`），把这条头原样粘到 HTTP 工具里也能 200。补 `Accept-Language` / `Sec-Fetch-*` / `sec-ch-ua` / `Priority` 与把 body 从空改成 `{}` 都无效；换成采集页真实 `User-Agent` 后才 200。结论：服务端按登录时的客户端特征校验，写死的 `Chrome/131` 与用户实际的 `Edg/158` 对不上就判未认证。
  - **UA 随会话保存**：采集时用 `Runtime.evaluate` 读页面的 `navigator.userAgent`，存入 `WebSessionPayload.UserAgent`（DPAPI 内），刷新时用它；只有老会话没有这个字段时才回退常量。`AiQuotaSession.Save` 的内容比较加上 UA，UA 变化会重写槽位。
  - **请求头回到最小集合**：只发 `Cookie`、`Origin`、`Referer`、`X-Client-Platform`、`User-Agent`、`Content-Type: application/json`；`Accept`、`Accept-Language`、`Sec-Fetch-*`、`sec-ch-ua`、`Priority` 全部去掉——多带这些把请求塑造成脚本流量，对网关判定没有帮助。
  - **请求体**：`{}`（`Content-Length: 2`），与浏览器实际发出的形态一致；空 body 也不是 401 的原因，但没必要保留差异。
  - **先验证后落盘**：采集到会话后先做一次纯 HTTP 自检，通过才写 DPAPI；自检 401/403 时返回失败并明确提示，不再出现「添加成功、之后每轮 401」的假成功。页内 `fetch` 这条兜底路径随之删除（它只能让当次出数，无法改善后台刷新）。
  - **诊断代码已回收**：临时放开日志长度（64K）与写入 Cookie 明文、请求体、响应体的 dump 全部删除，`DailyLogFile` 单条上限恢复 512，「日志不落凭据」的测试断言恢复。

- 2026-12-03：修复 DeepSeek「添加账号」必定失败（页面令牌是带包装的 JSON）：
  - **现象**：21:43 连接流程正常走到采集，三个接口都返回 HTTP 200，但卡片报「DeepSeek 额度接口暂时不可用，请稍后重试」，且没有保存凭据。
  - **根因**：页面把令牌存在 `localStorage.userToken`，但值的形态是 `{"value":"<令牌>","__version":"0"}`（带包装的 JSON），不是裸字符串。原实现把整段当 Bearer 发出去，服务端回 `{"code":40003,"msg":"Authorization Failed"}`；`IsSessionRejected` 只认 `40002` 与 `Missing Token`，于是这次拒绝被当成「接口暂时不可用」，走的是瞬时失败分支，凭据不落盘。
  - **修复**：新增 `ParseTokenValue`，只认裸令牌与 `value` 包装两种形态，其他结构按读不到处理（不猜），读取时先解包再写入凭据槽位；`IsSessionRejected` 增加 `40003` 与 `Authorization Failed`，让「令牌无效」落到会话失效分支（只报原因、不清槽）。
  - **测试**：包装解包、裸令牌与非法结构、包装令牌下发出的 `Authorization` 为裸令牌、`40003` 判定与「失效后凭据仍在」。

- 2026-12-03：诊断日志按容量与期限自动清理，替代此前「旧文件由用户自行删除」的口径：
  - **保留策略**（`RetentionPolicy`）：容量上限默认 `20 MB`、自动清理期限默认 `30 天`，单位分别为 `KB / MB / GB` 与 `天 / 月 / 年`，落在 `settings.json` 的 `diagnostics` 分组；清理以 `DailyLogFile.Normalize(now)` 换算后的本机日期为基准，期限走 `DateOnly.AddDays / AddMonths / AddYears`。
  - **只认 `yyyyMMdd.log`**：文件名必须是 8 位有效日期的本地日期 + `.log`，目录内的其他文件与子目录一律不动；`IOException` / `UnauthorizedAccessException` 静默跳过，单个被占用的文件不影响其余清理。
  - **期限与容量两道闸**：先删除早于截止日期的历史文件；再统计匹配文件总字节数，超出上限时按日期从旧到新逐个删除，仅剩当日文件时停止（保护正在写入的现场，也避免删除后又写回的死循环）。
  - **触发时机**：构造 `Log` 时清理一次（启动即可收敛）；日常写入只在跨天或累计写入达到 `64 KB` 阈值时清理，不做每次 `Append` 的全目录枚举；设置页改策略时立即清理一次，并提供「立即清理」删除全部按天日志文件（返回文件数与释放字节数）。
  - **配置口径**：`DiagnosticsSettings.MinimumLevel` 之外新增容量与期限字段，非法枚举、非正数与超大值在 `Normalize` 中钳位，旧版 `settings.json` 缺字段时按默认值生效；单条 `512` 字符上限、单行折叠与脱敏规则保持不变。

- 2026-12-03：AI 额度采集路线演进至 **篡改猴脚本 + 本地回环桥接**，详见 [ADR-0008](./0008-userscript-quota-bridge.md)。现有 CDP 方案进入过渡维护期，不再继续投入重构，待篡改猴桥接真机跑通后统一移除；`OpenCode Go` 的 API Key 直连与 4 个网页源的纯函数解析器继续沿用。

- 2026-12-06：出口 IP 城市名接通地理编码，自动定位形成「IP 城市 → 坐标 → 天气」闭环：
  - **城市搜索拆成两层契约**：`ICityGeocodingService` 只负责「名称 → 坐标」，`IGeocodingService` 在其上补充 IP 定位入口；`OpenMeteoGeocodingService` 同时实现两者且公开行为不变，新增的 `QWeatherGeocodingService` 只实现前者，因此和风不承担它并不具备的 IP 定位。
  - **和风城市地理编码**：`GET https://{host}/geo/v2/city/lookup?location=…&lang=zh&number=5`，同名城市较多时追加 `adm={Region}`；API Key 只从 `ISecretStore`（`SecretSlots.QWeatherKey`）读取并经 `X-QW-Api-Key` 头传递，专属 Host 必须过 `QWeatherHostValidator`，每次出站请求先过与天气接口共用的 `MonthlyQuotaTracker`，真正发出的请求各计一次。仅当接口成功但没有匹配（业务码 `404` 或空 `location` 数组）时才去掉 `adm` 重查，鉴权被拒、限流、配额耗尽与网络失败直接返回空集合，不重试、不再消耗配额。缺 Key、401/403/429、业务码异常、网络失败与响应格式异常一律返回空集合，不抛异常。
  - **展示名去重**：城市名与 `adm1` 剥离「省 / 市 / 自治区 / 特别行政区」等行政级别后缀后相同即只保留城市名，避免出现「北京, 北京市」。
  - **自动定位组合与回退**：`IpCityGeocodingService` 先取 IP 归属城市，再按「和风（带 `adm`，无结果去掉 `adm` 重查）→ Open-Meteo（`admin1` 与省名按后缀归一化比较，未命中时取首项，城市查不到再按省名查一次）」解析坐标；手动搜索同样在主搜索器返回空集合时回退备用搜索器。
  - **定位缓存**：成功结果按 `(City, Region)` 与 `WeatherCapsuleService.LocationLifetime`（6 小时）复用，内存命中优先、其次磁盘 `autolocation.json`，避免每次刷新重复消耗地理编码请求；缓存只写 IP、城市、省名、展示名、经纬度、时区与定位时刻，不含凭据，写盘失败仅降级为下次启动无缓存。IP 查询失败或全部地理编码未命中时回退最近一次有效定位，仍无数据则返回空，由界面提示手动选择城市。
  - **调度侧联动**：`WeatherCapsuleService.RestoreFromCache` 同步预载自动定位缓存作为回退候选（坐标合法性校验后才采用），并对外暴露只读 `AutoLocation` 与 `LastAutoLocationFailed` 作为设置页的单一真源；新增 `ResetSchedule(bool clearAutoLocation = false)`，在切换城市、定位方式、数据源或凭据后清除刷新退避与节拍并使下次刷新立即到期，需要时一并丢弃内存与磁盘的定位缓存。重置会递增代际版本号，在途的定位结果返回时据此丢弃，不再回写状态与缓存；定位缓存的有效期按「当前时间 − 定位时刻」落在 `[0, 6 小时)` 判定，时钟回拨或未来时间戳一律按过期处理并重新定位。

- 2026-12-06：天气位置架构升级为「自有行政区划目录 + 数据源接口位置转换」两层解耦设计：
  - **第一层：Pawland 自有行政区划位置定义（区县级封顶）**：
    - **权威目录数据源**：接入民政部「中国·国家地名信息库」公开只读 REST 接口（文档页 `https://dmfw.mca.gov.cn/interface.html`），调用 `GET https://dmfw.mca.gov.cn/9095/xzqh/getList?code=&maxLevel=3`（可选 `year`，缺省为最新年版，免 API Key；响应满足 `status == 200` 且根节点为 `data.children[]`，节点含 `code`、`name`、`level`、`children`）。
    - **区县级封顶与层级归一化**：仅解析至区县级（`level <= 3`），不对不设区的地级市下钻街道/镇级（`level >= 4`）。结构化位置字段为标准行政区划代码 `Code` 及 `Province`、`City`、`District`：
      - 普通三级省市区（如 `浙江省` / `杭州市` / `西湖区`）：完整展示名为 `浙江省 杭州市 西湖区`，简短展示名为 `西湖区`。
      - 直辖市（北京、天津、上海、重庆）：去除虚拟「市辖区」与同级重名，完整展示名为两段（如 `北京市 朝阳区`），简短展示名为末级区县（如 `朝阳区`）。
      - 不设区的地级市（如东莞、中山、儋州、嘉峪关）与省直辖县级行政区（如仙桃、济源、石河子）：按实际层级展示、不补空占位段（如 `广东省 东莞市`、`湖北省 仙桃市`），简短展示名为末级名称（如 `东莞市`、`仙桃市`）。
    - **本地目录缓存（1 天刷新一次）**：解析后的扁平化行政区划目录经 `JsonFileCache` 原子写入 `%APPDATA%\Pawland\cache\regions.json`，有效期 **1 天（24 小时）**；有效期内直接复用本地目录，过期后重新拉取民政部接口刷新；网络异常或接口不可用时继续回退使用既有本地缓存（即使已超过 1 天），不阻塞本地搜索与自动定位匹配。
    - **展示分层口径**：设置页手动选择下拉框与自动定位城市胶囊统一展示完整展示名（`浙江省 杭州市 西湖区` / `北京市 朝阳区` / `广东省 东莞市`）；灵动岛展开卡片（`CapsuleFlyoutModel`）与收起态悬停提示（`CapsuleContentView`）统一只展示最末级简短展示名（如 `西湖区` / `朝阳区` / `东莞市`）。
    - **自动定位匹配与主城区补齐**：沿用 `ItdogIpCityLookup` 获取公网 IP 归属省/市，在自有行政区划目录中按省/市归一匹配；当自动定位仅精确到地级市（或直辖市）而未到区县时，**自动取该市下区县列表的第一项**（按官方区划代码序首项，通常为主城区）；命中不设区的地级市时直接使用该市本身。
  - **第二层：天气数据源接口位置转换与扩展缓存**：
    - 按当前选中的天气数据源（`OpenMeteo` / `QWeather`）将第一层标准区划条目转换为对应天气接口所需的目标参数，并按 `(区划代码, Provider)` 持久化缓存在本地（如 `%APPDATA%\Pawland\cache\weather-location-map.json`），避免重复请求第三方地理编码接口并降低和风天气月度配额消耗。
    - **数据源标识与参数扩展字段**：在转换缓存记录与解析后的目标位置模型中新增 **`Provider`**（`WeatherProviderKind`，标识对应天气数据源）与 **`ProviderRemark`**（`string`，记录该数据源专用位置参数或补充元数据，为后续扩展更多天气数据源预留能力）：
      - **和风天气（`QWeather`）**：经专属 Host 调用 `/geo/v2/city/lookup`（结合区县名与上级省/市消歧）解析，将官方 `LocationID` 及对应参数记入 `ProviderRemark`，天气实况与逐日预报请求优先使用官方 `LocationID`（缺失时回退经纬度坐标）。
      - **Open-Meteo（`OpenMeteo`）**：经 Open-Meteo Geocoding 结合区县与省/市消歧解析经纬度与时区，转换结果与对应参数同步记录至缓存与 `ProviderRemark`。
  - **配置模型更新（无存量迁移）**：
    - 项目尚未正式发布、无存量用户，`WeatherSettings` 直接改为保存结构化自有区划字段（如区划代码与 `省 / 市 / 区县`），**直接移除旧的手动 `CityName`、`Latitude`、`Longitude`、`TimeZone` 配置项，不做旧配置迁移**；`Normalize()` 遇到手动模式但区划信息不完整时直接回退至 `WeatherLocationMode.Auto`。
  - **设置页 UI 形态约束**：
    - 手动选择保留单行可编辑 `ComboBox`（`CityBox`，`Width="320"`、`Height="34"`、`IsEditable="True"`、`IsTextSearchEnabled="False"`、`StaysOpenOnEdit="True"`），后端过滤完全由本地自有行政区划目录驱动，不再请求第三方天气接口搜城市；
    - 保留 `AutoCityRow` 定位城市胶囊与设置窗口顶部浮层 `SettingsWindow.ShowHint(...)`，移除页面底部 `StatusText`。

- 2026-12-06：定位与天气位置架构演进为「中国大陆内置对照表 + 其他地区公共服务源」双路径，并将自动定位从天气模块独立解耦：
  - **政治中性与术语口径**：代码、注释、文档与界面文案统一使用「中国大陆」与「其他地区」作为分流口径，不使用「国家」「国别」「国内外」等限定词；外部接口返回的行政层级名称仅做同级去重拼接（如 `浙江省 杭州市 西湖区`、`北京市 朝阳区`、`广东省 东莞市`、`日本 东京都 东京`、`香港`、`台北`），不附加主权类前缀标签。
  - **系统区域与多语言信号（`ISystemLocaleProvider`）**：
    - 通过 `.NET` 读取系统「区域格式」（`CultureInfo.CurrentCulture` / `RegionInfo.CurrentRegion`）与「显示语言」（`CultureInfo.CurrentUICulture`），不读取与 Microsoft Store 绑定的 Windows GeoID，也无需新增 `Pawland.Native` 互操作；
    - **区域格式仅决定首次自动定位探测的起始接口**（`CN` 优先探测 `ipv4.itdog.cn`，非 `CN` 优先探测 `ipwho.is`）；一旦拿到基础位置对象，后续全部逻辑均以该位置对象本身（是否属于中国大陆、坐标、时区与展示名）为准；
    - 系统显示语言按各公共接口支持的语言集安全映射后透传（`ipwho.is` 的 `lang`、Open-Meteo Geocoding 的 `language` 与和风天气的 `lang`），为后续多语言能力预留基础。
  - **路径一：中国大陆（本地内置对照表，零在线目录依赖）**：
    - 基于开源项目 `xiangyuecn/AreaCity-JsSpider-StatsGov`（MIT 协议，融合国家地名信息库与高德坐标），通过可复跑的离线预处理脚本提取中国大陆 31 个省级行政区的区县级封顶条目（约 2,850 条，剔除第 4 级乡镇、多边形边界与补齐重复行，直辖市去除虚拟「市辖区」「县」层，不设区地级市与省直辖县按两段保留）；
    - 预处理阶段将高德 `GCJ-02` 中心坐标离线转换为 `WGS-84` 经纬度，附带拼音与简拼后经 gzip 压缩嵌入 `Pawland.Core` 程序集资源，**彻底移除 `dmfw.mca.gov.cn` 在线拉取与 `regions.json` 磁盘缓存**；
    - 一次解决中国大陆的本地检索（支持省/市/区县/六位代码/拼音）与精确 `WGS-84` 经纬度转换，时区固定为 `Asia/Shanghai`。
  - **路径二：其他地区（稳定免 Key HTTPS 公共服务源）**：
    - **IP 自动定位**：主用 `https://ipwho.is/?lang={lang}`（HTTPS、免 Key、1,000 次/天/客户端 IP、允许商用，返回地区名、`WGS-84` 经纬度与 IANA 时区），失败回退 `https://get.geojs.io/v1/ip/geo.json`（HTTPS、免 Key、无限额）；
    - **手动地区检索**：使用 Open-Meteo Geocoding API（`https://geocoding-api.open-meteo.com/v1/search`，HTTPS、免 Key、10,000 次/天，带系统显示语言 `language`，过滤掉 `country_code == "CN"`），直接获取展示名、`WGS-84` 经纬度与 IANA 时区。
  - **自动定位独立解耦（`Pawland.Core/Location/`）**：
    - 自动定位从 `WeatherCapsuleService` 抽离为独立的公共基础设施服务 `AutoLocationService`，暴露显式状态机 `LocationProbeState`（`Idle` / `Locating` / `Resolved` / `Failed`）、`Current`、6 小时磁盘缓存（`autolocation.json`）、单飞去重、代际防过期回写与 `StateChanged` 事件；
    - **双向探测纠偏**：起始走 `itdog.cn` 若命中中国大陆 31 省则匹配内置大陆表（仅到地级市时取该市代码序首项区县），若返回非大陆（如代理出口）或失败则自动回退其他地区 IP 接口；起始走 `ipwho.is` 若识别出实际出口为中国大陆则补查一次 `itdog.cn` 匹配内置大陆表以获得中国大陆运营商级精度（失败则回退 `ipwho.is` 坐标）；
    - **按需启动与 UI 归属**：仅在存在已启用的消费方时触发探测（当前为天气胶囊开启且处于自动定位模式；天气默认开启，用户手动关闭后保持网络静默不再探测）；交互入口仍保留在「天气服务」设置页，`AutoCityRow` 直接订阅 `AutoLocationService` 状态，`CityBox` 保持单行可编辑 `ComboBox`（优先毫秒级过滤内置大陆表，本地无命中时防抖查询其他地区接口）。
  - **统一基础位置模型与天气数据源转换（保留 `Provider` 与 `ProviderRemark`）**：
    - 基础位置模型与 `WeatherSettings` 手动位置字段统一保存 `LocationKey`（中国大陆为六位区划代码，其他地区为规范化坐标键 `coord:{lon:F2},{lat:F2}`）、`IsMainlandChina`、`FullName`、`ShortName`、`Latitude`、`Longitude`（`WGS-84`）与 `TimeZone`；灵动岛展开卡片与收起态悬停提示仍只展示 `ShortName`；
    - `WeatherLocation` 与 `WeatherLocationMapping`（`weather-location-map.json`）保留 **`Provider`** 与 **`ProviderRemark`** 字段：
      - **Open-Meteo**：直接复用基础位置自带的 `WGS-84` 经纬度与时区，不再额外发起地理编码请求；
      - **和风天气（`QWeather`）**：按 `(LocationKey, QWeather)` 查持久化缓存，未命中时以精确 `WGS-84` 坐标调用 `/geo/v2/city/lookup?location={lon:F2},{lat:F2}&lang={lang}&number=1` 反查官方 `LocationID`，将 `Provider = QWeather` 与 `ProviderRemark = <LocationID>` 写入位置信息并持久化缓存（请求计入月度配额）；天气实况与 3 日预报优先使用 `LocationID`，反查无匹配时可回退至经纬度参数，鉴权被拒、限流与配额耗尽则直接失败不回退。

- 2026-12-07：`Pawland.Core` 落地双路径独立定位基础设施与内置中国大陆对照表：
  - `tools/build_mainland_regions.py` 从 `AreaCity-JsSpider-StatsGov` Release `2025.251231.260403` 提取中国大陆 31 个省级行政区的区县级条目，剔除第 4 级乡镇与多边形边界，直辖市去掉「市辖区」「县」归集层，不设区地级市与省直辖县级行政区按两段保留，最终得到 2,849 条；高德 `GCJ-02` 中心坐标经迭代反解为 `WGS-84` 并保留 5 位小数，与逐级拼音一起写成 TSV 后 gzip 压缩为 `src/Pawland.Core/Location/Data/mainland-regions.tsv.gz`，作为嵌入资源随 `Pawland.Core` 分发，MIT 许可正文保留在同目录。
  - 拼音列按层级用竖线分隔，简拼取每字首字母（杭州市为 `hz`、西湖区为 `xh`）；检索只在层级边界比较，`hangzhou` 与 `hz` 都能命中杭州市的区县，`us`、`ny` 这类短词不会命中 `xushui`、`shunyi` 的音节内部片段。
  - `Location/` 只复用天气模块的 `IIpCityLookup` 与 `RegionName`（出口 IP 归属查询与行政区名归一化），HTTP 发送、JSON 取值与展示名拼接为模块自有实现；`MainlandRegionCatalog` 懒加载嵌入数据，`MatchCity` 仅到地级市时取该市代码序首项区县。
  - `AutoLocationService` 的探测任务不绑定调用方令牌，取消只中止本次等待；`Reset()` 递增代际版本号，在途结果不回写状态与缓存；缓存写盘与删除都在状态锁内完成，避免重置后被在途写盘重新写回。
  - `LocationPlace.LocationKey` 由区划代码或坐标键重建校验：其他地区 IP 接口识别出出口属于中国大陆、但补查内置对照表未命中时，位置保留为坐标键且 `RegionCode` 为空。
  - 测试覆盖区划表完整性（条数、代码、坐标范围、不含港澳台与虚拟归集层、四类典型样本）、检索与 `MatchCity`、区域与语言映射、地点检索分流、两个 IP 接口的解析容错，以及自动定位的状态流转、双向纠偏、6 小时缓存与时钟回拨、单飞去重、调用方取消隔离与重置代际拦截，全部离线运行。

- 2026-12-07：`Pawland.Core` 天气层切换至统一位置模型、独立自动定位与和风坐标反查：
  - `WeatherSettings` 的手动位置改为统一位置字段（`LocationKey`、`IsMainlandChina`、`FullName`、`ShortName`、`Latitude`、`Longitude`、`TimeZone`），提供 `HasManualPlace`、`ToPlace()` 与 `ApplyManualPlace(LocationPlace)`；`Normalize()` 清洗空白、坐标越界时清空整组位置字段，并在手动模式既无可用位置也无旧行政层级信息时回退 `Auto`，不做旧字段向新字段迁移。旧 `RegionCode` / `Province` / `City` / `District` 与 `ToRegion()` 暂时保留，供过渡期的旧定位入口使用。
  - `WeatherLocationMapping` 新增 `LocationKey` 作为缓存主键，保留 `Provider` 与 `ProviderRemark`，并新增按 `LocationPlace` 构造的入口；只写 `RegionCode` 的旧缓存条目在匹配时按区划代码回退，使同一区划代码在新旧两种写入方式下共用同一个槽位。
  - `WeatherLocationResolver` 增加接收 `LocationPlace` 的解析入口，返回带状态的结果类型（命中或成功 / 无匹配回退经纬度 / 硬失败及中文原因）。Open-Meteo 直接由位置自带的 `WGS-84` 坐标与时区构造结果，既不查缓存也不发起网络请求；和风天气按 `(LocationKey, QWeather)` 查持久化缓存，未命中时交给 `IPlaceWeatherLocationResolver` 反查，只有真正拿到官方 `LocationID` 的结果才落盘。
  - `QWeatherGeocodingService` 新增坐标反查：`GET https://{host}/geo/v2/city/lookup?location={lon:F2},{lat:F2}&lang={lang}&number=1`，`lang` 取自可选 `ISystemLocaleProvider`，未传时用 `zh`，每次请求计入 `MonthlyQuotaTracker`；仅业务码 `404` 或空结果集回退为不带 `LocationID` 的经纬度且不写入缓存，缺 Key、HTTP 401/403、业务码 401/402/403、HTTP 或业务码 429、本地配额耗尽与网络类失败直接硬失败，不回退经纬度。
  - `QWeatherProvider` 增加可选 `ISystemLocaleProvider`，实况与逐日预报请求都按系统显示语言透传 `lang`；远端状态码清洗逻辑上移到 `QWeatherApi`，与反查共用同一口径。
  - `WeatherCapsuleService` 新增消费 `IAutoLocationService` 的构造函数：手动模式取 `WeatherSettings.ToPlace()`，自动模式调用 `EnsureLocatedAsync(force: false)`，`ResetSchedule(clearAutoLocation: true)` 同步调用 `Reset()`；位置转换硬失败时直接透出原因且不请求天气接口，成功快照的城市名固定取位置的简短展示名，并对外暴露只读 `CurrentPlace`。旧构造函数与 `McaRegionCatalogService`、`OpenMeteoGeocodingService` 等过渡类型暂时保留，待 `Pawland.App` 切换后统一删除。
  - `AutoLocationService` 修正两处注释：探测失败或结果因重置被丢弃时返回 `null`；`Task.Yield()` 的作用是防止探测在调用方赋值 `_pending` 之前同步完成而留下已完成的在途标记。
