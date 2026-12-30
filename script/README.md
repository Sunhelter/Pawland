# Pawland 额度同步桥接

配合 [Pawland](https://github.com/Sunhelter/Pawland) 使用的篡改猴用户脚本（作为原生浏览器同步扩展之外的免安装备选方案；推荐优先从 [Microsoft Edge 加载项](https://microsoftedge.microsoft.com/addons/detail/gopmjdmmiplgcohbdigcjapaigeghbhj) 安装「Pawland 额度同步」扩展，说明见 [扩展文档](../extension/README.md)）：在浏览器内读取已登录站点的 AI 额度并推送至 Pawland 灵动岛，支持后台标签页持续轮询、Google 多账号精准识别与本机可视化脚本设置页，并与 Pawland 设置页「模型用量」联动。

Cookie 与会话令牌仅保留在浏览器中，脚本仅向本机 Pawland 发送各站点**只读额度接口的原始响应**。

版本号与桌面端 [Directory.Build.props](../Directory.Build.props) 保持同步，以脚本头部 `// @version` 为运行期唯一来源（修改桌面端版本后执行 `.\tools\sync-version.ps1` 自动同步）。

## 支持来源

| 来源 | 站点 | 采集方式 |
| --- | --- | --- |
| Gemini | `gemini.google.com` | 通过 `GM_xmlhttpRequest` 携带浏览器 Cookie 按对应 Google 账号请求用量接口 |
| Antigravity | `antigravity.google.com` | 使用非 `HttpOnly` 的 `SAPISID` 计算请求签名，按对应 Google 账号请求 `GetUserQuotaSummary` |
| Stitch | `stitch.google.com` | 按对应 Google 账号从 `/u/<authUser>/settings` 提取 Wiz XSRF 令牌后请求对应账号的 `batchexecute` |
| Google Flow | `flow.google.com` | 按对应 Google 账号从 `/u/<authUser>/` 提取页面令牌与构建参数后请求 `batchexecute` 获取点数与套餐等级 |
| Gemini API | `aistudio.google.com` | 从 `/u/<authUser>/billing` 动态提取公开前端密钥，结合 `SAPISID` 请求签名查询赠金与本月费用 |
| WorkBuddy | `www.workbuddy.cn` / `*.codebuddy.cn` | 通过 `GM_xmlhttpRequest` 携带浏览器 Cookie 请求积分汇总及资源包明细接口 |
| DeepSeek | `platform.deepseek.com` | 读取页面 `localStorage.userToken` 作为 Bearer 令牌，请求三个额度接口 |

OpenCode Go 使用个人 API Key 由 Pawland 直连，不依赖本脚本。

Gemini、Antigravity、Stitch、Google Flow 与 Gemini API 同属 Google 体系，共享浏览器登录态并支持同浏览器多账号登录（Google Multi-Login）：脚本通过 `accounts.google.com/ListAccounts` 实时建立 `email ↔ authuser` 登录顺序映射，按目标账号精准路由，切换浏览器默认主账号时也不会串号。

## 工作原理

1. **浏览器侧管理账号并同步清单（协议 v3）**：浏览器账号清单（`managedAccounts`）保存在脚本私有存储中，并在 `http://127.0.0.1:19820/settings` 页面中统一添加、编辑、启停与删除。每次变更（以及桌面端账号清单为空时）都会通过 `PUT http://127.0.0.1:19820/v1/bridge/accounts` 原子同步至 Pawland，不影响桌面端 API 直连账号（如 OpenCode Go）。
2. **与浏览器同步扩展共存退让**：在 `/settings` 页面中，若检测到「Pawland 额度同步」浏览器同步扩展已接管或正在接管页面，脚本会立即停止渲染与观察，不在本页启动轮询，由扩展优先接管。
3. **服务端统一调度刷新计划**：脚本按本地配置的轮询间隔（默认 60 秒，可在配置页调整为 15–600 秒）请求 `GET http://127.0.0.1:19820/v1/bridge/plan` 上报在线心跳并获取刷新计划（常规错峰任务至多 1 条 + 手动队列任务若干条），实际执行以本地 `managedAccounts` 中已启用条目为准，并尊重桌面端的更新间隔节流。
4. **后台标签页持续轮询与轻量设置页常驻**：只要浏览器中存在任意已匹配标签页，即便该标签页处于后台或浏览器窗口被遮挡、最小化，定时轮询仍会持续通过 `GM_xmlhttpRequest` 拉取计划并同步额度。开启本机 `/settings` 页面中的「允许本设置页参与后台定时轮询」（默认开启）后，直接固定 `http://127.0.0.1:19820/settings` 即可作为低内存的后台常驻同步页，无需额外配置外部常驻网站；如需 0 标签页后台常驻，也可改用 Pawland 原生浏览器同步扩展。
5. **多标签页去重与租约**：脚本通过扩展私有存储记录最近一次计划检查时间（`lastPlanAt`）及单任务租约（45 秒），确保全浏览器在每个轮询周期内仅查询一次计划、同一任务不被重复请求；切回前台时（`visibilitychange`）若距上次检查已满周期，会立即补触发一次检查。
6. **Google 多账号按需扫描与精准路由**：仅当用户在 `/settings` 配置页点击「扫描当前浏览器已登录账号」按钮时，脚本才会按需调用只读接口 `POST https://accounts.google.com/ListAccounts?gpsia=1&source=ogb&mo=1&origin=https://gemini.google.com` 返回当前浏览器已登录的 Google 账号候选（供点选填入邮箱、登录顺序与经白名单校验的官方头像地址，不自动入库、不主动向桌面端上报未添加的账号）。执行 Google 体系任务时，优先按任务 `accountHint`（邮箱）大小写不敏感匹配最新 `authUserIndex`，未命中时回退至账号配置的 `authUser` 或 `0`，分别路由至 Gemini（`&authuser=<index>` 与对应 `Referer`）、Antigravity（`x-goog-authuser: <index>`）、Stitch（`/u/<index>/settings` 与 `/u/<index>/_/Nemo/data/batchexecute`）、Google Flow（`/u/<index>/` 与 `/u/<index>/_/AiSandboxAngularFrontend/data/batchexecute`）及 Gemini API（`/u/<index>/billing` 与 `X-Goog-AuthUser: <index>`）。
7. **按计划执行采集与状态上报**：仅请求已启用的计划任务，将原始响应正文、状态码与 `accountId` 推送至 `POST /v1/bridge/ingest`，业务解析完全由 Pawland 完成。所有鉴权请求均附带 `X-Pawland-Poll-Seconds`、`X-Pawland-Script-Version` 与 `X-Pawland-Client-Kind: userscript` 请求头，供 Pawland 区分客户端类型并计算倒计时。
8. **页面上下文令牌缓存与按账号隔离**：访问对应站点时自动更新扩展私有存储中的本地缓存：Google 页面缓存 `SAPISID`，AI Studio 页面缓存公开前端密钥，DeepSeek 平台页缓存解包后的登录令牌；Stitch 与 Google Flow 的页面令牌则按 `accountId` 隔离存储（并记录对应登录顺序，账号顺序或登录顺序配置变化时自动失效重取）。本地无对应账号页面令牌时，脚本会在后台请求对应页面提取令牌后再请求额度接口；使用缓存令牌失败（`400` / `401` / `403`，或返回 2xx 但响应不含目标数据）时自动刷新并最多重试一次，`429` 与 `5xx` 原样转发给 Pawland 判定。Gemini API 支持在配置页按需扫描并单选绑定结算账号（`billingAccountId` 仅保存于脚本私有存储），未绑定时在首次同步自动选取首个结算账号，并同时采集赠金与本月费用。

## 浏览器账号配置页（`/settings`）

篡改猴扩展菜单仅保留一项「管理浏览器账号与设置」，点击后将在新标签页打开 `http://127.0.0.1:<端口>/settings`。若未同时启用浏览器同步扩展，脚本将接管该页面并渲染「Pawland 额度同步 · 浏览器账号配置（篡改猴脚本）」，分为四个分区：

1. **连接与基础设置**：展示配对状态、脚本版本、桥接连接状态与 Pawland 更新间隔；提供「允许本设置页参与后台定时轮询」开关（默认开启），支持修改脚本轮询间隔（15–600 秒，默认 60 秒，保存后经账号清单端点上报至 Pawland）、本地桥接端口（1024–65535，默认 `19820`）以及清空无效凭据与缓存（按桌面端与本地已配置账号并集核对，精准清理已移除账号的缓存，不解除配对、不清空日志）。
2. **浏览器账号管理**：
   - **添加账号**：支持选择 `Google 账号`、`WorkBuddy` 或 `DeepSeek`。选择 `Google 账号` 时，可点击「扫描当前浏览器已登录账号」作为候选点选，或手动输入邮箱与登录顺序（1–20），显式勾选 `Gemini` / `Antigravity` / `Stitch` / `Google Flow` / `Gemini API`（附「去开通」外链）及可选备注；勾选 `Gemini API` 时可点击「扫描结算账号」并单选绑定结算账号；选择 `WorkBuddy` / `DeepSeek` 时可填写可选备注并附登录站点外链。保存后写入本地 `managedAccounts`，经 `PUT /v1/bridge/accounts` 同步至 Pawland，并立即采集新增条目。
   - **已配置账号**：合并展示桌面端 `/v1/bridge/accounts` 返回的同步摘要、最近同步时间、状态与错误信息（附「重新登录」外链），Google 账号套餐等级徽章优先显示 `Google Flow` 套餐等级；支持**编辑**、**启停开关**（Google 账号支持各子服务独立启停）、按账号或单个服务**立即同步**、**全部立即同步**、**刷新状态**与行内二次确认**删除**。
3. **常驻网页后台同步**：说明后台标签页与固定本设置页的持续同步方式（以及改用原生浏览器同步扩展实现 0 标签页常驻与扩展优先接管规则），并展示已配置的用户匹配规则与添加方法。
4. **最近同步日志**：按时间倒序展示最近 20 条（本地最多保留 30 条）同步记录，包含时间、来源、脱敏账号标识或备注、触发方式（定时计划 / 手动直连）、结果状态与状态说明，支持一键清空。

## 权限与隐私

- **请求范围**：`@connect` 仅包含 `127.0.0.1`、`accounts.google.com` 与受支持站点的额度接口域名（含 `flow.google.com`、`aistudio.google.com`、`alkalimakersuite-pa.clients6.google.com`、`cloudconsole-pa.clients6.google.com`），脚本无法向其他主机发送数据。其中 `accounts.google.com` 仅用于只读调用 `ListAccounts`，实现多 Google 账号按需扫描候选与防串号路由。
- **默认匹配范围**：`@match` 仅包含受支持的 AI 站点（含 `flow.google.com` 与 `aistudio.google.com`）、本地配对页 `http://127.0.0.1:19820/pair*` 与本地设置页 `http://127.0.0.1:19820/settings*`，不做全站注入。
- **不申请 `GM_cookie`**：脚本仅在页面上下文中读取必要值，不使用 Cookie 导出接口。
- **不读取聊天内容、不修改页面、不写入页面存储**：仅按需读取指定 Cookie 项与 `localStorage.userToken`，不修改 DOM，不写入目标站点存储。
- **凭据仅保留在浏览器**：`SAPISID`、`localStorage.userToken`、按账号隔离的页面令牌、`billingAccountId` 与 Cookie 仅用于请求各自站点接口，**绝不写入发往 `127.0.0.1` 的业务快照请求体或 `PUT /v1/bridge/accounts` 账号清单载荷**；发送至 Pawland 的快照数据仅包含额度接口原始响应、状态码、来源与账号标识，以及可选的账号邮箱提示；同步至 Pawland 的 `managedAccounts` 清单不包含任何凭据或结算账号编号，Google 头像地址仅放行官方头像域名（`googleusercontent.com` / `ggpht.com`）并仅用于本地界面展示。
- **配对令牌**：仅在首次配对时由 Pawland 签发并保存于篡改猴私有存储，通过 `X-Pawland-Token` 请求头发送至 `127.0.0.1`。解除配对在 Pawland 设置页操作，脚本收到 `401` 后会自行清除令牌。
- **日志脱敏与零控制台泄露**：本地同步日志对邮箱做脱敏处理，仅记录时间、来源、脱敏账号标识、触发方式、结果状态与简短说明，严禁向控制台或日志输出邮箱原文、头像地址、凭据、令牌或原始响应正文；Google 头像地址仅放行官方头像域名（`googleusercontent.com` / `ggpht.com`）并仅用于本地界面展示。

## 安装

1. 安装脚本管理器扩展：[Tampermonkey](https://www.tampermonkey.net/)、Violentmonkey 或 ScriptCat。
2. 安装本脚本：在 GreasyFork 页面点击「安装」，或将 `pawland-quota-bridge.user.js` 拖入脚本管理器的管理面板。
3. 打开 Pawland 设置页，进入「模型用量」，点击「一键配对」。
4. 浏览器将打开本地配对页 `http://127.0.0.1:19820/pair?code=…`。确认配对码有效后，脚本将自动完成配对并显示「配对成功」。
5. 打开 `http://127.0.0.1:19820/settings`（或在篡改猴菜单点击「管理浏览器账号与设置」，亦可在 Pawland 设置页「模型用量」点击「管理浏览器账号」），在「浏览器账号管理」区添加需要同步的账号并保存，脚本将同步清单至 Pawland 并立即采集一次。
6. 如需持续后台同步，固定 `http://127.0.0.1:19820/settings` 或保持任意已匹配页面打开即可；若与浏览器同步扩展同时启用，将由扩展优先接管 `/settings` 与后台同步。

> 若配对失败，请依次检查：Pawland 是否正在运行；设置页「模型用量 → 浏览器同步脚本」中的「本地桥接端口」是否为 `19820`。如已修改默认端口，需在脚本设置页同步修改端口，并按下一节说明将 `http://127.0.0.1:<端口>/settings*` 与 `http://127.0.0.1:<端口>/pair*` 添加至用户匹配。

## 后台常驻与自定义常驻网页（例如哔哩哔哩）

当前版本已支持后台标签页持续轮询，可通过以下任一方式保持后台同步：

- **方式一（推荐免配置）**：保持本机脚本设置页 `http://127.0.0.1:19820/settings` 固定在浏览器标签栏（默认已开启「允许本设置页参与后台定时轮询」），内存占用极低。
- **方式二（0 标签页常驻，推荐）**：前往 [Microsoft Edge 加载项](https://microsoftedge.microsoft.com/addons/detail/gopmjdmmiplgcohbdigcjapaigeghbhj) 安装 Pawland 原生浏览器同步扩展（Chrome 手动加载见 [扩展文档](../extension/README.md)），无需打开任何标签页即可在后台持续同步。
- **方式三（添加自定义常驻网页）**：将日常长期打开的网站添加至脚本管理器的**用户匹配**——脚本逻辑不绑定特定域名，在任意匹配页面（含后台标签页）上均可执行同步。

脚本管理器将脚本自带的 `@match` 与用户添加的匹配规则分开存储，因此**脚本更新或重新安装不会覆盖自定义列表**。

### 在已匹配页面上操作（推荐）

1. 点击浏览器右上角篡改猴图标，选择「管理浏览器账号与设置」。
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
| 管理浏览器账号与设置 | 在新标签页打开 `http://127.0.0.1:<端口>/settings`，管理浏览器账号、轮询间隔、本设置页后台常驻开关、本地端口、缓存清理、常驻站点提示与同步日志 |

## 发布到 GreasyFork

1. 确认 `pawland-quota-bridge.user.js` 头部的 `@version` 已递增，且 `@match` 与 `@connect` 保持最小权限集合。
2. 登录 GreasyFork，选择「发布脚本」→「从 URL 导入」，填入仓库内该文件的 raw 地址，或直接粘贴源码。
3. 填写名称、简介、分类（工具 / 隐私安全）、标签（`pawland`、`ai`、`quota`），语言选择简体中文。
4. 发布后 GreasyFork 会自动补充 `@updateURL` 与 `@downloadURL` 元数据，仓库源码中无需手工维护。
5. 后续更新流程：提交修改至 `main` 后，在 GreasyFork 页面执行「更新脚本」重新导入，并确保版本号递增。

## 常见问题

- **提示「配对已失效」**：Pawland 侧令牌已被吊销（例如在设置页点击了「取消配对」）。返回 Pawland 设置页重新点击「一键配对」即可；脚本收到 `401` 后会自动清除本地令牌。
- **提示「Pawland 未运行或端口无响应」**：请确认 Pawland 已启动；若端口被其他程序占用，设置页会显示绑定失败原因，修改端口后在脚本设置页同步修改即可。
- **某来源持续显示「未缓存」**：请按提示访问一次对应站点页面（Google 凭据需访问 `gemini.google.com`、`antigravity.google.com`、`stitch.google.com`、`flow.google.com` 或 `aistudio.google.com`；DeepSeek 登录令牌需访问 `platform.deepseek.com`）。
- **多 Google 账号切换默认账号后是否会串号**：不会。脚本在每次同步 Google 来源前通过 `accounts.google.com/ListAccounts` 实时核对邮箱对应的 `authuser` 索引，并动态路由请求；若 Stitch 对应的登录顺序发生变化，也会自动失效旧令牌并重新提取。
- **点击「立即刷新」后响应较慢**：按钮会显示「已加入更新队列（N 秒）」，等待时长由脚本轮询间隔决定；可在脚本设置页调小轮询间隔以缩短等待。
- **同步结果持续提示「网页登录已失效」**：请在浏览器中重新登录对应站点，随后在脚本设置页点击该账号的「立即同步」重试。
