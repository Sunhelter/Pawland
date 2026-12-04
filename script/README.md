# Pawland 额度同步脚本

配合 [Pawland](https://github.com/Sunhelter/Pawland) 使用的篡改猴用户脚本：在浏览器里直接读取已登录站点的 AI 额度，推送给桌面上的 Pawland 灵动岛。

Cookie、会话令牌都不离开浏览器——脚本只把各站点**只读额度接口的原始响应**交给本机 Pawland 解析。

## 支持来源

| 来源 | 站点 | 采集方式 |
| --- | --- | --- |
| Gemini | `gemini.google.com` | 浏览器同源 Cookie 请求 GraphQL 用量接口 |
| Antigravity | `antigravity.google.com` | 非 `HttpOnly` 的 `SAPISID` 现算 `SAPISIDHASH`，请求 `GetUserQuotaSummary` |
| Stitch | `stitch.google.com` | 从设置页取 Wiz XSRF 令牌后请求 `batchexecute`，读今日积分与每日上限 |
| WorkBuddy | `www.workbuddy.cn` / `*.codebuddy.cn` | 浏览器 Cookie 请求积分汇总接口 |
| DeepSeek | `platform.deepseek.com` | 页面 `localStorage.userToken` 作为 Bearer，请求三个只读接口 |

OpenCode Go 使用个人 API Key 由 Pawland 直连，与本脚本无关。

`Gemini` / `Antigravity` / `Stitch` 同属 Google，共用同一套浏览器登录态：登录一次 Google 即可覆盖三者。

## 工作原理

1. **服务端决定刷谁、何时刷。** 脚本每分钟向本机 Pawland 询问一次 `GET http://127.0.0.1:19820/v1/bridge/plan`，每次拿到「常规任务至多一条 + 手动排队任务若干条」（`accountId`、`provider`、`refreshIntervalSeconds`、`lastSyncAt`、`nextRefreshAt`、`due`，手动任务额外带 `manual: true`）。常规任务按「上次同步 / 上次派发」中较晚的那个从早到晚选一条，多个来源同时到期时也是每分钟刷一个、依次轮完；手动任务来自设置页卡片的「立即刷新」，只追加在常规任务之后，同一来源不会重复派发。某个来源因为缺缓存或站点请求失败没回包时，下一轮也会自动轮到别人，不会被它卡住队列。刷新间隔跟着 Pawland 设置页里「模型用量」的刷新间隔走，脚本不自己定时，**也不主动刷任何额度**——一切以计划下发为准。
2. **只刷下发的那一条。** 计划给什么就刷什么，把响应正文与状态码推回 `POST /v1/bridge/ingest`；计划为空时不发任何外部请求。额度怎么算完全由 Pawland 决定，脚本不解释数据。
3. **多标签页共享节奏。** 脚本用扩展私有存储记录上次计划检查时间与单任务租约（45 秒），因此全浏览器每分钟只查一次计划、同一任务不会被多个标签页重复抓取；标签页隐藏时跳过，重新可见时补一次检查。
4. **页面上下文顺手缓存。** 打开 Google 页面时缓存 `SAPISID`，打开 DeepSeek 用量页时缓存解包后的 `userToken`，打开 `stitch.google.com` 时缓存该页面的 Wiz 请求令牌。这些都只在篡改猴扩展的私有存储里，`Antigravity`、`DeepSeek` 与 `Stitch` 因此在非本站页面也能刷新。
5. **Stitch 不需要常开设置页。** 本地没有 Stitch 令牌时，脚本会自己在后台请求一次 `https://stitch.google.com/settings` 取令牌再请求额度接口；用缓存令牌失败（`400` / `401` / `403`，或返回 2xx 但响应里没有目标数据）时刷新令牌并最多重试一次，`429` 与 `5xx` 直接交给 Pawland 判定。上报的内容只有状态码与一小段可判定的文本（登录页只回一个 HTML 标记，不回传设置页正文）。前提是该 Google 账号已经访问并开通 Stitch。

## 权限与隐私

- **请求范围**：`@connect` 只列了 `127.0.0.1` 与脚本支持的各站点及其额度接口域名，脚本无法把数据发往其他主机。
- **默认匹配范围**：`@match` 只含支持的 AI 站点与本地配对页，不做全站注入。
- **不读取聊天内容、不修改页面、不写页面存储**：只在页面里读一次 Cookie 名称与 `localStorage.userToken`，不发送、不渲染、不落盘到页面。
- **凭据留在浏览器**：`SAPISID`、`localStorage.userToken`、Stitch 设置页令牌与 Cookie 只用于向各自站点发请求，**绝不写入发往 `127.0.0.1` 的请求体**；发给 Pawland 的只有额度接口响应正文、状态码、来源名与（可选的）Gemini 登录邮箱提示。
- **配对令牌**：只在首次配对时由 Pawland 下发，存于篡改猴私有存储，作为 `X-Pawland-Token` 请求头发往 `127.0.0.1`。菜单「清除本地配对与缓存」会一并删除令牌、`SAPISID`、`userToken`、Stitch 设置页令牌与全部同步状态。
- **不打印凭据**：脚本不向控制台输出任何 Cookie、令牌或响应正文。

## 安装

1. 安装脚本管理器：[Tampermonkey](https://www.tampermonkey.net/)、Violentmonkey 或 ScriptCat。
2. 安装本脚本：从 GreasyFork 页面点「安装」，或把 `pawland-quota-bridge.user.js` 拖进脚本管理器的管理面板。
3. 打开 Pawland 设置页，进入「模型用量」，点击「一键配对脚本」。
4. 浏览器会打开本机配对页 `http://127.0.0.1:19820/pair?code=...`，页面上的「配对码」显示为有效后，脚本会在 1.5 秒内自动完成配对，页面提示「配对成功」。
5. 打开任意一个已登录的 AI 站点页面，Pawland 会在一分钟内收到第一次同步结果。

> 配对失败时优先检查两件事：Pawland 是否正在运行；设置页「模型用量 → 浏览器同步脚本」里的「本地桥接端口」是否为 `19820`。若把端口改成了别的值，请在脚本菜单「设置本地端口」里填同一个端口，并按下一节的方法把 `http://127.0.0.1:<端口>/pair*` 加入用户匹配。

## 添加自定义常驻网页（例如哔哩哔哩）

默认情况下，脚本只在你打开 AI 站点页面时才会工作。若希望「一天都不打开 AI 页面也能按时同步」，可以把自己常用的网页加入**用户匹配**——脚本的运行逻辑不绑定域名，在任意匹配到的页面上都能按要求刷新全部来源。

脚本管理器把「脚本自带的 `@match`」和「用户额外添加的匹配」分开保存，因此**脚本更新或重新安装不会覆盖这份列表**。

### Tampermonkey

1. 点浏览器工具栏的 Tampermonkey 图标 → 「管理面板」。
2. 在已安装脚本列表里点「Pawland 额度同步桥接」这一行（进入编辑器）。
3. 点编辑器上方的「**设置**」标签页。
4. 找到「**包括/排除**」区域，其中有一列「**用户匹配**」（User matches）。
5. 在该列的输入框里输入要常驻的网址，例如：
   ```
   https://www.bilibili.com/*
   ```
   回车确认后点「保存」。
6. 打开（或刷新）哔哩哔哩页面，点 Tampermonkey 图标应能看到本脚本的菜单项，说明匹配已生效。

### Violentmonkey

1. 点浏览器工具栏的 Violentmonkey 图标 → 「管理面板」→ 点开「Pawland 额度同步桥接」。
2. 切到「**设置**」标签页，找到「**自定义**」区域。
3. 在「**包括**」（Includes）文本框末尾另起一行，填入：
   ```
   https://www.bilibili.com/*
   ```
4. 点「保存」，随后刷新哔哩哔哩页面确认脚本已注入。

### 说明与注意事项

- 一个页面只加一条即可；需要多个常驻站点时逐行追加。
- 常驻页面只是「触发点」：脚本不会读取该页面的任何内容，也不改动页面，只借用这个标签页的后台请求能力。
- 浏览器完全关闭时不会同步，这是扩展的固有限制；重新打开任意匹配页面后会立即补一次检查。
- `Antigravity` 与 `DeepSeek` 依赖先前缓存：若从未在浏览器里打开过 `antigravity.google.com` 或 `platform.deepseek.com`，脚本会跳过这两个来源，并在菜单「查看同步状态与常驻站点指引」里提示先访问一次。Gemini 与 WorkBuddy 只要浏览器里有登录 Cookie 即可直接刷新。
- `Stitch` 与 Gemini / Antigravity 共享 Google 登录态，不需要一直开着设置页：脚本会自己取一次设置页令牌。它要求该 Google 账号**已经访问并开通 Stitch**，否则接口会明确报「未返回额度数据」。

## 菜单

脚本管理器图标下的菜单项：

| 菜单项 | 作用 |
| --- | --- |
| 立即同步 | 立刻（跳过跨标签页节流）请求一次计划并按计划下发的内容同步：常规任务 + 设置页手动排队的任务 |
| 查看同步状态与常驻站点指引 | 展示配对状态、端口、上次计划检查时间、各来源最近一次同步结果与常驻站点操作提示 |
| 设置本地端口 | 修改本机桥接端口（需与 Pawland 设置页一致） |
| 清除本地配对与缓存 | 删除配对令牌、`SAPISID`、DeepSeek 登录令牌、Stitch 设置页令牌缓存与全部同步状态 |

## 发布到 GreasyFork

1. 确认 `pawland-quota-bridge.user.js` 头部的 `@version` 已递增，`@match` 与 `@connect` 仍是最小集合。
2. 登录 GreasyFork，选择「发布脚本」→「从 URL 导入」，填入仓库里该文件的 raw 地址；或直接粘贴源码。
3. 填写名称、简介、分类（工具 / 隐私安全）、标签（`pawland`、`ai`、`quota`），语言选简体中文。
4. 发布后 GreasyFork 会为该脚本补上 `@updateURL` / `@downloadURL` 等元数据，仓库内的源码不需要手工维护这两项。
5. 后续更新：本地改动 → 提交到 `main` → 在 GreasyFork 页面「更新脚本」重新导入，并确保版本号递增。

## 常见问题

- **提示「配对已失效」**：Pawland 侧令牌被重置（例如在设置页点了「重置配对令牌」）。回设置页重新点「一键配对脚本」即可。
- **提示「Pawland 未运行或端口无响应」**：确认 Pawland 已启动；若端口被其他程序占用，设置页会显示绑定失败原因，改端口后同步在脚本菜单里改。
- **某个来源一直显示未缓存**：按提示打开一次对应站点页面（Google 系任意页面即可缓存 `SAPISID`；DeepSeek 需打开 `platform.deepseek.com`）。
- **同步结果一直是「网页登录已失效」**：在浏览器里重新登录该站点后，从菜单「立即同步」重试。
