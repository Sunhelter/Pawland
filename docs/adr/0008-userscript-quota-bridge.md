# ADR-0008：模型用量浏览器同步与本地回环桥接

- 状态：已接受
- 日期：2026-12-18
- 关联：[ADR-0007](./0007-info-capsules.md)（信息胶囊架构）

## 1. 架构分工与双端并行策略

- **网页来源（7 源）**：`GeminiWeb`、`AntigravityWeb`、`StitchWeb`、`GoogleFlowWeb`、`AiStudioBillingWeb`、`WorkBuddy`、`DeepSeekWeb` 均由浏览器侧客户端原位请求各站点只读接口，再将原始响应与状态码推送至 Pawland 本机回环服务；**任何 Cookie、会话令牌与 `billingAccountId` 均不离开浏览器**。
- **双端并行（同一本地协议，用户任选其一）**：
  - **浏览器同步扩展（推荐，目录 `extension/`）**：基于 Manifest V3 `background.service_worker` 与 `chrome.alarms`（默认 30 秒，范围 30–600 秒），实现 **0 标签页后台常驻同步**；经 `chrome.cookies` 直接读取最新 Google `SAPISID`，无需手动访问站点刷新缓存。通过接管本机 `http://127.0.0.1:<port>/settings` 渲染完整「浏览器账号配置页」，工具栏弹窗（Popup）保持轻量状态栏与直达配置页入口。
  - **篡改猴同步脚本（备选，目录 `script/pawland-quota-bridge.user.js`，GreasyFork ID `608986`）**：面向不便安装扩展的场景，解除后台标签页静默限制（允许非前台标签页与本机 `/settings` 轻量页持续轮询），并与扩展共用同一套协议 v3 与 Google Multi-Login 多账号路由。与扩展同时启用时，`/settings` 页面与后台同步由扩展优先接管，脚本自动退让。
- **直连来源（1 源）**：`OpenCodeGo` 使用个人 API Key（Windows 本地加密，按账号分槽）+ `.NET HttpClient` 直连，不经过浏览器桥接。
- **解析单一真源**：浏览器扩展与篡改猴脚本只搬运原始只读接口响应，全部字段解析统一由 `Pawland.Core` 纯函数解析器完成（`UserscriptQuotaIngestor` 分发至各 Provider 静态解析方法）。`IAiQuotaProvider.Transport` 区分 `BridgePush` 与 `HttpPull`，应用后台刷新仅拉取 `HttpPull` 来源。

## 2. 浏览器同步扩展（`extension/`）与篡改猴脚本（`script/`）规范

- **目录独立性**：`extension/` 与 `script/` 均不加入 `Pawland.sln`，不受 `Directory.Build.props` 影响；两者均采用纯原生 ES2022 + HTML + CSS（2 空格缩进、`const` / `let`、语句分号、通过 `node --check` 校验），严禁使用 `innerHTML` / `eval` / `new Function`，全部 DOM 构建使用 `document.createElement` 与 `textContent`。
- **MV3 浏览器扩展最小权限（`extension/`）**：
  - `permissions` 仅限 `alarms`、`storage`、`cookies` 与 `declarativeNetRequestWithHostAccess`（仅通过 `tabIds: [-1]` 会话规则修正本扩展后台向 `aicode.clients6.google.com`、`alkalimakersuite-pa.clients6.google.com`、`cloudconsole-pa.clients6.google.com` 与 `accounts.google.com/ListAccounts` 发起请求时的 `Origin` / `Referer` 请求头）；`host_permissions` 仅限 7 个受支持 AI 站点（含 `flow.google.com`、`aistudio.google.com` 及对应 `clients6.google.com` API 域名）、`https://payments.google.com/*`（读取 Gemini API 预付充值余额）、`https://accounts.google.com/*` 与 `http://127.0.0.1/*`。
  - 版本号统一以 `Directory.Build.props` `<Version>` 为单一来源，经 `.\tools\sync-version.ps1` 同步至 `extension/manifest.json`（运行期通过 `chrome.runtime.getManifest().version` 读取），扩展商店包通过 `packaging/extension/build-extension.ps1` 产出（排除 `README.md` 且条目路径统一使用 `/`）。
  - 仅注册三份极轻内容脚本：`content/pair.js`（匹配 `http://127.0.0.1/pair*`，自动完成一键配对）、`content/settings.js`（匹配 `http://127.0.0.1/settings*`，以 `document_start` 优先接管 `#pawland-settings-root` 并渲染浏览器账号配置页）与 `content/deepseek-token.js`（匹配 `https://platform.deepseek.com/*`，同步 `localStorage.userToken` 至扩展私有 `chrome.storage.local`）。
  - 所有站点请求与定时调度均在 `background/service-worker.js` 中执行；`/settings` 配置页统一承载浏览器账号增删改、启停、按需扫描已登录 Google 账号候选、立即同步、轮询间隔（30–600 秒，默认 30 秒）、端口、缓存清理与最近 30 条脱敏同步日志；Popup 保持轻量状态展示与「管理账号与设置」「全部立即同步」快捷入口。
- **篡改猴脚本规范（`script/`）**：
  - 修改脚本须保持与 `Directory.Build.props` `<Version>` 一致（执行 `.\tools\sync-version.ps1` 同步头部 `// @version`，运行期通过 `GM_info.script.version` 读取且不硬编码回退版本）并通过 `node --check`，合入 `main` 后由 CI 同步打包产出并经 GreasyFork Webhook 自动发布。
  - `@match` 仅限受支持 AI 站点与本机配对/设置页；`@connect` 仅限 `127.0.0.1`、受支持站点额度域名、`payments.google.com` 与 `accounts.google.com`；`@grant` 严禁申请 `GM_cookie`。
  - 后台轮询不再受 `document.hidden` 阻断，并允许本机 `/settings` 页面作为超轻量常驻同步页参与轮询（跨标签页经 `lastPlanAt` 节流防重复请求）。
- **本地私有缓存与脱敏**：所有凭据（`SAPISID`、`userToken`、按账号隔离的 Stitch `SNlM0e`）仅存于扩展私有存储（`chrome.storage.local` / `GM_setValue`），绝不写入发往 `127.0.0.1` 的业务快照正文或同步日志。

## 3. 本地回环桥接服务与协议 v3（`Pawland.Core/AiQuota/Bridge/`）

- **网络与安全边界**：
  - `QuotaBridgeServer` 基于 `TcpListener` 恒绑 `127.0.0.1`（`ExclusiveAddressUse = true`，默认端口 `19820`，允许范围 `1024–65535`），无管理员权限与 `urlacl` 依赖。
  - 不返回任何 `Access-Control-Allow-*`（拒绝普通网页跨站调用）；请求头上限 16 KiB、请求体上限 256 KiB（超限回 `413`）、单连接 5 秒超时、最大并发 4。
  - 持久令牌为 256-bit Base64Url 随机串，存 `ISecretStore`（`SecretSlots.UserscriptBridgeToken`），经 `CryptographicOperations.FixedTimeEquals` 校验 `X-Pawland-Token`；一键配对签发 128-bit 一次性配对码（120 秒有效、单次消费即作废）；取消配对吊销令牌，客户端收到 `401` 后自行清除本地令牌。
- **协议 v3 端点清单（兼容 v1/v2 单账号或旧客户端字段）**：
  - `GET /v1/bridge/health`：无需鉴权，返回 `app`、`protocol`（`3`）、`paired`。
  - `GET /pair`：返回严格 CSP（无内联脚本、`Cache-Control: no-store`）中文配对与安装引导页（同时引导浏览器扩展与篡改猴脚本）。
  - `POST /v1/bridge/pair`：用一次性配对码兑换持久令牌。
  - `GET /v1/bridge/plan`（需鉴权）：委托 `AiQuotaSyncQueue` 按 `QuotaEntryKey(accountId, provider)` 统一调度全部卡片（网页源与 API Key 共享同一个 `StaggeredPollIntervalMinutes` 默认 2 分钟常规门控与轮转顺序，直连来源存在且更久未更新时自动让位），返回「常规任务至多 1 条（派发即让位防队头阻塞）+ 网页手动队列任务若干条（带 `manual: true`，3 分钟派发租约）」，每条任务附带 `accountId`、可选 `accountHint`（目标 Google 邮箱）与 `authUser`（兜底槽位索引）。
  - `POST /v1/bridge/ingest`（需鉴权）：按 `(accountId, provider)`（缺省 `accountId` 回退 `"default"` 兼容 v1）接收原始响应，经 `UserscriptQuotaIngestor` 解析并调用 `AiQuotaCapsuleService.IngestSnapshot` 写缓存与触发 `SnapshotIngested` 事件；响应回传 `accountId` 与 `provider`。
  - `GET /v1/bridge/accounts`（需鉴权）：按自定义展示顺序返回全部已接入网页条目（含 `accountId`、`provider`、`displayName`、`label`、`accountHint`、`authUser`、启停、最近同步摘要与错误信息，不含凭据）。
  - `PUT /v1/bridge/accounts`（需鉴权）：接收浏览器侧保存的全部 `BridgePush` 账号清单（`accountId`、`family`、`label`、`accountHint`、`authUser`、`avatarUrl`、`providers`），严格拒绝任何 `HttpPull` 家族（如 `OpenCodeGo`）与非法来源归属；在桌面端原子替换全部浏览器侧账号并持久化、保留既有 `DisplayOrder` 顺序并清理已移除条目的快照缓存，完全不影响桌面端 API 账号。
  - `GET /settings`：返回严格 CSP 静态挂载壳页（`#pawland-settings-root`，仅允许 `style-src 'unsafe-inline'` 与 Google 头像域名 `img-src https://*.googleusercontent.com https://*.ggpht.com`），不含任何业务数据，供扩展（优先）或篡改猴脚本接管渲染浏览器账号配置页。
- **客户端状态与倒计时**：客户端请求 `plan` / `ingest` / `accounts` 携带 `X-Pawland-Poll-Seconds`（15–600 秒）、`X-Pawland-Script-Version` 与 `X-Pawland-Client-Kind`（`extension` / `userscript`），服务端记入运行态供 WPF 设置页区分扩展/脚本在线状态并展示排队倒计时。

## 4. 多账号 Google Multi-Login 路由与各源解析口径

- **多账号配置与展示**：浏览器侧主存 `managedAccounts` 清单并通过 `PUT /v1/bridge/accounts` 同步至桌面端；`GeminiWeb`、`AntigravityWeb`、`StitchWeb` 在 Core 与灵动岛以 `QuotaEntryKey(accountId, provider)` 独立存储与展示；桌面端设置页统一以平铺 `ProviderCard` 渲染全部条目：API 账号（`OpenCodeGo`）提供新增空白弹窗、独立编辑弹窗、灵动岛显隐切换、刷新与移除；浏览器同步账号保留展示、灵动岛显隐切换、拖拽排序与「在网页中管理」跳转入口。
- **Google Multi-Login 动态映射（同浏览器多账号登录）**：
  - 浏览器客户端仅在用户主动点击配置页「扫描当前浏览器已登录账号」或执行采集路由时调用 `POST https://accounts.google.com/ListAccounts?gpsia=1&source=ogb&mo=1&origin=https://gemini.google.com` 获取当前浏览器登录账号数组，建立实时 `email ↔ authuser 索引 (0, 1, 2…)` 映射；优先按任务 `accountHint`（邮箱）匹配最新索引，未命中时回退至 `authUser`（缺省 `0`），防止切换默认主账号时串号。扫描结果仅作配置页点选辅助，不自动加入账号清单，也不向桌面端推送未添加的浏览器账号。
- **各网页源只读接口口径**：
  - **Gemini**：`GET /_/BardChatUi/graphql/schemas/GEMINI_WEB_GRAPHQL/executeQuery`（附带 `authuser=<index>` 及 `Referer: https://gemini.google.com/u/<index>/usage`，剥离 `)]}'`，解析 `GXU_FIVE_HOURLY` / `GXU_WEEKLY` 池，`code == 16` 或登录页 HTML 判会话失效）。
  - **Antigravity**：`POST aicode.clients6.google.com/.../GetUserQuotaSummary`（按实际存在的 Google Cookie 计算对应请求签名段，扩展经后台会话规则修正 `Origin` 请求头且不发送 `x-origin`，动态写入 `'x-goog-authuser': '<index>'`，解析分组窗口剩余比例与重置秒数）。
  - **Stitch**：按 `accountId` 隔离缓存 `SNlM0e`；拉取 `https://stitch.google.com/u/<index>/settings` 提取该账号令牌，提交 `POST https://stitch.google.com/u/<index>/_/Nemo/data/batchexecute?rpcids=N5xENe&source-path=%2Fu%2F<index>%2Fsettings&rt=c`（解析 `wrb.fr` 内层数组索引 8/9 为今日已用与每日上限）。
  - **Google Flow（`GoogleFlowWeb`）**：按 `accountId` 隔离缓存 `flow.google.com/u/<index>/` 的短命 `SNlM0e` 与 `bl` / `f.sid`；提交 `POST https://flow.google.com/u/<index>/_/AiSandboxAngularFrontend/data/batchexecute?rpcids=nzlxg&source-path=%2Fu%2F<index>%2F&rt=c`（表单 `f.req = [[["nzlxg","[]",null,"generic"]]]` 与 `at`），内层数组解析 `[0]` 剩余点数、`[3]` 套餐等级枚举（`3` = `AI Ultra`、`2` = `AI Pro`、`1` = `AI Plus`，优先作为该 Google 账号共享套餐徽章）与 `[6][0]` 重置 Unix 秒时间戳。
  - **Gemini API（`AiStudioBillingWeb`）**：从 `https://aistudio.google.com/u/<index>/billing` 动态提取公开前端 Key（`"WIu0Nc"`，不硬编码），配合 Google `SAPISIDHASH` 签名与 `X-Goog-AuthUser` 调用 `alkalimakersuite-pa.clients6.google.com/.../MakerSuiteService/ListBillingAccounts`（供配置网页点选结算账号，`billingAccountId` 仅存浏览器私有存储）、`BatchGetCredits`（`body`：赠金余额/已用/总额、范围与过期时间）、可选 `cloudconsole-pa.clients6.google.com/.../BillingSduiService/GetSdui`（`costBody`：本月账面费用、抵扣与总费用）以及可选 `MakerSuiteService/GetEmbeddedPortalParameters` + `https://payments.google.com/payments/u/<index>/embedded_landing_page` + `https://payments.google.com/gp/w/u/<index>/embedded/prepaycredits`（提取 `.b3-balance-card-headline` 总余额与 `ds:0` 中各充值批次的购买日期/金额/失效日期，丢弃内部编号字段并封装为 `prepayBody`，不转发或记录 `ebp` 与原始 HTML；桌面端将充值批次按 FIFO 对账后与可用赠金合并，统一经 `CreditBucketSummary` 聚合为「可用余额」与「7 天内过期余额」）。
  - **WorkBuddy**：`POST /billing/meter/get-user-resource-summary`（仅取 `CreditGroups` 避免与 `Packages` 重复计数），并结合免费/付费积分包经 `CreditBucketSummary` 汇总 7 天内过期窗口与剩余积分。
  - **DeepSeek**：并行请求 `/api/v0/users/get_user_summary`、当日 `/api/v0/usage/by_api_key/amount` 与 `/cost`（`localStorage.userToken` 作为 Bearer，`code == 40002` 判登录失效）。

