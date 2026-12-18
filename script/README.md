# Pawland 额度同步桥接

配合 [Pawland](https://github.com/Sunhelter/Pawland) 使用的篡改猴用户脚本（作为原生浏览器同步扩展之外的免安装备选方案）：在浏览器内读取已登录站点的 AI 额度并推送至 Pawland 灵动岛，支持后台标签页持续轮询、Google 多账号精准识别与本机可视化脚本设置页，并与 Pawland 设置页「模型用量」联动。

Cookie 与会话令牌仅保留在浏览器中，脚本仅向本机 Pawland 发送各站点**只读额度接口的原始响应**。

当前版本：`0.4.0`。

## 支持来源

| 来源 | 站点 | 采集方式 |
| --- | --- | --- |
| Gemini | `gemini.google.com` | 通过 `GM_xmlhttpRequest` 携带浏览器 Cookie 按对应 Google 账号请求用量接口 |
| Antigravity | `antigravity.google.com` | 使用非 `HttpOnly` 的 `SAPISID` 计算请求签名，按对应 Google 账号请求 `GetUserQuotaSummary` |
| Stitch | `stitch.google.com` | 按对应 Google 账号从 `/u/<authUser>/settings` 提取 Wiz XSRF 令牌后请求对应账号的 `batchexecute` |
| WorkBuddy | `www.workbuddy.cn` / `*.codebuddy.cn` | 通过 `GM_xmlhttpRequest` 携带浏览器 Cookie 请求积分汇总及资源包明细接口 |
| DeepSeek | `platform.deepseek.com` | 读取页面 `localStorage.userToken` 作为 Bearer 令牌，请求三个额度接口 |

OpenCode Go 使用个人 API Key 由 Pawland 直连，不依赖本脚本。

Gemini、Antigravity 与 Stitch 同属 Google 体系，共享浏览器登录态并支持同浏览器多账号登录（Google Multi-Login）：脚本通过 `accounts.google.com/ListAccounts` 实时建立 `email ↔ authuser` 登录顺序映射，按目标账号精准路由，切换浏览器默认主账号时也不会串号。

## 工作原理

1. **服务端统一调度刷新计划（协议 v2）**：脚本按本地配置的轮询间隔（默认 60 秒，可在脚本设置页调整为 15–600 秒）请求 `GET http://127.0.0.1:19820/v1/bridge/plan`，每次获取「至多一条常规任务 + 若干条手动排队任务」（含 `accountId`、`provider`、`accountHint`、`authUser`、`refreshIntervalSeconds`、`lastSyncAt`、`nextRefreshAt`、`due`，手动任务附带 `manual: true`）。常规任务按「上次同步 / 上次派发」中较晚时间排序，每次仅派发一个到期条目以错峰轮流更新；手动任务来自 Pawland 设置页的「立即刷新」，追加在常规任务之后且不重复派发。轮流更新间隔由 Pawland 设置页「模型用量」中的**更新间隔**控制，脚本不自行调度来源，全部以服务端下发计划为准。
2. **后台标签页持续轮询与轻量设置页常驻**：只要浏览器中存在任意已匹配标签页，即便该标签页处于后台或浏览器窗口被遮挡、最小化，定时轮询仍会持续通过 `GM_xmlhttpRequest` 拉取计划并同步额度。开启本机 `/settings` 页面中的「允许本设置页参与后台定时轮询」（默认开启）后，直接固定 `http://127.0.0.1:19820/settings` 即可作为极低内存的后台常驻同步页，无需额外配置外部常驻网站；如需 0 标签页后台常驻，也可改用 Pawland 原生浏览器同步扩展。
3. **多标签页去重与租约**：脚本通过扩展私有存储记录最近一次计划检查时间（`lastPlanAt`）及单任务租约（45 秒），确保全浏览器在每个轮询周期内仅查询一次计划、同一任务不被重复请求；切回前台时（`visibilitychange`）若距上次检查已满周期，会立即补触发一次检查。
4. **Google 多账号发现与精准路由**：已配对时，脚本定期（每 5 分钟）以及在打开或刷新 `/settings` 页面时调用只读接口 `POST https://accounts.google.com/ListAccounts?gpsia=1&source=ogb&mo=1&origin=https://gemini.google.com`，提取当前浏览器已登录的 Google 账号列表（含邮箱、昵称、登录顺序与经白名单校验的官方头像地址）并上报至 `POST /v1/bridge/browser-accounts`（Pawland 仅驻留内存态，供「添加账号」弹窗点选，不落盘、不写日志，头像地址仅用于本地界面展示）。执行 Google 体系任务时，优先按任务 `accountHint`（邮箱）大小写不敏感匹配最新 `authUserIndex`，未命中时回退至 `task.authUser` 或 `0`，分别路由至 Gemini（`&authuser=<index>` 与对应 `Referer`）、Antigravity（`x-goog-authuser: <index>`）与 Stitch（`/u/<index>/settings` 与 `/u/<index>/_/Nemo/data/batchexecute`）。
5. **按计划执行采集与状态上报**：仅请求计划中下发的来源，将原始响应正文、状态码与 `accountId` 推送至 `POST /v1/bridge/ingest`，业务解析完全由 Pawland 完成。所有鉴权请求均附带 `X-Pawland-Poll-Seconds`、`X-Pawland-Script-Version` 与 `X-Pawland-Client-Kind: userscript` 请求头，供 Pawland 区分客户端类型并计算倒计时。
6. **页面上下文令牌缓存与按账号隔离**：访问对应站点时自动更新扩展私有存储中的本地缓存：Google 页面缓存 `SAPISID`，DeepSeek 平台页缓存解包后的登录令牌；Stitch 的 Wiz XSRF 令牌则按 `accountId` 隔离存储（并记录对应登录顺序，账号顺序变化时自动失效重取）。本地无对应账号 Stitch 令牌时，脚本会在后台请求一次 `https://stitch.google.com/u/<authUser>/settings` 提取令牌后再请求额度接口；使用缓存令牌失败（`400` / `401` / `403`，或返回 2xx 但响应不含目标数据）时自动刷新并最多重试一次，`429` 与 `5xx` 直接透传给 Pawland 判定。前提为该 Google 账号已访问并开通 Stitch。

## 脚本设置页

篡改猴扩展菜单仅保留一项「打开脚本设置」，点击后将在新标签页打开 `http://127.0.0.1:<端口>/settings`。该页面由本机 Pawland 提供壳页并由脚本接管渲染，分为四个分区：

1. **连接与基础设置**：展示配对状态、脚本版本、桥接连接状态、已发现的浏览器 Google 账号数量与 Pawland 更新间隔；提供「允许本设置页参与后台定时轮询」开关（默认开启），支持修改脚本轮询间隔（15–600 秒，默认 60 秒，保存后经账号清单端点上报至 Pawland）、本地桥接端口（1024–65535，默认 `19820`）以及清空无效凭据与缓存（按当前已接入的 `accountId` 集合精准清理已移除账号的 Stitch 缓存与无对应来源的本地缓存，不解除配对、不清空日志）。
2. **已接入账号与主动同步**：按账号条目列出 Pawland 中已接入的网页来源（含账号备注、邮箱、按 `accountId` 隔离的 Stitch 令牌缓存状态、启用/暂停状态、当前额度摘要、最近同步时间与错误信息）。点击单个已启用账号的「立即同步」将透传完整账号与登录顺序信息直接请求对应站点并推送至 Pawland；顶部同时提供「全部立即同步」与「刷新状态」。
3. **常驻网页后台同步**：说明后台标签页与固定本设置页的持续同步方式（以及改用原生浏览器同步扩展实现 0 标签页常驻的路径），并展示已配置的用户匹配规则与添加方法。
4. **最近同步日志**：按时间倒序展示最近 20 条（本地最多保留 30 条）同步记录，包含时间、来源、脱敏账号标识或备注、触发方式（定时计划 / 手动直连）、结果状态与状态说明，支持一键清空。

## 权限与隐私

- **请求范围**：`@connect` 仅包含 `127.0.0.1`、`accounts.google.com` 与受支持站点的额度接口域名，脚本无法向其他主机发送数据。其中 `accounts.google.com` 仅用于只读调用 `ListAccounts`，实现多 Google 账号自动发现与防串号路由。
- **默认匹配范围**：`@match` 仅包含受支持的 AI 站点、本地配对页 `http://127.0.0.1:19820/pair*` 与本地设置页 `http://127.0.0.1:19820/settings*`，不做全站注入。
- **不申请 `GM_cookie`**：脚本仅在页面上下文中读取必要值，不使用 Cookie 导出接口。
- **不读取聊天内容、不修改页面、不写入页面存储**：仅按需读取指定 Cookie 项与 `localStorage.userToken`，不修改 DOM，不写入目标站点存储。
- **凭据仅保留在浏览器**：`SAPISID`、`localStorage.userToken`、按账号隔离的 Stitch 设置页令牌与 Cookie 仅用于请求各自站点接口，**绝不写入发往 `127.0.0.1` 的业务快照请求体**；发送至 Pawland 的快照数据仅包含额度接口原始响应、状态码、来源与账号标识，以及可选的账号邮箱提示；通过 `/v1/bridge/browser-accounts` 上报的已登录 Google 账号摘要仅驻留 Pawland 内存态，不落盘、不写日志。
- **配对令牌**：仅在首次配对时由 Pawland 签发并保存于篡改猴私有存储，通过 `X-Pawland-Token` 请求头发送至 `127.0.0.1`。解除配对在 Pawland 设置页操作，脚本收到 `401` 后会自行清除令牌。
- **日志脱敏与零控制台泄露**：本地同步日志对邮箱做脱敏处理，仅记录时间、来源、脱敏账号标识、触发方式、结果状态与简短说明，严禁向控制台或日志输出邮箱原文、头像地址、凭据、令牌或原始响应正文；Google 头像地址仅放行官方头像域名（`googleusercontent.com` / `ggpht.com`）并仅用于本地界面展示。

## 安装

1. 安装脚本管理器扩展：[Tampermonkey](https://www.tampermonkey.net/)、Violentmonkey 或 ScriptCat。
2. 安装本脚本：在 GreasyFork 页面点击「安装」，或将 `pawland-quota-bridge.user.js` 拖入脚本管理器的管理面板。
3. 打开 Pawland 设置页，进入「模型用量」，点击「一键配对」。
4. 浏览器将打开本地配对页 `http://127.0.0.1:19820/pair?code=...`。确认配对码有效后，脚本将自动完成配对并显示「配对成功」，同时向 Pawland 上报当前浏览器已登录的 Google 账号列表。
5. 固定本机脚本设置页 `http://127.0.0.1:19820/settings`，或打开任意已登录的受支持 AI 站点页面，Pawland 将在 1 分钟内收到首次同步结果。
6. 后续如需调整轮询间隔、查看账号状态或手动同步，可点击篡改猴图标选择「打开脚本设置」，或在 Pawland 设置页「浏览器同步脚本」卡片中点击「脚本设置」。

> 若配对失败，请依次检查：Pawland 是否正在运行；设置页「模型用量 → 浏览器同步脚本」中的「本地桥接端口」是否为 `19820`。如已修改默认端口，需在脚本设置页同步修改端口，并按下一节说明将 `http://127.0.0.1:<端口>/settings*` 与 `http://127.0.0.1:<端口>/pair*` 添加至用户匹配。

## 后台常驻与自定义常驻网页（例如哔哩哔哩）

当前版本已支持后台标签页持续轮询，可通过以下任一方式保持后台同步：

- **方式一（推荐免配置）**：保持本机脚本设置页 `http://127.0.0.1:19820/settings` 固定在浏览器标签栏（默认已开启「允许本设置页参与后台定时轮询」），内存占用极低。
- **方式二（0 标签页常驻）**：改用 Pawland 原生浏览器同步扩展，无需打开任何标签页即可在后台持续同步。
- **方式三（添加自定义常驻网页）**：将日常长期打开的网站添加至脚本管理器的**用户匹配**——脚本逻辑不绑定特定域名，在任意匹配页面（含后台标签页）上均可执行同步。

脚本管理器将脚本自带的 `@match` 与用户添加的匹配规则分开存储，因此**脚本更新或重新安装不会覆盖自定义列表**。

### 在已匹配页面上操作（推荐）

1. 点击浏览器右上角篡改猴图标，选择「打开脚本设置」。
2. 在「常驻网页后台同步」分区查看已配置的常驻网页与添加方式。
3. 点击浏览器右上角篡改猴图标，展开「Pawland 额度同步桥接」右侧箭头并点击「编辑」，切换至脚本编辑器顶部的「设置」页签，在「包括/排除 → 用户匹配」中粘贴网址并保存。

### 在非匹配页面上操作

1. 点击浏览器右上角篡改猴图标，进入「管理面板」。
2. 打开「Pawland 额度同步桥接」，切换至脚本编辑器顶部的「设置」页签。
3. 在「包括/排除」区域的「用户匹配」（User matches）中添加常用网址，例如：
   ```
   https://www.bilibili.com/*
   ```
   回车确认后点击「保存」。

### Violentmonkey

1. 点击浏览器工具栏的 Violentmonkey 图标，进入「管理面板」并打开「Pawland 额度同步桥接」。
2. 切换至「设置」标签页，定位至「自定义」区域。
3. 在「包括」（Includes）文本框末尾另起一行，填入：
   ```
   https://www.bilibili.com/*
   ```
4. 点击「保存」，随后刷新目标页面以确认脚本已加载。

### 说明与注意事项

- 每个常驻站点添加一条规则即可，支持逐行追加多个站点。
- 修改本地桥接端口为非 `19820` 时，除 `http://127.0.0.1:<端口>/settings*` 外，还需补充 `http://127.0.0.1:<端口>/pair*`，否则设置页与配对页均不会被脚本接管。
- 常驻页面仅用于维持脚本后台运行：脚本不读取或修改页面内容，仅在该标签页环境中执行定时同步。
- 浏览器完全关闭时无法同步（受扩展运行机制限制）；重新打开任意匹配页面后将立即执行一次计划检查。
- Antigravity 与 DeepSeek 依赖本地缓存：若从未在浏览器中访问过 Google 站点或 `platform.deepseek.com`，脚本将跳过对应来源，设置页中对应缓存状态显示为「Google 凭据：未缓存」或「登录令牌：未缓存」。Gemini 与 WorkBuddy 只要浏览器中存在有效登录 Cookie 即可直接同步。
- Stitch 与 Gemini / Antigravity 共享 Google 登录态，无需保持设置页打开，脚本会按目标账号的登录顺序自动获取并按 `accountId` 隔离缓存设置页令牌。该 Google 账号需**已访问并开通 Stitch**，否则 Pawland 将提示「Stitch 未向该 Google 账号返回额度数据」。

## 菜单

脚本管理器菜单仅保留一项入口：

| 菜单项 | 作用 |
| --- | --- |
| 打开脚本设置 | 在新标签页打开 `http://127.0.0.1:<端口>/settings`，集中管理轮询间隔、本设置页后台常驻开关、本地端口、Google 账号发现状态、缓存清理、常驻站点提示、多账号主动同步与同步日志 |

## 发布到 GreasyFork

1. 确认 `pawland-quota-bridge.user.js` 头部的 `@version` 已递增，且 `@match` 与 `@connect` 保持最小权限集合。
2. 登录 GreasyFork，选择「发布脚本」→「从 URL 导入」，填入仓库内该文件的 raw 地址，或直接粘贴源码。
3. 填写名称、简介、分类（工具 / 隐私安全）、标签（`pawland`、`ai`、`quota`），语言选择简体中文。
4. 发布后 GreasyFork 会自动补充 `@updateURL` 与 `@downloadURL` 元数据，仓库源码中无需手工维护。
5. 后续更新流程：提交修改至 `main` 后，在 GreasyFork 页面执行「更新脚本」重新导入，并确保版本号递增。

## 常见问题

- **提示「配对已失效」**：Pawland 侧令牌已被吊销（例如在设置页点击了「取消配对」）。返回 Pawland 设置页重新点击「一键配对」即可；脚本收到 `401` 后会自动清除本地令牌。
- **提示「Pawland 未运行或端口无响应」**：请确认 Pawland 已启动；若端口被其他程序占用，设置页会显示绑定失败原因，修改端口后在脚本设置页同步修改即可。
- **某来源持续显示「未缓存」**：请按提示访问一次对应站点页面（Google 凭据需访问 `gemini.google.com`、`antigravity.google.com` 或 `stitch.google.com`；DeepSeek 登录令牌需访问 `platform.deepseek.com`）。
- **多 Google 账号切换默认账号后是否会串号**：不会。脚本在每次同步 Google 来源前通过 `accounts.google.com/ListAccounts` 实时核对邮箱对应的 `authuser` 索引，并动态路由请求；若 Stitch 对应的登录顺序发生变化，也会自动失效旧令牌并重新提取。
- **点击「立即刷新」后响应较慢**：按钮会显示「已加入更新队列（N 秒）」，等待时长由脚本轮询间隔决定；可在脚本设置页调小轮询间隔以缩短等待。
- **同步结果持续提示「网页登录已失效」**：请在浏览器中重新登录对应站点，随后在脚本设置页点击该账号的「立即同步」重试。
