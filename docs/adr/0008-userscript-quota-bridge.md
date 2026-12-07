# ADR-0008：模型用量篡改猴脚本与本地回环桥接

- 状态：已接受
- 日期：2026-12-03
- 关联：[ADR-0007](./0007-info-capsules.md)（信息胶囊架构）

## 1. 架构分工

- **网页来源（5 源）**：`GeminiWeb`、`AntigravityWeb`、`StitchWeb`、`WorkBuddy`、`DeepSeekWeb` 均由浏览器内的篡改猴用户脚本（`script/pawland-quota-bridge.user.js`，GreasyFork ID `608986`）原位请求各站点只读接口，再推送原始 JSON 与状态码至 Pawland 本机回环服务；**任何 Cookie、会话令牌均不离开浏览器**。
- **直连来源（1 源）**：`OpenCodeGo` 继续使用个人 API Key（DPAPI）+ `.NET HttpClient` 直连，不经过篡改猴脚本。
- **解析单一真源**：脚本只搬运原始只读接口响应，全部字段解析统一由 `Pawland.Core` 纯函数解析器完成（`UserscriptQuotaIngestor` 分发至各 Provider 静态解析方法）。`IAiQuotaProvider.Transport` 区分 `BridgePush` 与 `HttpPull`，应用后台刷新仅拉取 `HttpPull` 来源。

## 2. 篡改猴脚本规范与控制台（`script/`）

- **目录独立性**：`script/` 不加入 `Pawland.sln`，不受 `Directory.Build.props` 影响；修改脚本须递增 `@version`（同步更新 `SCRIPT_VERSION` 回退值与 `script/README.md`）并通过 `node --check`，合入 `main` 后经 GreasyFork Webhook 自动发布。
- **最小权限**：
  - `@match` 仅限 5 个受支持 AI 站点与本机配对/设置页（`http://127.0.0.1:19820/pair*`、`http://127.0.0.1:19820/settings*`）；用户可在篡改猴「用户匹配」中自行添加日常常驻网页实现后台同步，脚本更新不覆盖自定义列表。
  - `@connect` 仅限 `127.0.0.1` 与受支持站点额度域名；`@grant` 仅限 `GM_xmlhttpRequest`、`GM_getValue`、`GM_setValue`、`GM_deleteValue`、`GM_registerMenuCommand`、`GM_openInTab`（严禁申请 `GM_cookie`）。
  - 严禁使用 `innerHTML` / `eval` / `new Function`，全部 DOM 构建使用 `document.createElement` 与 `textContent`。
- **本地私有缓存与脱敏**：访问对应站点时仅在扩展私有存储（`GM_setValue`）缓存必要上下文（Google `SAPISID`、DeepSeek `userToken`、Stitch `SNlM0e`），绝不写入发往 `127.0.0.1` 的请求体或控制台日志。
- **单菜单与可视化设置页（`/settings`）**：扩展菜单仅保留一项「打开脚本设置」，打开本机 `http://127.0.0.1:<port>/settings` 壳页并由脚本接管渲染四分区控制台：① 连接与基础设置（轮询间隔 15–600 秒默认 60 秒、端口、清空无效凭据缓存）；② 已接入账号与 0 秒直连「立即同步」；③ 常驻网页后台同步回显；④ 最近 30 条脱敏同步日志（倒序展示 20 条）。`/settings` 页面不启动后台定时轮询。

## 3. 本地回环桥接服务（`Pawland.Core/AiQuota/Bridge/`）

- **网络与安全边界**：
  - `QuotaBridgeServer` 基于 `TcpListener` 恒绑 `127.0.0.1`（`ExclusiveAddressUse = true`，默认端口 `19820`，允许范围 `1024–65535`），无管理员权限与 `urlacl` 依赖。
  - 不返回任何 `Access-Control-Allow-*`（拒绝普通网页跨站调用）；请求头上限 16 KiB、请求体上限 256 KiB（超限回 `413`）、单连接 5 秒超时、最大并发 4。
  - 持久令牌为 256-bit Base64Url 随机串，存 `ISecretStore`（`SecretSlots.UserscriptBridgeToken`），经 `CryptographicOperations.FixedTimeEquals` 校验 `X-Pawland-Token`；一键配对签发 128-bit 一次性配对码（120 秒有效、单次消费即作废）；取消配对吊销令牌，脚本收到 `401` 后自行清除本地令牌。
- **端点清单**：
  - `GET /v1/bridge/health`：无需鉴权，返回 `app`、`protocol`、`paired`。
  - `GET /pair`：返回严格 CSP（无内联脚本、`Cache-Control: no-store`）中文配对与安装引导页。
  - `POST /v1/bridge/pair`：用一次性配对码兑换持久令牌。
  - `GET /v1/bridge/plan`（需鉴权）：服务端统一调度刷新计划，返回「常规任务至多 1 条（受 `StaggeredPollIntervalMinutes` 默认 2 分钟全局门控，按上次同步/派发时间轮转且派发即让位防队头阻塞）+ 手动队列任务若干条（带 `manual: true`，3 分钟派发租约）」，并预留 `accountId`（单账号固定 `"default"`）。
  - `POST /v1/bridge/ingest`（需鉴权）：接收单源原始响应，经 `UserscriptQuotaIngestor` 解析并调用 `AiQuotaCapsuleService.IngestSnapshot` 写缓存与触发 `SnapshotIngested` 事件；401/403 提示回浏览器重新登录对应站点。
  - `GET /v1/bridge/accounts`（需鉴权）：返回已接入网页源清单（来源、展示名、备注、启停、最近同步摘要与错误信息，不含凭据），供脚本设置页展示与 0 秒主动同步。
  - `GET /settings`：返回严格 CSP 静态挂载壳页（`#pawland-settings-root`），不含任何业务数据。
- **轮询间隔上报与倒计时**：脚本每次请求 `plan` / `ingest` / `accounts` 携带 `X-Pawland-Poll-Seconds`（15–600 秒），服务端记入内存运行态，供 WPF 账号卡片在排队期间按 `LastPlanCheckAt + ScriptPollIntervalSeconds - now` 在置灰按钮上展示触发倒计时（仅排队期间启 1 秒 `DispatcherTimer`，退出排队或 `Detach()` 立即停表）。

## 4. 统一 Google 聚合与各源解析口径

- **统一 Google 账号入口**：`GeminiWeb`、`AntigravityWeb`、`StitchWeb` 在 Core 与灵动岛保持独立 `AiQuotaProviderKind` 与独立快照；设置页「添加账号」合并为单一「Google 账号」入口（弹窗内勾选已开通子服务），「已接入账号」聚合成一张 `GoogleAccountCard`（总开关 + 子服务分块独立开关与明细 + 管理服务 / 立即刷新 / 移除账号）。`AiQuotaSettings.AttachedProviders` 持久记录已接入来源，暂停更新不丢失卡片。
- **各网页源只读接口口径**：
  - **Gemini**：`GET /_/BardChatUi/graphql/schemas/GEMINI_WEB_GRAPHQL/executeQuery`（剥离 `)]}'`，解析 `GXU_FIVE_HOURLY` / `GXU_WEEKLY` 池，`code == 16` 或登录页 HTML 判会话失效）。
  - **Antigravity**：`POST aicode.clients6.google.com/.../GetUserQuotaSummary`（由 `SAPISID` 现算 `SAPISIDHASH` 鉴权，解析分组窗口剩余比例与重置秒数）。
  - **Stitch**：`POST stitch.google.com/_/Nemo/data/batchexecute?rpcids=N5xENe`（提取 `SNlM0e` 请求令牌，解析 `wrb.fr` 内层数组索引 8/9 为今日已用与每日上限，输出百分比与 `已用 / 上限` 积分明细）。
  - **WorkBuddy**：`POST /billing/meter/get-user-resource-summary`（仅取 `CreditGroups` 避免与 `Packages` 重复计数）。
  - **DeepSeek**：并行请求 `/api/v0/users/get_user_summary`、当日 `/api/v0/usage/by_api_key/amount` 与 `/cost`（`localStorage.userToken` 作为 Bearer，`code == 40002` 判登录失效）。
