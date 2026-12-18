# ADR-0008：模型用量浏览器同步与本地回环桥接

- 状态：已接受
- 日期：2026-12-18
- 关联：[ADR-0007](./0007-info-capsules.md)（信息胶囊架构）

## 1. 架构分工与双端并行策略

- **网页来源（5 源）**：`GeminiWeb`、`AntigravityWeb`、`StitchWeb`、`WorkBuddy`、`DeepSeekWeb` 均由浏览器侧客户端原位请求各站点只读接口，再将原始响应与状态码推送至 Pawland 本机回环服务；**任何 Cookie、会话令牌均不离开浏览器**。
- **双端并行（同一本地协议，用户任选其一）**：
  - **浏览器同步扩展（推荐，目录 `extension/`）**：基于 Manifest V3 `background.service_worker` 与 `chrome.alarms`（默认 30 秒，范围 30–600 秒），实现 **0 标签页后台常驻同步**；经 `chrome.cookies` 直接读取最新 Google `SAPISID`，无需手动访问站点刷新缓存，提供工具栏弹窗（Popup）统一管理配置、主动同步与日志。
  - **篡改猴同步脚本（备选，目录 `script/pawland-quota-bridge.user.js`，GreasyFork ID `608986`）**：面向不便安装扩展的场景，解除后台标签页静默限制（允许非前台标签页与本机 `/settings` 轻量页持续轮询），并与扩展共用同一套协议 v2 与 Google Multi-Login 多账号路由。
- **直连来源（1 源）**：`OpenCodeGo` 使用个人 API Key（Windows 本地加密，按账号分槽）+ `.NET HttpClient` 直连，不经过浏览器桥接。
- **解析单一真源**：浏览器扩展与篡改猴脚本只搬运原始只读接口响应，全部字段解析统一由 `Pawland.Core` 纯函数解析器完成（`UserscriptQuotaIngestor` 分发至各 Provider 静态解析方法）。`IAiQuotaProvider.Transport` 区分 `BridgePush` 与 `HttpPull`，应用后台刷新仅拉取 `HttpPull` 来源。

## 2. 浏览器同步扩展（`extension/`）与篡改猴脚本（`script/`）规范

- **目录独立性**：`extension/` 与 `script/` 均不加入 `Pawland.sln`，不受 `Directory.Build.props` 影响；两者均采用纯原生 ES2022 + HTML + CSS（2 空格缩进、`const` / `let`、语句分号、通过 `node --check` 校验），严禁使用 `innerHTML` / `eval` / `new Function`，全部 DOM 构建使用 `document.createElement` 与 `textContent`。
- **MV3 浏览器扩展最小权限（`extension/`）**：
  - `permissions` 仅限 `alarms`、`storage`、`cookies` 与 `declarativeNetRequestWithHostAccess`（仅通过 `tabIds: [-1]` 会话规则修正本扩展后台向 `aicode.clients6.google.com` 与 `accounts.google.com/ListAccounts` 发起请求时的 `Origin` / `Referer` 请求头）；`host_permissions` 仅限 5 个受支持 AI 站点、`https://accounts.google.com/*` 与 `http://127.0.0.1/*`。
  - 扩展版本号以 `extension/manifest.json` 为单一真源，与 Pawland 桌面端版本同步更新，运行期统一通过 `chrome.runtime.getManifest().version` 读取。
  - 仅注册两份极轻内容脚本：`content/pair.js`（匹配 `http://127.0.0.1:*/pair*`，自动完成一键配对）与 `content/deepseek-token.js`（匹配 `https://platform.deepseek.com/*`，同步 `localStorage.userToken` 至扩展私有 `chrome.storage.local`）。
  - 所有站点请求与定时调度均在 `background/service-worker.js` 中执行；Popup 面板展示配对状态、轮询间隔（30–600 秒，默认 30 秒）、端口、检测到的浏览器 Google 账号列表、按账号分组的 0 秒「立即同步」以及最近 30 条脱敏同步日志。
- **篡改猴脚本规范（`script/`）**：
  - 修改脚本须递增 `@version`（同步更新 `SCRIPT_VERSION` 回退值与 `script/README.md`）并通过 `node --check`，合入 `main` 后经 GreasyFork Webhook 自动发布。
  - `@match` 仅限受支持 AI 站点与本机配对/设置页；`@connect` 仅限 `127.0.0.1`、受支持站点额度域名与 `accounts.google.com`；`@grant` 严禁申请 `GM_cookie`。
  - 后台轮询不再受 `document.hidden` 阻断，并允许本机 `/settings` 页面作为超轻量常驻同步页参与轮询（跨标签页经 `lastPlanAt` 节流防重复请求）。
- **本地私有缓存与脱敏**：所有凭据（`SAPISID`、`userToken`、按账号隔离的 Stitch `SNlM0e`）仅存于扩展私有存储（`chrome.storage.local` / `GM_setValue`），绝不写入发往 `127.0.0.1` 的业务快照正文或同步日志。

## 3. 本地回环桥接服务与协议 v2（`Pawland.Core/AiQuota/Bridge/`）

- **网络与安全边界**：
  - `QuotaBridgeServer` 基于 `TcpListener` 恒绑 `127.0.0.1`（`ExclusiveAddressUse = true`，默认端口 `19820`，允许范围 `1024–65535`），无管理员权限与 `urlacl` 依赖。
  - 不返回任何 `Access-Control-Allow-*`（拒绝普通网页跨站调用）；请求头上限 16 KiB、请求体上限 256 KiB（超限回 `413`）、单连接 5 秒超时、最大并发 4。
  - 持久令牌为 256-bit Base64Url 随机串，存 `ISecretStore`（`SecretSlots.UserscriptBridgeToken`），经 `CryptographicOperations.FixedTimeEquals` 校验 `X-Pawland-Token`；一键配对签发 128-bit 一次性配对码（120 秒有效、单次消费即作废）；取消配对吊销令牌并清空内存态浏览器账号发现缓存，客户端收到 `401` 后自行清除本地令牌。
- **协议 v2 端点清单（兼容 v1 单账号客户端）**：
  - `GET /v1/bridge/health`：无需鉴权，返回 `app`、`protocol`（`2`）、`paired`。
  - `GET /pair`：返回严格 CSP（无内联脚本、`Cache-Control: no-store`）中文配对与安装引导页（同时引导浏览器扩展与篡改猴脚本）。
  - `POST /v1/bridge/pair`：用一次性配对码兑换持久令牌。
  - `GET /v1/bridge/plan`（需鉴权）：服务端按 `QuotaEntryKey(accountId, provider)` 维度统一调度刷新计划，返回「常规任务至多 1 条（受 `StaggeredPollIntervalMinutes` 默认 2 分钟全局门控，按上次同步/派发时间轮转且派发即让位防队头阻塞）+ 手动队列任务若干条（带 `manual: true`，3 分钟派发租约）」，每条任务附带 `accountId`、可选 `accountHint`（目标 Google 邮箱）与 `authUser`（兜底槽位索引）。
  - `POST /v1/bridge/ingest`（需鉴权）：按 `(accountId, provider)`（缺省 `accountId` 回退 `"default"` 兼容 v1）接收原始响应，经 `UserscriptQuotaIngestor` 解析并调用 `AiQuotaCapsuleService.IngestSnapshot` 写缓存与触发 `SnapshotIngested` 事件；响应回传 `accountId` 与 `provider`。
  - `GET /v1/bridge/accounts`（需鉴权）：按自定义展示顺序返回全部已接入网页条目（含 `accountId`、`provider`、`displayName`、`label`、`accountHint`、`authUser`、启停、最近同步摘要与错误信息，不含凭据）。
  - `POST /v1/bridge/browser-accounts`（需鉴权）：接收浏览器客户端上报的当前浏览器已登录 Google 账号摘要（`authUserIndex`、`email`、`displayName`），仅驻留内存态、不落盘也不写日志，供 Pawland「添加账号」弹窗直接点选绑定。
  - `GET /settings`：返回严格 CSP 静态挂载壳页（`#pawland-settings-root`），不含任何业务数据，供篡改猴脚本接管渲染控制台。
- **客户端状态与倒计时**：客户端请求 `plan` / `ingest` / `accounts` / `browser-accounts` 携带 `X-Pawland-Poll-Seconds`（15–600 秒）、`X-Pawland-Script-Version` 与 `X-Pawland-Client-Kind`（`extension` / `userscript`），服务端记入运行态供 WPF 设置页区分扩展/脚本在线状态并展示排队倒计时。

## 4. 多账号 Google Multi-Login 路由与各源解析口径

- **多账号配置与聚合**：`GeminiWeb`、`AntigravityWeb`、`StitchWeb` 在 Core 与灵动岛以 `QuotaEntryKey(accountId, provider)` 独立存储与展示；设置页支持添加多个 Google 账号（每个账号独立渲染一张 `GoogleAccountCard`，含独立备注、绑定账号、总开关与子服务开关）及多个 `OpenCodeGo` 账号（每张独立 `ProviderCard` 与加密 API Key 槽位）。
- **Google Multi-Login 动态映射（同浏览器多账号登录）**：
  - 浏览器客户端通过 `POST https://accounts.google.com/ListAccounts?gpsia=1&source=ogb&mo=1&origin=https://gemini.google.com` 获取当前浏览器登录账号数组，建立实时 `email ↔ authuser 索引 (0, 1, 2…)` 映射；优先按任务 `accountHint`（邮箱）匹配最新索引，未命中时回退至 `authUser`（缺省 `0`），防止切换默认主账号时串号。
- **各网页源只读接口口径**：
  - **Gemini**：`GET /_/BardChatUi/graphql/schemas/GEMINI_WEB_GRAPHQL/executeQuery`（附带 `authuser=<index>` 及 `Referer: https://gemini.google.com/u/<index>/usage`，剥离 `)]}'`，解析 `GXU_FIVE_HOURLY` / `GXU_WEEKLY` 池，`code == 16` 或登录页 HTML 判会话失效）。
  - **Antigravity**：`POST aicode.clients6.google.com/.../GetUserQuotaSummary`（按实际存在的 Google Cookie 计算对应请求签名段，扩展经后台会话规则修正 `Origin` 请求头且不发送 `x-origin`，动态写入 `'x-goog-authuser': '<index>'`，解析分组窗口剩余比例与重置秒数）。
  - **Stitch**：按 `accountId` 隔离缓存 `SNlM0e`；拉取 `https://stitch.google.com/u/<index>/settings` 提取该账号令牌，提交 `POST https://stitch.google.com/u/<index>/_/Nemo/data/batchexecute?rpcids=N5xENe&source-path=%2Fu%2F<index>%2Fsettings&rt=c`（解析 `wrb.fr` 内层数组索引 8/9 为今日已用与每日上限）。
  - **WorkBuddy**：`POST /billing/meter/get-user-resource-summary`（仅取 `CreditGroups` 避免与 `Packages` 重复计数）。
  - **DeepSeek**：并行请求 `/api/v0/users/get_user_summary`、当日 `/api/v0/usage/by_api_key/amount` 与 `/cost`（`localStorage.userToken` 作为 Bearer，`code == 40002` 判登录失效）。

