# ADR-0008：AI 额度采用篡改猴脚本 + 本地回环桥接并逐步弃用 CDP

- 状态：已接受
- 日期：2026-12-03
- 关联：[ADR-0007](./0007-info-capsules.md)（信息胶囊架构）

## 背景

Phase 2 通过「添加账号一次性 CDP 采集 Cookie + 后台纯 HTTP 刷新」跑通了 5 个 AI 额度源（见 ADR-0007），但在真实长期使用中暴露出两个结构性痛点：

1. **Google 账号会话高频失效（Gemini / Antigravity）**：连接成功约 15–30 分钟后，纯 HTTP 刷新持续返回无权限（Gemini GraphQL `code 7`）或 `401 SESSION_COOKIE_INVALID`（Antigravity）。根因是 `SIDTS` / `__Secure-1PSIDTS` 等短期轮换 Cookie 仅由浏览器实时维护，外部 `HttpClient` 无法后台续期；而 CDP 每次附着都需要用户手动同意调试授权弹窗，不能用于静默续期。
2. **CDP 接入与维护门槛高**：用户需要以远程调试端口启动 Edge/Chrome，且各站点（WorkBuddy、Google）对 `User-Agent`、Cookie 路径与浏览器指纹越来越敏感，持续维护多套外部复放链路收益偏低。

因此需要一种**零远程调试门槛、无短期 Cookie 失效问题、跨浏览器通用且尽量轻量化**的新采集机制，并在跑通后顺带弃用现有 CDP 方案。

## 决策

针对需要网页登录态的 4 个额度源（**Gemini Web**、**Antigravity Web**、**WorkBuddy**、**DeepSeek Web**），采用 **「篡改猴用户脚本原位采集 + 本地回环 HTTP 桥接」** 替代 CDP；**OpenCode Go** 继续保留个人 API Key（DPAPI）+ `.NET HttpClient` 直连，不依赖篡改猴脚本。

### 1. 为什么在浏览器内直接拉取快照，而不是由篡改猴导出 Cookie

- `document.cookie` 无法读取 `HttpOnly` Cookie（Google `SID` / `__Secure-1PSID` / `SIDTS` 与 WorkBuddy 会话 Cookie 均为 `HttpOnly`）。
- `GM_cookie` 仅在 Tampermonkey Beta 等特定版本可用，正式版 Tampermonkey 与 Violentmonkey 均不通用；即便导出，Google 的 `SIDTS` 仍会在十余分钟后过期。
- 改为**浏览器内由用户脚本直接请求各站点的只读额度接口**（同源 `fetch` 或扩展后台 `GM_xmlhttpRequest`）：
  - 浏览器自动附带最新 `HttpOnly` Cookie、实时轮换的 `SIDTS` 与真实 `User-Agent`。
  - **任何 Cookie、会话令牌都不会离开浏览器**，彻底避免在 IPC 与磁盘间搬运网页凭据。
  - **兼容所有主流浏览器与脚本管理器**（Edge / Chrome / Brave / Firefox + Tampermonkey 正式版 / Violentmonkey / ScriptCat）。
- 脚本只搬运原始只读接口响应（JSON 文本 + 状态码），**全部字段解析复用 `Pawland.Core` 既有纯函数解析器**（`GeminiWebQuotaProvider.ParseGraphQlResponse`、`AntigravityWebQuotaProvider.ParseQuotaSummary`、`WorkBuddyQuotaProvider.ParseResourceSummary`、`DeepSeekWebQuotaProvider.ParseSnapshot`），不在 JS 与 C# 维护两套解析逻辑。

### 2. 仓库目录与发布方式（`script/`）

- 在仓库根目录新建独立目录 `script/`（与 `website/` 同级，不加入 `Pawland.sln`，不受 `Directory.Build.props` 影响）：
  - `script/pawland-quota-bridge.user.js`：篡改猴脚本源码（面向 GreasyFork 发布，声明规范的元数据与 `@updateURL` / `@downloadURL`）。
  - `script/README.md`：安装说明、权限与隐私说明、GreasyFork 发布指引。
- **最小权限原则**：
  - `@match` 仅限 4 个目标站点及本地配对页：
    - `https://gemini.google.com/*`
    - `https://antigravity.google.com/*`
    - `https://www.workbuddy.cn/*`
    - `https://*.codebuddy.cn/*`
    - `https://platform.deepseek.com/*`
    - `http://127.0.0.1:19820/pair*`
  - `@connect` 仅限：`127.0.0.1`、`gemini.google.com`、`aicode.clients6.google.com`、`www.workbuddy.cn`、`platform.deepseek.com`。
  - `@grant` 仅限：`GM_xmlhttpRequest`、`GM_getValue`、`GM_setValue`、`GM_deleteValue`、`GM_registerMenuCommand`（不申请 `GM_cookie`）。
- **触发与节流策略**：
  - 打开任意一个已匹配的 AI 页面时，延迟 1.5 秒自动同步当前站点，并利用 `GM_xmlhttpRequest` 顺带尝试刷新其余可用站点（在 `*.google.com` 上可直接读取非 `HttpOnly` 的 `SAPISID` 计算 `SAPISIDHASH` 刷新 Antigravity，同时刷新 Gemini 与 WorkBuddy；DeepSeek 在打开 `platform.deepseek.com` 时刷新）。
  - 通过 `GM_getValue` / `GM_setValue` 记录各源最近同步时间戳，实现多标签页去重与冷却节流（默认单源 60 秒冷却、页面常驻可见时 10 分钟定时同步），避免高频打接口。
  - 篡改猴扩展菜单提供「立即同步全部额度」「查看连接状态」「配置本地端口 / 清除配对」。

### 3. 本地回环桥接协议与安全边界（`Pawland.Core/AiQuota/Bridge/`）

- **轻量回环服务**：在 `Pawland.Core` 基于 `TcpListener` 绑定 `IPAddress.Loopback`（`127.0.0.1`）实现最小 HTTP/1.1 服务端：
  - 零 `netsh http add urlacl` 与管理员权限依赖，且可直接被 `Pawland.Tests` 跨平台真实环回测试覆盖。
  - 默认端口 `19820`（允许在 `AiQuotaSettings` 中配置端口；端口冲突时记录 `Warning` 日志并向设置页暴露明确状态，不阻塞应用启动）。
- **安全鉴权**：
  - **持久桥接令牌（`BridgeToken`）**：256-bit 随机 Base64Url 令牌，经 `ISecretStore`（DPAPI，槽位 `SecretSlots.UserscriptBridgeToken`）加密保存，不入 `settings.json` 与日志；校验 `X-Pawland-Token` 时使用 `CryptographicOperations.FixedTimeEquals`。
  - **一键一次性配对**：
    1. 用户在设置页点击「一键配对脚本」，Pawland 在内存生成 128-bit 一次性配对码 `code`（有效期 120 秒、单次使用即作废，重发起覆盖旧码），并在默认浏览器打开 `http://127.0.0.1:<port>/pair?code=<code>`。
    2. `GET /pair` 返回自包含中文引导页（未安装脚本时提供 GreasyFork 安装入口，已安装时篡改猴脚本自动读取 `code`）。
    3. 脚本通过 `GM_xmlhttpRequest` 调用 `POST /v1/bridge/pair` 提交 `code`，校验通过后获得持久 `token` 并存入 `GM_setValue`，页面提示「配对成功」。
    4. 设置页支持随时「重置配对令牌」，立即吊销旧令牌。
  - **拒绝跨站网页调用与资源滥用**：
    - 不返回 `Access-Control-Allow-Origin: *`（`GM_xmlhttpRequest` 在扩展后台运行，不受页面 CORS 限制，普通网页则被浏览器同源策略拦截）。
    - 单次请求体硬上限 `256 KiB`（超出返回 `413`），连接读写与请求头解析均设短超时（如 5 秒），防止慢连接占满线程。
- **端点清单**：
  - `GET /v1/bridge/health`：无需鉴权，仅返回 `{"app":"pawland","protocol":1,"paired":true|false}`（不含令牌、账号与额度数据）。
  - `GET /pair`：返回中文配对与安装引导页（`Cache-Control: no-store`）。
  - `POST /v1/bridge/pair`：用一次性 `code` 交换持久 `token`（失败返回 `401`）。
  - `POST /v1/bridge/ingest`：要求有效 `X-Pawland-Token`，接收单源原始响应 JSON（支持单接口 `body` 与 DeepSeek 三接口 `summaryBody` / `amountBody` / `costBody`，以及可选 `statusCode`、`accountHint`、`scriptVersion`、`fetchedAt`），经 `UserscriptQuotaIngestor` 解析并调用 `AiQuotaCapsuleService.IngestSnapshot` 写缓存与触发实时刷新；单源 HTTP 401/403 提示用户在浏览器中重新登录该站点以恢复同步。

### 4. 分阶段迁移与 CDP 退场

为控制单次 PR 体量并保持随时可回滚，按 3 个独立 PR 推进：

1. **PR 1（Core 层：本地回环桥接与解析接入）**：实现 `QuotaBridgeServer`、配对状态机、`UserscriptQuotaIngestor`、`AiQuotaCapsuleService.IngestSnapshot`、`SecretSlots.UserscriptBridgeToken`、`AiQuotaSettings.BridgePort` 与完整环回单元测试。
2. **PR 2（`script/` 篡改猴脚本 + App 宿主接入）**：落地 `script/pawland-quota-bridge.user.js` 与 `script/README.md`，在 `Pawland.App` 宿主装配启动/释放桥接服务并接通灵动岛实时刷新；真机实测通过并发布至 GreasyFork。
3. **PR 3（设置页引导改造 + 彻底清理 CDP）**：设置页「模型用量」改为篡改猴脚本安装引导、一键配对与连接状态展示（保留 OpenCode Go API Key）；确认 5 源真机稳定后，统一移除废弃的 CDP 代码（`Pawland.Core/AiQuota/Cdp/*`、`AiQuotaSessionConnector`、`Pawland.Native/Browser/*` 与相关设置项/单测）。

## 备选方案与取舍

- **内嵌 WebView2 按需续期 + `HttpClient` 拉取**：虽然完全脱离外部浏览器，但需在应用内维护独立的 Google/各平台登录态与 WebView2 运行时体积/内存开销，且 Google 在嵌入式 WebView 下的登录风控更严格；用户日常已在浏览器登录各平台，篡改猴脚本零额外登录成本且内存开销近乎为零。
- **全站 `@match https://*/*` 后台静默定时刷新**：即使未打开任何 AI 页面也能按时轮询，但权限范围过宽、不利于 GreasyFork 审核与用户信任；采用仅匹配 4 个目标站点 + 跨源顺带刷新，在权限最小化与刷新及时性间取得更佳平衡（页面关闭时灵动岛展示带时间戳的缓存）。

## 后果

- **优点**：彻底根治 Google 账号 15–30 分钟 `SIDTS` 过期问题；不再需要远程调试启动参数与浏览器授权弹窗；跨浏览器通用；凭据不离开浏览器；复用全部既有 Core 解析器与缓存模型。
- **代价**：用户需安装篡改猴扩展与 Pawland 脚本，且当浏览器完全关闭或长时间未访问任何目标站点时，网页源不会自动更新（展示上次缓存并标明时间；随时打开任一目标页或点击同步即可更新）。

## 变更记录

- 2026-12-04：PR 1 在 `Pawland.Core` 落地本地回环桥接与快照摄入（App 宿主装配与篡改猴脚本仍留给后续 PR）：
  - **目录**：`Pawland.Core/AiQuota/Bridge/` 放协议契约（`QuotaBridgeContracts`）、源生成上下文（`BridgeJsonContext`）、分发器（`UserscriptQuotaIngestor`）、配对状态机（`QuotaBridgeAuth`）、回环服务（`QuotaBridgeServer`）与配对页（`QuotaBridgePairPage`）；`AiQuotaCapsuleService.IngestSnapshot` 留在调度层，桥接只是它的一条输入通道。
  - **端口配置**：`AiQuotaSettings.BridgePort` 默认 `19820`，常量 `MinBridgePort = 1024` / `MaxBridgePort = 65535`；`Normalize` 对越界值回退默认端口，旧版 `settings.json` 缺这个字段即按默认值生效。桥接端口不含任何凭据字样，配置模型扫描测试继续通过。
  - **令牌与配对码**：持久令牌 256-bit、一次性配对码 128-bit，均按 Base64Url 编码（可直接拼进 query，不含 `+` / `/` / `=`）。令牌只落 `SecretSlots.UserscriptBridgeToken` 并留在 `QuotaBridgeAuth` 内部，需要校验的调用方走 `TryValidateToken`，令牌本身不出本类；配对码默认 120 秒、单次使用即作废、重发覆盖旧码，`ResetToken()` 同时吊销令牌与未使用的码。两处比较都用 `CryptographicOperations.FixedTimeEquals`，长度不等的输入直接拒绝。
  - **分发器只做分发**：四个来源分别转给 `GeminiWebQuotaProvider.ParseGraphQlResponse`、`AntigravityWebQuotaProvider.ParseQuotaSummary`、`WorkBuddyQuotaProvider.ParseResourceSummary`、`DeepSeekWebQuotaProvider.ParseSnapshot`，不在 C# 里另写解析。`OpenCodeGo` 明确拒绝并说明走个人 API Key 直连；未知来源（含 `"0"` 这类数字序号）、缺少必需正文、`statusCode` 越界都按协议错误回 400，不拿一份解析不了的请求去把历史缓存标成过期。
  - **状态码口径**：401 / 403 统一提示「回浏览器重新登录该站点后重新同步」，不提 CDP 也不提「添加账号」；429 提示限流；其余非 2xx 只报状态码。Gemini 的失效由解析器给出的 `GeminiSessionState.Expired` 判定（含登录页 HTML 与 GraphQL 状态码 16），随后把解析器原文里的「设置页重新连接」换成同一句浏览器登录提示。
  - **摄入语义**：`IngestSnapshot` 与刷新路径共用同一段合并逻辑——成功替换并清错，失败且已有历史成功快照时保留历史窗口、保留原始 `FetchedAt` 并标 `IsStale`，只有成功快照写 `ai-quota-cache.json`。只接受已注册且已启用的来源，未启用的推送返回「未生效」而不是静默落库；脚本同步不推进 `NextRefreshAt` 与退避计数，因为它是额外通道，不该改变错峰轮询节奏。新增 `SnapshotIngested` 事件在锁外触发，订阅方（界面）抛异常不外抛。
  - **回环服务**：`TcpListener` 恒绑 `IPAddress.Loopback`，用 `ExclusiveAddressUse` 让端口冲突明确失败；端点、状态码与响应形状按上文实现，`port = 0` 供测试取临时端口。请求头 16 KiB、正文 256 KiB 上限（超限立即 413 并断开），单连接 5 秒超时、并发上限 4 条；不返回任何 `Access-Control-Allow-*`，预检按 405 处理；配对页带 `Cache-Control: no-store` 与 `default-src 'none'` 的 CSP，`code` 经 HTML 转义后再展示，页面不含内联脚本。端口被占用只记 `Warning` 并在 `FailureReason` 里给出原因，不抛未捕获异常。
  - **日志**：只写端口、`SocketErrorCode` 与异常类型名，不写令牌、一次性配对码、`X-Pawland-Token` 或任何响应正文。
  - **测试**：新增 `QuotaBridgeSettingsTests`（默认值 / 往返 / 旧配置兼容 / 越界回退）、`QuotaBridgeAuthTests`（签发、过期、单次消费、覆盖、持久化、重置、恒定时间校验）、`UserscriptQuotaIngestorTests`（四源成功与 401 / 403 / 429 映射、未知源与 OpenCode Go 拒绝、缺正文）、`AiQuotaIngestSnapshotTests`（成功落盘、失败保留缓存、未启用边界、并发与事件隔离）、`QuotaBridgeServerTests`（`port = 0` 真实 `127.0.0.1` 环回的 health / 配对页 XSS 转义 / 配对一次性 / 令牌与 413 上限 / 无 CORS / 端到端摄入 / 端口占用与释放 / 重复释放）。

- 2026-12-03：演进为 **服务端驱动的按需刷新计划（`GET /v1/bridge/plan`）+ 用户自定义常驻站点触发**，提前兼容 Phase 4 按需建槽与多账号：
  - **服务端决定「刷谁、何时刷」**：新增需 `X-Pawland-Token` 鉴权的 `GET /v1/bridge/plan` 端点，返回 `pollIntervalSeconds`（默认 `60`）、`serverTime` 与当前已启用网页源的 `tasks[]`（含 `accountId`、`provider`、`refreshIntervalSeconds`、`lastSyncAt`、`nextRefreshAt`、`due`）。单账号阶段 `accountId` 固定 `"default"`，`POST /v1/bridge/ingest` 同步接受可选 `accountId` 字段，为 Phase 4 动态多账号预留零破坏演进通道；支持服务端按来源标记强制立即到期（供手动刷新触发）。
  - **脚本每分钟轮询本地计划，按需请求外部站点**：脚本不再硬编码固定刷新定时器，而是经多标签页去重租约每 60 秒查询一次 `GET http://127.0.0.1:<port>/v1/bridge/plan`；仅当 `task.due == true` 时才实际发起该站点的只读额度请求并回传 `/v1/bridge/ingest`，无到期任务或 Pawland 未运行时零外部请求。
  - **用户自定义常驻触发站点（User matches）**：脚本默认 `@match` 仍严格保持 4 个 AI 站点 + 本地配对页（最小权限、对 GreasyFork 友好），但运行逻辑不绑定特定域名——用户可在篡改猴扩展的「设置 → 包括/排除 → 用户匹配」中自行添加日常长期打开的网页（例如 `https://www.bilibili.com/*`），脚本升级不会覆盖该列表。在任意常驻页触发时：
    - `GeminiWeb` 与 `WorkBuddy` 直接经 `GM_xmlhttpRequest` 自动携带浏览器原生 Cookie 刷新；
    - `AntigravityWeb` 在访问 `*.google.com` 时将非 `HttpOnly` 的 `SAPISID` 缓存进篡改猴私有存储（`GM_setValue`），在常驻页现场计算 `SAPISIDHASH` 并由 `GM_xmlhttpRequest` 自动附带最新 `SIDTS` Cookie；
    - `DeepSeekWeb` 在访问 `platform.deepseek.com` 时将解包后的 `userToken` 缓存进 `GM_setValue`，在常驻页带 Bearer 调用三个只读接口。
    - 上述缓存严格留在用户浏览器篡改猴扩展的本地私有存储中，**绝不发送给 Pawland、绝不写入控制台**，执行「清除本地配对」时一并清除。
  - **引导文档与配对页**：`GET /pair` 引导页与 `script/README.md` 均补充「如何添加自定义常驻网页（以哔哩哔哩等常用站为例）」的简明操作步骤，PR 3 设置页同步承接该引导。

- 2026-12-04：PR 2 落地按需刷新计划端点、篡改猴脚本与 App 宿主接入（设置页改造与 CDP 清理仍留给 PR 3）：
  - **计划端点**：`QuotaBridgeServer` 新增 `GET /v1/bridge/plan`（常量 `PlanPath`），非 `GET` 返回 `405`（带 `Allow: GET`），缺失或错误 `X-Pawland-Token` 返回 `401`。响应固定含 `protocol = 1`、`pollIntervalSeconds = 60`（`QuotaBridgeProtocol.DefaultPollIntervalSeconds`）、`serverTime` 与 `tasks[]`；任务字段为 `accountId`、`provider`（枚举名）、`refreshIntervalSeconds`（取 `AiQuotaCapsuleService.RefreshInterval`，即设置页刷新间隔并已按上下限裁剪）、`lastSyncAt`（可空，序列化时省略）、`nextRefreshAt`、`due`。任务集合**每次只有一条**：脚本刷完它，下一次轮询再取队列里的下一个，四个来源都到期时也是每分钟一个依次轮完，不会在一次请求里全抛出去；OpenCode Go 与未启用来源永不出现，响应不带任何 `Access-Control-Allow-*`。
  - **到期口径**：`due = lastSyncAt 为空 || now >= nextRefreshAt || 被标记强制刷新`；`nextRefreshAt = lastSyncAt + refreshIntervalSeconds`，从未同步过时等于 `serverTime`。`lastSyncAt` 取「桥接摄入时刻」与「胶囊里上次成功快照的 `FetchedAt`」中较晚的一个，因此应用自身刚用已保存会话刷过的来源不会被脚本立刻重刷；失败快照不计入，避免 401 的来源长期停在「未到期」。
  - **强制刷新与记账**：新增 `RequestRefresh(AiQuotaProviderKind? kind = null)`，单源或全部网页源标记立即到期，供宿主「手动刷新」驱动脚本在下一轮立刻同步；标记只存在于内存，该来源**被派发一次后即清除**（不回包也算派发过），所以「插队」只发生一次，不会因为脚本没回包而每分钟抢占队首。只对真正生效的摄入记账：来源已关闭时收到的在途推送不写同步时刻，避免重新启用后被判成「未到期」而空等一轮。摄入同时记录 `accountId`（空白归一为 `"default"`，超长截断到 64 字符），计划里原样回填，单账号阶段实际恒为 `default`。
  - **脚本（`script/pawland-quota-bridge.user.js`，`0.1.0`）**：单文件原生 ES2020，元数据按最小权限声明（6 条 `@match`、6 条 `@connect`、5 个 `GM_*`，零 `GM_cookie`），`@run-at document-idle` + `@noframes`。打开配对页时读取地址栏 `code` 与端口自动换取持久令牌并改写页面 `.state` 文案；普通页面先按站点缓存 `SAPISID` / `accountHint` / 解包后的 `userToken`（仅 `GM_setValue`；`accountHint` 只在 Gemini 用量页读取，聊天页一律不扫正文），随后延迟 1.5 秒查一次计划并按 `pollIntervalSeconds` 递归定时，跨标签页用「上次计划检查时间 + 单任务租约」去重（租约在同步结束即释放，45 秒只是异常兜底），`document.hidden` 时跳过、恢复可见时补检。只对 `due === true` 的任务发请求：Gemini 走 GraphQL GET（可选 `authuser`），Antigravity 用现算 `SAPISIDHASH` 请求 `GetUserQuotaSummary`，WorkBuddy 走积分汇总 POST（当前在 `codebuddy.cn` 时同主机），DeepSeek 并行三个只读 GET 并回传三段正文；缺缓存时静默跳过并在菜单提示先访问一次对应站点。本地桥接返回 `401` 即清除令牌并提示重新配对，Pawland 未启动或超时安静忽略。菜单提供「立即同步到期/全部额度」「查看同步状态与常驻站点指引」「设置本地端口」「清除本地配对与缓存」。
  - **凭证边界**：`SAPISID`、`localStorage.userToken`、Cookie 与 `X-Pawland-Token` 均不进入发往 `127.0.0.1` 的请求体，脚本也不向控制台输出任何凭据或响应正文；清除配对时同步删除令牌、`SAPISID`、`userToken` 与全部租约、状态。
  - **宿主接入**：`CapsuleComposition` 装配并公开 `BridgeAuth`（复用 `Secrets`）与 `BridgeIngestor`，`CreateBridgeServer(quota)` 用 `BridgePort` 与 `Diagnostics` 构造；`CapsuleCoordinator` 构造即 `Start()`（不随小猫隐藏、吸附成岛或设置窗口开关停掉），`SnapshotIngested` 在 `_carouselGate` 内对齐轮播后 `PublishUpdated()`，`ApplySettings()` 检测端口变化时先同步释放旧实例再重建，`Dispose()` 解绑事件后把释放交给后台线程以免阻塞 UI 线程；`RefreshAllAsync` / `RefreshProviderAsync` 顺带调用 `RequestRefresh`；暴露 `BridgeAuth`、`BridgeServer`、`IssueBridgePairingUri()` 供 PR 3 设置页直接复用。本 PR 未改动设置页 XAML 与既有 CDP 代码。
  - **测试**：新增 `QuotaBridgePlanTests`（`port = 0` 真实环回 + 可控时钟）：无令牌/错令牌 `401`、`POST` 返回 `405` 且 `Allow: GET`、只下发一条且不含未启用源与 `OpenCodeGo`、无 CORS 且响应不含凭据字段、首次按固定顺序派出、刷完一条轮到下一条、间隔未到队列为空、`RequestRefresh` 插入队首并在摄入后清除、全量强制刷新后四条不重样轮完再归零、`accountId` 回填与空白归一、失败摄入照样出队、旁路成功快照延后到期、关闭来源摄入不记账、派发后不回包仍会轮转、`force=1` 在全员冷却时逐条派出且不改变同步时刻、无启用来源时 `force` 也返回空队列。

- 2026-12-04（实机联调修订，仍属 PR 2 范围）：
  - **计划改为「一次一条」的队列**：`GET /v1/bridge/plan` 的 `tasks` 至多一条，`due` 恒为 `true`。候选是已启用且到期（从未同步 / 已过刷新间隔 / 被强制标记）的网页源，同一来源天然只出现一次；被 `RequestRefresh` 标记的插到队首，其余按排序键从早到晚。空队列时返回 `tasks: []`。脚本侧不改：它本来就只对 `plan.tasks` 里 `due === true` 的条目发请求，于是四个来源同时到期也变成每分钟刷一个、四轮排完。副作用是脚本菜单「立即同步到期/全部额度」一次只刷队首那一条，Pawland 侧点过手动刷新后，排队中的来源会在后续每分钟被依次取走。
  - **派发即让位，避免队头阻塞**：排序键取「上次同步时刻」与「上次派发时刻」中较晚的一个（都未记过按最久远处理），每派出一条就把 `_lastDispatchedAt` 记为当前时刻。脚本在缺缓存（`SAPISID` / `userToken`）、算不出 `SAPISIDHASH`、站点超时或网络失败时不会回 `POST /v1/bridge/ingest`，只按「摄入时刻」排序会让这类来源长期霸占队首、把其余来源饿死；改为派发即让位后，下一轮自然轮到下一个，绕完一圈再回到它。同一时刻完全相等时（批量同步刚做完就派发）再按「还没派过」优先，保证这种情况下队列仍会轮转。
  - **`force=1` 供手动同步突破冷却期**：`GET /v1/bridge/plan?force=1` 忽略冷却期，在全部已启用来源里派排序键最小的一条，因此脚本菜单「立即同步」在队列为空时也能真刷一次，而不只是空转；`force` 只影响该次选择范围，不写同步时刻，队列节奏不变。
  - **`IsStale` 快照不计入 `lastSyncAt`**：`ResolveLastSyncAt` 改为 `snapshot is { Succeeded: true, IsStale: false }`。重启后从磁盘恢复的旧快照带 `IsStale = true`，它是「上次的数据」而不是「刚同步过」，不再拖住脚本首轮刷新。
  - **桥接链路可观测**：`QuotaBridgeServer` 补齐 `quota/bridge` 日志——配对成功（只记端口与应用版本）、配对码无效、`plan` / `ingest` 令牌失效、每次计划下发（本轮派谁、后面排队几个、已启用几个，`Debug`）、摄入结果（来源、状态码、窗口数、脚本版本，失败附原因）以及「摄入未接受」「摄入未生效」。日志不含令牌、配对码、Cookie 与响应正文。
  - **脚本侧三处收口**：Gemini GraphQL 请求补 `Referer: https://gemini.google.com/usage`，与非脚本路径的 `GeminiWebQuotaProvider.UsagePageUrl` 对齐，从非 Google 常驻页跨站调用不会被当成来源不明拒掉；`syncAntigravity` / `syncDeepSeek` 读到与缓存不同的 live `SAPISID` / `userToken` 时立刻回写 `GM_setValue`，重新登录后常驻页不再用旧值；`start()` 把 `visibilitychange` 监听移到「未配对直接返回」之前，配对前就打开的 AI 页或常驻页在切回前台时自行接上轮询，不必按 F5。
  - **宿主临时测试入口**：托盘右键菜单加「配对篡改猴脚本（测试）」，点击后调用 `CapsuleCoordinator.IssueBridgePairingUri()` 并用默认浏览器打开配对页，记 `quota/bridge` 日志（只记配对页路径，不落一次性配对码）。该入口仅供 PR 2 联调使用，PR 3 设置页的正式「一键配对脚本」落地后删除。

- 2026-12-04：PR 3 落地设置页改造与 CDP 清理，ADR-0008 三步全部完成（GreasyFork 正式地址 `https://greasyfork.org/zh-CN/scripts/608986`）：
  - **设置页「模型用量」**：对照 `docs/design/03-5-settings-model-usage.html`，在总开关与「已接入账号」之间新增「浏览器同步脚本」分组卡片，分三行——① 篡改猴同步脚本状态行（启动失败优先展示 `BridgeServer.FailureReason`；已配对为绿色语义点 + `已配对 · 运行在 127.0.0.1:<port>`，有同步记录时附 `· 最近同步 HH:mm（<来源> · v<脚本版本>）`；未配对为中性点 + `未配对 · 请先安装脚本并点击一键配对`）与「安装脚本」（GreasyFork）「一键配对」（`IssueBridgePairingUri()` + 默认浏览器）两个按钮；② 本地桥接端口（复用 `SettingsNumberBox`，1024–65535，提交后写盘并 `SaveAndApply()` 触发协调器重建监听）与「重置配对」（`BridgeAuth.ResetToken()`，立刻刷新为未配对）；③ 常驻网页后台同步指引（示例改为 `https://www.bilibili.com/*`，说明脚本更新不覆盖用户匹配）。页面订阅 `_session.Updated`，脚本每次推送都会刷新状态行与各账号卡片。
  - **账号卡片口径**：网页源状态行改为 `经篡改猴脚本同步 · HH:mm 更新` / `等待篡改猴脚本同步…` / 失效时引导回浏览器重新登录对应站点；底部按钮改为「立即刷新」（`CapsuleCoordinator.RefreshProviderAsync`，对网页源只做队列插队）与「移除账号」（关开关 + `ForgetProvider`），OpenCode Go 保留「立即刷新」与「清空 Key」。`AiQuotaSettingsText.FormatBridgeStatus` / `FormatBridgeSnapshotStatus` 承载这些文案，纯函数可直接单测。
  - **添加账号弹窗**：删除首选浏览器、端口检测、调试页地址、打开采集页面与打开日志目录等全部远程调试 UI；网页源改为「通过篡改猴脚本同步」引导卡片（来源说明、实时配对状态条、未配对时内嵌安装与一键配对、两步提示），底部为「取消 / 打开站点登录 / 保存并启用」，站点地址固定为 `https://gemini.google.com/usage`、`https://antigravity.google.com/remote`、`https://www.workbuddy.cn/profile/plans-usage#usage-detail`（`.cn`，不是 `.ai`）与 `https://platform.deepseek.com/usage`；保存即启用该源、写备注、`RequestBridgeRefresh(kind)` 排进队列。OpenCode Go 保持 API Key（`PasswordBox` + DPAPI，保存/取消/关窗即清空）。
  - **刷新边界（关键）**：`IAiQuotaProvider` 新增 `Transport`（`BridgePush` / `HttpPull`），网页源的实现只保留静态解析器与协议常量，不再持有 `ISecretStore` / `HttpClient`，也不实现 `FetchAsync`；`AiQuotaCapsuleService` 的 `RefreshAsync` / `RefreshNextAsync` / `RefreshProviderAsync` 只选 `HttpPull` 来源（当前仅 OpenCode Go），网页源一律由 `QuotaBridgeServer` 的推送计划驱动，`RefreshProviderAsync` 对网页源只 `RequestRefresh(kind)`，绝不会用一次空采集覆盖脚本刚推来的快照。
  - **CDP 与网页 Cookie 外部复放链路清理**：删除 `src/Pawland.Core/AiQuota/Cdp/`（15 个文件）、`src/Pawland.Native/Browser/`（5 个文件）、`AiQuotaSessionConnector`、`AiQuotaSession`（含 `AiQuotaSessionMetadata`）、`QuotaHttpClientFactory`、`ChromiumBrowserKind`、`NativeChromiumEndpointResolver`，以及 `CapsuleComposition` 里的 `_apiHttpClient` / `BrowserLocator` / `EndpointResolver` / `CreateSessionConnector()`。`AiQuotaSettings` 移除 `Browser` 与 `UserDataDirectory`（旧 `settings.json` 里的同名字段按未知字段忽略，配置无损加载，有回归单测）；`SecretSlots` 只保留 `QWeatherKey`、`OpenCodeGoApiKey`、`UserscriptBridgeToken`。对应 CDP / Cookie 复放单测（`CdpChannelTests`、`CdpClientTests`、`AiQuotaSessionConnectorTests`、`BackgroundRefreshNoCdpTests`、`QuotaHttpClientFactoryTests`、`ChromiumBrowserLocatorTests`、`DevToolsActivePortParserTests`、`AiQuotaProviderMatchingTests`）一并删除，网页源的脱敏样本解析测试全部保留。
  - **宿主收口**：删除 PR 2 的托盘临时测试入口（`TrayIconHost.PairScriptRequested` 与「配对篡改猴脚本（测试）」菜单项、`App.OnPairScriptRequested`）；新增 `CapsuleCoordinator.RequestBridgeRefresh(kind)` 供弹窗保存时直接排队。
  - **术语统一**：用户可见文案、异常与日志说明、`script/pawland-quota-bridge.user.js`（`@version` 升至 `0.1.1`）与 `script/README.md` 内的「油猴」全部改为官方译名「篡改猴」，常驻网页示例统一为 `https://www.bilibili.com/*`。
  - **测试**：新增 `QuotaBridgeRefreshBoundaryTests`（全量刷新保留脚本快照且只拉 OpenCode Go、错峰队列不选网页源、单源刷新不动网页源快照）、旧版含 `browser` / `userDataDirectory` 的配置兼容测试，以及配对页文案断言（含「篡改猴」与 `bilibili`、不含旧译名与旧示例）。`node --check` 校验脚本语法，`dotnet build` / `dotnet test` 全绿、零警告。

- 2026-12-04：手动刷新改为「常规任务 + 手动队列」并取消脚本侧的自选刷新（`script` 升至 `0.1.2`）：
  - **设置页「立即刷新」**：`OpenCode Go` 保持原有路径（DPAPI Key + 直连接口）；网页源点击后不再发任何请求，只把该来源排进桥接服务的手动更新队列，按钮随即置灰显示「已加入更新队列」。两条路径的按钮都靠数据本身恢复：点击时记下该来源的「同步版本」（`AiQuotaCapsuleService.GetSyncRevision`，每应用一轮结果加一），数据回来（成功或失败）版本变化后按钮与状态行自动回到正常展示，不额外起定时器空转；脚本没取走任务时按钮一直保持置灰，如实反映「还在排队」。
  - **计划下发改为「常规至多一条 + 手动若干条」**：`GET /v1/bridge/plan` 先按冷却期与轮转位选出常规任务，再把手动队列里的来源按入队先后追加其后，手动任务带 `manual: true`；同一来源若已是本轮的常规任务则不重复派发（但标记同样消费）。重复点击同一来源只保留一条；排队后被关闭的来源在派发时丢弃。派发即记账（写入 `_lastDispatchedAt`）并消费标记，来源被正常摄入时也会清除标记。此前的「`RequestRefresh` 插队到队首」与 `?force=1` 一并作废：手动刷新不再占用下一次轮询的位置，也不再突破冷却期去挑「最久没照顾」的来源。
  - **脚本侧**：菜单「立即同步到期/全部额度」改为「立即同步」，点击后立刻（跳过跨标签页节流）请求一次计划，并按计划下发的内容依次同步；删除 `force=1` 分支与「忽略 due 同步全部任务」的口径。额度刷新只有计划接口这一个入口，脚本不自行挑选来源、不主动更新任何额度值。
  - **测试**：`QuotaBridgePlanTests` 改为断言「常规 + 手动」的组合（追加在常规之后、常规已覆盖时不重复、重复点击折叠为一条、冷却期内手动任务仍下发、全部刷新一次带走所有已启用网页源、关闭来源的手动任务被丢弃、手动派发不影响常规轮转）。

- 2026-12-04（代码审查修订）：收口复审提出的边界问题：
  - **已接入来源改为持久清单**：`AiQuotaSettings` 新增 `AttachedProviders`，记录「添加过账号」的来源。此前网页源没有本地凭据可判断，关掉卡片开关（暂停更新）后下一次重建列表就会把卡片弄丢；现在卡片去留只看这份清单（外加 OpenCode Go 的 Key 是否存在），关开关只影响是否参与更新。旧配置在 `Normalize()` 里把已启用来源补进清单，完成迁移。
  - **配对完成会通知界面**：`QuotaBridgeServer` 新增 `Paired` 事件，`HandlePair` 兑换令牌成功后触发，`CapsuleCoordinator` 转发到 `PublishUpdated()`。设置页「一键配对」后状态行会立刻从「未配对」变成「已配对」；添加账号弹窗也改为订阅 `SettingsSession.Updated`，删掉 2 秒 `DispatcherTimer` 轮询。
  - **手动刷新的兜底**：桥接侧新增「派发租约」（`_manualDispatchedAt`，3 分钟）。脚本缺缓存或网络失败时不回 `ingest`，`IsRefreshQueued(kind)` 在租约内仍为真（按钮保持置灰），租约到期后恢复可点，不必关掉设置窗重开；同端口重建桥接实例时状态自然清空。`ProviderCard` 的置灰条件改为「同步版本未变 **且** 桥接仍认为在排队/在途」。
  - **端口绑定失败不再自相矛盾**：设置页改端口后检查 `BridgeServer.IsRunning`，未启动时只提示「新端口未能启动监听」，不再同时显示「已改用端口 X」。
  - **脚本文案与版本**：`SCRIPT_VERSION` 改为优先读 `GM_info.script.version`（回退 `0.1.2`），避免 `@version` 升级后上报旧版本；网页源「过期 + 失效原因」的状态行补分号（`……重新同步；当前显示 15:42 的同步数据。`），桥接未运行（`port <= 0`）时不再拼同步时刻；`RefreshProviderAsync` 里 `HttpPull` 分支多余的 `RequestRefresh` 调用删除；设置页的一次性提示在状态刷新时清空。

- 2026-12-04（规划演进：统一 Google 会话聚合与接入 Google Stitch）：
  - **共享会话实测结论**：`gemini.google.com`、`antigravity.google.com`、`stitch.google.com` 均位于 `.google.com` 同站域下，共享同一套浏览器登录态（`__Secure-1PSID` / `SAPISID` / `SIDTS` 等），用户登录一次 Google 即可覆盖全部 Google 子产品。
  - **Stitch 协议事实**：`POST https://stitch.google.com/_/Nemo/data/batchexecute?rpcids=N5xENe&source-path=%2Fsettings&rt=c`，表单为 `f.req=[[["N5xENe","[]",null,"generic"]]]&at=<SNlM0e>`（无需 `SAPISIDHASH`）。`SNlM0e`（Wiz XSRF token）由脚本按需 `GET https://stitch.google.com/settings` 提取并仅存篡改猴私有存储（`GM_setValue`，清配对时一并清空、不发往 `127.0.0.1`、不输出控制台）；遇到 400/401/403 或登录页时自动重拉一次 `SNlM0e` 并重试一次，仍失败则原样推回由 Core 判定失效。响应体 `)]}'` + Wiz 分片内 `wrb.fr` / `N5xENe` 的内层 JSON 数组索引 `8` 为今日已用 credits、索引 `9` 为每日上限（例如 `65 / 400`），Core 层计算已用百分比用于进度条/灵动岛双环与三档语义色，同时保留 `65 / 400` 今日积分明细。
  - **设置页方案 A（统一 Google 账号入口 + 聚合卡片）**：
    - Core 与灵动岛仍保持各子产品独立的 `AiQuotaProviderKind`（新增 `StitchWeb = 5`）与独立快照，便于灵动岛分别轮播/固定展示与各自入队刷新；Core 提供 Google 家族元数据（`GeminiWeb`、`AntigravityWeb`、`StitchWeb`）供批量启停、聚合判断与计划联动。
    - 设置页「添加账号」将 Google 系合并为一个 **`Google`** 入口，弹窗内仅引导一次 Google 登录，并用复选框让用户自由勾选子产品（`Gemini` / `Antigravity` / `Stitch`），同时**明确提醒用户仅勾选该 Google 账号已开通并访问过的服务**（并附对应服务开通链接）。
    - 「已接入账号」将已接入的 Google 子产品聚合为**一张「Google」聚合卡片**：卡片头承载 Google 图标、共享备注与 Google 总开关（一键暂停/恢复整个 Google 账号）；展开后按子产品分块展示独立复选框、额度进度条/明细与同步状态；底部「立即刷新」批量排入已启用的 Google 子产品，「移除账号」统一清理全部 Google 子产品。旧配置中已单独接入 Gemini 或 Antigravity 的用户自动无缝合并为一张 Google 聚合卡片。
  - **两步 PR 拆分**：
    1. **PR A（`feat/google-stitch-quota-core`）**：Core 层 `StitchWeb`（枚举、纯函数解析器 `StitchWebQuotaProvider`、桥接协议/摄入/计划、`AiQuotaSettings` 与 `AiQuotaSettingsText` Google 家族辅助与 Stitch 格式化）+ 篡改猴脚本 `0.2.0`（新增 `stitch.google.com` 与 `syncStitch`）+ 完整单元测试。
    2. **PR B（`feat/google-unified-account-ui`）**：App UI 层统一 Google 添加弹窗、`GoogleAccountCard` 聚合卡片、Stitch/Google 矢量图标、灵动岛与旧配置迁移兼容。

- 2026-12-04：PR A 落地 `StitchWeb` 解析与 Google 家族 Core 辅助（设置页统一 Google 弹窗与聚合卡片仍留给 PR B）：
  - **来源与窗口模型**：`AiQuotaProviderKind` 新增 `StitchWeb = 5`；`QuotaWindow` 新增可空 `UsedAmount` / `TotalAmount` 两个字段（旧缓存 JSON 缺这两项时按「没有明细」处理，向后兼容）。
  - **纯函数解析器**：`StitchWebQuotaProvider` 只保留协议常量（`SettingsPageUrl` / `BatchExecuteUrl` / `RpcId = "N5xENe"` / `DailyCreditsLabel = "今日积分"`）与 `ParseBatchExecuteResponse`。状态码先翻译（401 / 403 引导回浏览器重新登录 `stitch.google.com`，429 提示限流，其余非 2xx 只报状态码）；正文以 `<` 开头时按登录页处理；剥离 `)]}'` 前缀后按行跳过长度数字、逐段截出配平数组解析（解析成功但没命中目标时整段跳过，不重复解析内部每个 `[`），并兼容单行、多行与多个分片；定位 `["wrb.fr","N5xENe",…]` 后读内层数组索引 8 / 9（今日已用、每日上限），`used >= 0`、`limit > 0` 校验通过才输出单个 `今日积分` 窗口（剩余比例裁剪到 0–100，同时带 `65 / 400` 明细与 `积分` 单位）。载荷为 `null` 或第 6 位带错误码时提示确认该账号已访问并开通 Stitch；`accounts.google.com` 只在「没解析出额度」时作为登录页旁证（正常分片里也可能出现该域名）；结构异常、截断与非法数值一律返回中文失败快照，不抛异常。
  - **链路接入**：`QuotaBridgeProtocol.DisplayName(StitchWeb)` 为 `Stitch`；`UserscriptQuotaIngestor` 把 `StitchWeb` 直接转给上述解析器（状态码与文案口径只此一处）；`QuotaBridgeServer` 的 `WebProviderKinds` 在 `AntigravityWeb` 之后加入 `StitchWeb`，计划轮转、手动队列与「全部刷新」自动覆盖；`CapsuleSummary` 给 `Stitch` / `ST`，`IsBalanceProvider` 保持 `false`（按百分比参与双环与三档色）；`AiQuotaSettingsText` 新增 `GoogleProviders` 与 `IsGoogleProvider`，并把 `Stitch` 放进展示顺序的 `Antigravity` 之后。
  - **明细格式化**：`FormatWindowCaption` 对同时带合法 `UsedAmount` 与 `TotalAmount`（`> 0`）的进度条窗口在标签后补 `已用 / 上限`（整数不带小数，重置时刻仍拼在最后），`FormatWindowSummary` 产出 `今日积分 16%（65 / 400）`；右侧 `FormatWindowValue` 保持 `16%`。
  - **配置**：`AiQuotaSettings.StitchWebEnabled` 默认 `false`，旧 `settings.json` 缺该字段即按未接入处理（`IsProviderEnabled` / `SetProviderEnabled` / `Normalize` 一并覆盖）。新增 Google 家族纯逻辑：`HasAnyAttachedGoogleProvider`、`HasAnyEnabledGoogleProvider`、`GetGoogleAccountLabel`（优先共享键 `Google`，回退到子产品旧备注）、`SetGoogleAccountLabel`（写共享键并清掉子产品旧备注）、`SetGoogleProvidersEnabled`（只对已接入子产品批量启停）、`DetachAllGoogleProviders`（停用 + 退出清单 + 清备注）。
  - **宿主最小接入**：`CapsuleComposition` 注册 `new StitchWebQuotaProvider()`；`ProviderIcons` 与 `AddAccountDialog` 补 `StitchWeb` 的安全默认分支（完整 Stitch / Google 矢量图标与方案 A 聚合 UI 留给 PR B，本 PR 未改设置页 XAML）。
  - **脚本 `0.2.0`**：新增 `@match https://stitch.google.com/*` 与 `@connect stitch.google.com`；`syncStitch` 在缺令牌时后台 `GET /settings` 提取 `SNlM0e`（可选 `cfb2h` 作为 URL 上的 `bl`）并按 `f.req` + `at` 请求 `batchexecute`。刷新重试只针对「令牌可能过期」的情形：`400` / `401` / `403`，或返回 2xx 但响应里没有 `N5xENe`；`429` 与 `5xx` 属于站点侧问题，直接透传给 Pawland，避免清掉仍有效的缓存并放大限流。重试只在用了缓存令牌时发生（刚拉到的令牌不再二次拉取），最多一次。上报正文按边界裁剪：登录页只回一个极短的 HTML 标记（由 Core 判成登录失效），其余情况最多 2 KiB，整页设置页正文不会进入发往 `127.0.0.1` 的请求体。打开 Stitch 页面时顺手从 `WIZ_global_data.SNlM0e` 或内联脚本缓存令牌；`stitchAt` 只存篡改猴私有存储，清配对时一并删除，不进请求体、不进控制台。
  - **测试**：新增 `StitchWebQuotaProviderTests`（真实脱敏分片 `59/400`、`65/400`、`0/400`、`400/400` 与超限裁剪、多分片 / 单行 / 无前缀、空载荷与错误码、401 / 403 / 429 / 500、登录页 HTML、畸形与截断响应、索引缺失与非法数值、协议常量）；补充 `UserscriptQuotaIngestorTests`（Stitch 摄入、401 文案、缺正文）、`QuotaBridgePlanTests`（五源轮转与手动队列）、`QuotaBridgeRefreshBoundaryTests`（Stitch 只接受推送）、`CapsuleSettingsTests`（默认关闭、旧配置兼容、Google 家族辅助）、`SettingsPanelTextTests`（已用 / 上限的标题与摘要、来源元数据）。

- 2026-12-04：PR B 落地设置页方案 A（统一 Google 账号入口 + 聚合卡片）、Google / Stitch 矢量图标与灵动岛适配，ADR-0008 的两步演进全部完成：
  - **矢量图标（`Pawland.App/Capsules/ProviderIcons.cs`）**：`Stitch` 换成 `docs/design/icons/stitch.svg` 的真实路径（外胶囊顺时针、双孔逆时针，`EvenOdd` 与 `Nonzero` 两种填充规则都得到双孔镂空），收起态胶囊、单来源卡片与聚合卡片共用这一份；新增 Google 四色标的四条路径与品牌色分层（`ProviderIconLayer`，冻结画刷，不随主题换色），供聚合卡片头与添加账号弹窗复用。
  - **添加账号弹窗**：服务下拉合并为 4 项（`Google 账号`、`OpenCode Go`、`WorkBuddy`、`DeepSeek`；三个子服务由下方「勾选接入范围」逐条列出，下拉项不再堆服务名），选中 Google 时显示「勾选接入范围」——Gemini / Antigravity / Stitch 各一行（`CheckBox` + 子产品图标 + 说明 + 「去开通」），去开通分别打开 `https://gemini.google.com/usage`、`https://antigravity.google.com/remote`、`https://stitch.google.com/settings`（实测主域，不用设计稿里的 `stitch.withgoogle.com`）；底部按钮为「取消 / 打开 Google 登录（`https://accounts.google.com`）/ 保存并启用」。
  - **Google 保存口径**：备注写共享键（`SetGoogleAccountLabel`）；逐个子产品按勾选结果 `AttachProvider` + `SetProviderEnabled(true)`，取消勾选且原本已接入的 `SetProviderEnabled(false)` + `DetachProvider` + `Coordinator.ForgetProvider`，保存成功后关闭弹窗并暴露 `AddedProviders` 交给设置页排队首刷。至少勾选一项才允许保存，全未选时提示「请至少勾选一项已开通的 Google 服务」；普通新增若还没有任何 Google 子产品则默认勾上 Gemini，从聚合卡片「管理服务」进入时锁定服务为 Google 并预填当前勾选态与共享备注。WorkBuddy / DeepSeek 保留原 2 步引导与「打开站点登录」（WorkBuddy 仍是 `.cn` 用量页），OpenCode Go 保留 API Key 输入（文案「经 Windows 本地加密保存，不写入配置文件」，关闭 / 取消 / 保存均清空 `PasswordBox`）。
  - **Google 聚合卡片（新增 `GoogleAccountCard`）**：`AiQuotaPage` 在 `HasAnyAttachedGoogleProvider()` 为真时把一张聚合卡片放在「已接入账号」首位，不再为三个子产品各建卡片；标题行是 20×20 四色图标、`Google 账号 · <共享备注>`、已接入子服务的额度摘要、Google 总开关（`SetGoogleProvidersEnabled`，关闭时卡片旧数据淡到 0.45）与展开箭头（点卡片空白处同样可展开）。展开后按 `GoogleProviders` 顺序只列已接入的子产品分块（`SettingsDividerStyle` 分隔）：14×14 单色图标 + 名称 + 独立开关 + 该子产品的进度条明细与同步状态行（成功时只给「更新于 HH:mm」，另有排队中 / 已暂停 / 失效原因三种提示），单独关掉某个子产品只让该块变淡并联动刷新卡片头总开关。底部左侧只写「经篡改猴脚本同步 · 更新于 HH:mm」（还没有同步记录时为「等待篡改猴脚本同步…」，接入范围已由标题摘要与子产品分块表达，不再重复），右侧为「管理服务 / 立即刷新 / 移除账号」：立即刷新把已启用的子产品全部排进手动更新队列并逐个记下同步版本，全部待返回期间按钮置灰显示「已加入更新队列」，结果回来、派发租约到期或重置配对后自动恢复；移除账号走 `DetachAllGoogleProviders()` 并对每个子产品 `ForgetProvider`。
  - **「浏览器同步脚本」卡片收口**：第一行只留状态行与「安装脚本」；第二行端口后面固定一个按钮，未配对时是「一键配对」、已配对时是「取消配对」（原「重置配对」）。同一位置只露当前能做的动作，已配对后不再摆一个可反复点的配对按钮（重复点会签发新码、把别的标签页里还没用掉的旧码顶掉）。取消配对的提示语改为「已取消配对，脚本下次请求会提示重新配对；在这里点「一键配对」即可再次接入」，不再要求用户去脚本菜单手动清除本地配对——服务端吊销后脚本收到 401 会自己清。
  - **旧配置无缝聚合**：卡片去留只看 `AttachedProviders`，升级前只接入了 Gemini 或 Antigravity（含旧备注）的配置直接展示为一张聚合卡片，备注经 `GetGoogleAccountLabel()` 回退读取，启用状态原样保留；设置页重建列表时顺带丢弃早年按单来源建出来的 Google 卡片。
  - **纯逻辑下沉**：`AiQuotaSettingsText` 新增 `FormatGoogleTitle`、`FormatGoogleScope`、`FormatGoogleSubtitle`（每个子产品最多两个窗口，带「已用 / 上限」的积分类窗口补 `16%（65 / 400）`，没有可用数值时退回接入范围）、`FindLatestGoogleSync` 与 `FormatGoogleFooter`，以及 `BridgeQueued` 常量；新增 `SyncMethodOf` / `FormatSyncFooter` / `FormatSyncStatus` 统一卡片文案——底部固定写「经 <更新方式> 同步 · 更新于 HH:mm」（OpenCode Go 为 `API Key`，网页源为 `篡改猴脚本`，无记录写「尚无同步记录」），卡片中间那行只讲问题（失败原因、缓存时刻、等待同步），成功时留空；标题下的额度摘要不再拼 `API Key` 前缀。`ProviderCard` 的横向进度条构建抽到 `QuotaDetailRows`，单来源卡片与聚合卡片共用同一套三档语义色与标题口径。
  - **灵动岛核对**：`ProviderDisplayOrder` 已含 `StitchWeb`，固定来源下拉框、收起态轮播与展开态双环都能选中并渲染 Stitch；收起态用真实胶囊图标，展开态按「今日积分」单窗口落到外环 + `16%` + 倒计时，符合 `Stitch` 的百分比口径（不做余额类主指标）。
  - **测试**：`SettingsPanelTextTests` 补充聚合卡片文案用例（共享备注拼接、接入范围归一与「尚未接入子服务」、多子产品摘要含 `65 / 400`、无数据 / 空窗口 / 仅余额窗口回退、底部时间取各子产品最大值且不纳入未接入来源、全无快照时退回等待同步），以及统一后的卡片文案（两种更新方式、无记录回退、状态行只报问题、网页源成功时只给更新时刻）；`dotnet build` / `dotnet test` 全绿、零警告。

- 2026-12-04（规划演进：浏览器脚本设置页、统一更新间隔与主动同步）：
  - **静态壳页 + 篡改猴脚本注入接管**：Pawland 本地回环服务新增 `GET /settings`（无内联 JS、严格 CSP、`Cache-Control: no-store`、`X-Frame-Options: DENY`，不输出任何账号或令牌数据；未装脚本或改非默认端口未补用户匹配时展示安装与匹配指引）。篡改猴脚本新增 `@match http://127.0.0.1:19820/settings*` 与 `@grant GM_openInTab`，在隔离沙箱内用 DOM API 接管渲染可视化控制台；所有业务数据读取与快照推送均走 `X-Pawland-Token` 鉴权与无 CORS，不需要服务端表单或一次性页面键。
  - **统一「更新间隔」与常规轮转门控**：将原「灵动岛与胶囊」页的 `StaggeredPollIntervalMinutes`（1–60 分钟，默认 2 分钟）迁至「模型用量」页，统一命名为「更新间隔」（每隔该时长轮流更新一个已启用模型额度）。`QuotaBridgeServer.HandlePlan` 改按该间隔做全局常规任务门控（两次常规任务派发间隔不少于 `StaggeredPollIntervalMinutes`，每次派发 1 个已启用网页源轮转），手动队列不受常规门控限制；旧字段 `RefreshIntervalMinutes` 仅保留反序列化向后兼容。
  - **脚本轮询间隔上报与「立即刷新」触发倒计时**：脚本轮询间隔（15–600 秒，默认 60 秒）归属脚本私有存储（`GM_setValue`），每次请求 `GET /v1/bridge/plan` 与 `POST /v1/bridge/ingest` 时通过请求头 `X-Pawland-Poll-Seconds` 上报（范围裁剪 15–600）。`QuotaBridgeServer` 在内存记录 `LastPlanCheckAt` 与 `ScriptPollIntervalSeconds`（不落盘），供 WPF 账号卡片在排队期间按 `LastPlanCheckAt + ScriptPollIntervalSeconds - now` 计算预计触发倒计时（仅排队期间启轻量计时器，队列清空即停）。
  - **已接入账号只读端点与 0 秒主动同步**：新增鉴权端点 `GET /v1/bridge/accounts`（要求 `X-Pawland-Token`，无 CORS），返回当前已接入网页源清单（来源枚举名、展示名、备注、启用状态、最近同步时刻与摘要，不含凭据）。脚本设置页据此列出账号，点击单个已启用账号的「立即同步」由脚本现场直连对应站点接口并 `POST /v1/bridge/ingest`，无需等待下一轮计划检查。
  - **篡改猴菜单与设置页收口（脚本 `0.3.0`）**：取消原 4 个菜单项，统一保留 1 个「打开脚本设置」入口；页面内集中提供轮询间隔设置（注明「应用设置页点击『立即刷新』后的最长等待时间」）、本地端口设置、清除配对与缓存、常驻站点指引、三大令牌缓存布尔就绪态、已接入账号主动同步以及最近 20–30 条同步日志（环形保存于 `GM_setValue`，清配对时清空）。WPF「浏览器同步脚本」卡片新增「脚本设置」跳转按钮打开 `http://127.0.0.1:<port>/settings`。
  - **两步 PR 拆分**：
    1. **PR 1（`feat/bridge-settings-console-core`）**：Core 层 `GET /settings` 壳页、`GET /v1/bridge/accounts`、`X-Pawland-Poll-Seconds` 采集与运行时状态、`HandlePlan` 接入 `StaggeredPollIntervalMinutes` 常规错峰门控、排队倒计时纯逻辑与完整单元测试。
    2. **PR 2（`feat/bridge-settings-console-ui`）**：篡改猴脚本 `0.3.0`（单菜单 + 可视化设置页 + 账号直连同步 + 日志 + 上报轮询间隔）、WPF「模型用量」页迁入更新间隔与跳转按钮、「灵动岛与胶囊」页移除重复间隔、账号卡片接入触发倒计时。
- 2026-12-04：PR 1 落地浏览器脚本设置页与主动同步的 Core 层（脚本 `0.3.0` 可视化设置页与 WPF 联动仍留给 PR 2）：
  - **设置壳页**：`QuotaBridgeServer` 新增 `GET /settings`（常量 `SettingsPath`，非 `GET` 返回 `405` 且带 `Allow: GET`），返回 `QuotaBridgeSettingsPage` 生成的自包含中文 HTML——无任何内联脚本，CSP 为 `default-src 'none'; style-src 'unsafe-inline'; frame-ancestors 'none'`，另加 `X-Frame-Options: DENY`、`Cache-Control: no-store`，不返回任何 `Access-Control-Allow-*`。页面只有 `<main id="pawland-settings-root" data-port="<port>">` 一个稳定挂载点，不含账号、额度、日志、令牌或响应正文；脚本接管前展示 GreasyFork 安装入口与「自定义端口需在篡改猴用户匹配里补 `http://127.0.0.1:<port>/settings*`」的指引（默认端口则说明无需额外设置）。`BuildSettingsUri()` 在服务运行时给出该地址，未运行时返回 `null`。
  - **账号清单**：新增 `GET /v1/bridge/accounts`（常量 `AccountsPath`，非 `GET` 返回 `405`、缺失或错误令牌返回 `401`、无 CORS），响应 `QuotaBridgeAccountsResponse` 含 `protocol`、`serverTime`、`updateIntervalMinutes`（取 `StaggeredPollIntervalMinutes`）与按 `WebProviderKinds` 顺序排列的 `accounts[]`：`accountId` 固定 `default`、`provider` 为枚举名、`displayName` 走 `QuotaBridgeProtocol.DisplayName`、`label` 取备注（Google 子产品读共享备注）、`enabled` 反映暂停状态、`lastSyncAt` / `succeeded` 无快照时省略、`summary` 复用 `AiQuotaSettingsText.FormatWindowSummary`、`errorMessage` 只在失败或数据过期时给中文原因（此时 `succeeded` 一律为 `false`，即使历史窗口还在）。未接入来源与 `OpenCodeGo` 不出现，响应不含凭据、Cookie 与原始正文。为此 `AiQuotaCapsuleService` 补 `IsAttached` 与 `GetAccountLabel`（Google 子产品回退共享备注）。
  - **轮询间隔上报**：`QuotaBridgeProtocol` 新增头名 `X-Pawland-Poll-Seconds`、上下限 `MinPollIntervalSeconds = 15` / `MaxPollIntervalSeconds = 600` 与 `TryParsePollIntervalSeconds`（正整数解析、越界裁剪、非法或非正值返回 `false`）。`QuotaBridgeServer` 在 `plan` 与 `ingest` 鉴权通过后读取该头，合法时更新内存里的 `ScriptPollIntervalSeconds`，非法值保留上一次的有效上报；`HandlePlan` 同时刷新 `LastPlanCheckAt` 并触发 `PlanChecked` 事件供设置页刷新状态行。两个字段都在 `QuotaBridgeRuntimeState` 上（带默认参数，向后兼容），只存内存、重启即清，`GET /v1/bridge/plan` 的 `pollIntervalSeconds` 优先回填脚本上报值。运行态是「读-改-写」的不可变记录，`plan` 与 `ingest` 会并发更新，统一经内部闸门合并，避免一方的字段被另一次的旧快照覆盖。
  - **排队倒计时**：`AiQuotaSettingsText` 新增 `BridgeQueueWaiting`、`ComputeBridgeQueueCountdown`（`LastPlanCheckAt + (上报间隔 ?? 60)` 减当前时刻，向上取整；从未检查或已过预计触发时刻返回 `null`）与 `FormatBridgeQueueStatus`（`已加入更新队列（约 23 秒后触发）` / `已加入更新队列（等待浏览器脚本唤醒…）`），纯函数、无计时器，供 PR 2 的账号卡片按需调用（PR 2 最终改为按钮文案 `FormatBridgeQueueButton`，卡片状态行已移除）。
  - **统一更新间隔与全局门控**：`HandlePlan` 的常规任务改按 `AiQuotaCapsuleService.StaggeredInterval`（默认 2 分钟）门控：距上次常规派发未满该间隔时本轮不派常规任务；单源冷却同样以该间隔为下限，到期后仍按既有轮转位选一条；名额用 CAS 抢占，多个标签页同时轮询时不会把间隔击穿成同一时刻派两条。派发时刻记在内存字段 `_lastRegularDispatchedAt`，手动队列（`RequestRefresh`）不受门控限制照样立即追加。`QuotaBridgePlanTask.RefreshIntervalSeconds` 回填该间隔的秒数，`QuotaBridgePlanResponse.PollIntervalSeconds` 保留字段兼容。
  - **测试**：新增 `QuotaBridgeSettingsConsoleTests`（设置壳页的 HTML / 头部 / 无脚本 / 无凭据与 405、`BuildSettingsUri`、账号清单的鉴权与 405、只列已接入网页源与顺序、暂停来源 `enabled=false`、Google 共享备注回退、摘要与失败原因、无 CORS 与无凭据字段、轮询间隔上报与裁剪、非法值忽略、`ingest` 同样记录、`PlanChecked` 仅在鉴权通过时触发）与 `QuotaBridgePollIntervalTests`（解析裁剪与倒计时向上取整、默认间隔回退、越界裁剪、超时与从未检查回退、状态行文案）。`QuotaBridgePlanTests` 改为按 2 分钟更新间隔断言，并补全局门控、手动任务不受门控、任务间隔跟随设置三条回归。

- 2026-12-05：PR 2 落地脚本 `0.3.0` 可视化设置页与 WPF 联动，ADR-0008 的「脚本设置页与主动同步」两步全部完成：
  - **脚本元数据与菜单**：`@version` 升到 `0.3.0`（`SCRIPT_VERSION` 回退值同步），`@match` 增加 `http://127.0.0.1:19820/settings*`、`@grant` 增加 `GM_openInTab`，权限仍止于 6 个站点 + 本机两页、零 `GM_cookie`。原「立即同步 / 查看同步状态与常驻站点指引 / 设置本地端口 / 清除本地配对与缓存」四个菜单项全部删除，只留「打开脚本设置」，点击用 `GM_openInTab('http://127.0.0.1:<port>/settings', { active: true })` 新标签页打开，不支持时退回 `window.open`。
  - **轮询间隔归脚本自己管**：新增 `pawland.pollSeconds`（15–600 秒，默认 60），`currentPollSeconds()` 负责裁剪；定时轮询与跨标签页节流都按它执行，**不再**被 `GET /v1/bridge/plan` 返回的 `pollIntervalSeconds` 覆盖。`bridgeHeaders` 统一给 `plan` / `ingest` / 账号清单带上 `X-Pawland-Poll-Seconds`，设置页保存间隔后改打一次只读的 `GET /v1/bridge/accounts` 上报——计划端点会消费手动队列并占用一次常规派发名额，只为上报间隔去调它等于白丢一轮派发；`HandleAccounts` 在鉴权后读取该头，间隔变化时触发 `PlanChecked` 让设置页状态行立即刷新。
  - **`/settings` 壳页接管**：脚本检测 `127.0.0.1` + `/settings*` + 存在 `#pawland-settings-root` 时清空挂载点、注入自己的样式并用 DOM API（`createElement` / `textContent`，无 `innerHTML`）渲染四个分区：① 连接与基础设置（配对状态、脚本版本、桥接连接、Pawland 更新间隔、脚本轮询间隔、本地端口、清空无效凭据与缓存）；② 已接入账号与主动同步（`GET /v1/bridge/accounts` 列表 + 单账号/全部「立即同步」，点击时脚本直连对应站点并 `POST /v1/bridge/ingest`，0 秒等待、不经队列，401 清本地令牌）；③ 常驻网页后台同步（回显已配置的常驻网页与添加方式，读 `GM_info.script.options.override.use_matches`，读不到静默按「尚未添加」处理）；④ 最近同步日志（本地环形留 30 条、倒序展示 20 条，可清空）。站点凭据缓存不再单列一区，改为每个账号卡片上的「SAPISID / 登录账号 / 登录令牌 / 设置页令牌 / 站点域名」徽章，排在启用状态之前。页面深浅色跟随系统，**不启动后台定时轮询**，避免与常驻标签页争租约。
  - **日志口径**：`pawland.logs` 只存时间、来源、触发方式（`schedule` 定时计划 / `manual` 手动直连）、成败与一句截断到 160 字的状态说明；`pushSnapshot` 返回 `{ ok, message }` 以拿到 Pawland 判定的成败，日志与设置页都不含 Cookie、`SAPISID`、DeepSeek token、Stitch `SNlM0e` 或原始响应正文。设置页的「清空无效凭据与缓存」只删除已从 Pawland 断开连接的账号留下的缓存，不动配对令牌、端口、轮询间隔、租约与日志；解除配对统一在 Pawland 设置页操作，脚本收到 `401` 时自行清令牌。
  - **宿主事件转发**：`CapsuleCoordinator` 在构造与端口重建时订阅 `QuotaBridgeServer.PlanChecked`（释放旧实例与 `Dispose` 时同步解绑），收到后转发 `PublishUpdated()`，脚本每次计划检查都能即时刷新设置页状态行与排队倒计时。
  - **「更新间隔」迁入模型用量页**：`IslandPage` 删除「错峰轮询间隔」滑块与对应文案/事件，分组标题收敛为「AI 轮播」（只留收起态轮播模式、自定义轮播间隔与固定来源）；`AiQuotaPage` 新增「更新节奏 → 更新间隔」卡片（`StaggeredPollIntervalMinutes`，1–60 分钟、默认 2 分钟，滑块停下后合并写盘并 `SaveAndApply()`，说明「轮流更新已启用模型额度的间隔时间」）。
  - **「脚本设置」入口与状态行**：`AiQuotaPage` 的「浏览器同步脚本」卡片在「安装脚本」旁新增「脚本设置」，仅在 `BridgeSettingsUri is not null` 时可点，点击用默认浏览器打开；`AiQuotaSettingsText.FormatBridgeStatus` 增加可选参数 `scriptPollIntervalSeconds`，已配对且上报过间隔时补一句 `· 脚本每 60 秒检查`。
  - **账号卡片排队倒计时**：`ProviderCard`（网页源）与 `GoogleAccountCard` 在排队态改用 `FormatBridgeQueueButton` 把倒计时写在置灰的「立即刷新」按钮上（`已加入更新队列（23 秒）`，算不出触发时刻时退回 `已加入更新队列`），按钮固定最小宽度避免秒数变化引起行内抖动。卡片内不再保留状态行，同步失败等提示统一走设置窗口顶部的浮层（3 秒淡出、同文本去重、用户主动操作强制弹出）。只有确实处于排队态才启用 1 秒 `DispatcherTimer`，结果到达、租约到期、排队清空或 `Detach()` 时立即 `Stop()` 并在解绑时清掉实例与事件，守住「静止零功耗」红线。
  - **常驻站点指引导正与文案统一**：`AiQuotaPage.xaml`、`QuotaBridgePairPage`、`QuotaBridgeSettingsPage`、`script/pawland-quota-bridge.user.js` 与 `script/README.md` 统一去掉易误读的旧路径写法，采用「管理面板 → 脚本编辑器顶部「设置」页签 → 包括/排除 → 用户匹配」（以及已支持页面展开脚本右侧箭头 → 「编辑」）的准确路径，同时将本分支所有界面与说明文案统一为规范说明文风格与「」引号规范。
  - **测试**：`SettingsPanelTextTests` 补 `FormatBridgeStatus` 的间隔拼接与「没上报 / 未配对 / 桥接未启动时不拼」两组用例；`QuotaBridgeServerTests` 与 `QuotaBridgeSettingsConsoleTests` 的配对页、壳页文案断言核对准确路径（含「管理面板」「「设置」页签」「「包括/排除 → 用户匹配」」，且不含旧写法）。`node --check script/pawland-quota-bridge.user.js` 通过，`dotnet build` / `dotnet test` 全绿、零警告。
