# Pawland 额度同步脚本

配合 [Pawland](https://github.com/Sunhelter/Pawland) 使用的油猴用户脚本：在浏览器里直接读取已登录站点的 AI 额度，推送给桌面上的 Pawland 灵动岛。

Cookie、会话令牌都不离开浏览器——脚本只把各站点**只读额度接口的原始响应**交给本机 Pawland 解析。

## 支持来源

| 来源 | 站点 | 采集方式 |
| --- | --- | --- |
| Gemini | `gemini.google.com` | 浏览器同源 Cookie 请求 GraphQL 用量接口 |
| Antigravity | `antigravity.google.com` | 非 `HttpOnly` 的 `SAPISID` 现算 `SAPISIDHASH`，请求 `GetUserQuotaSummary` |
| WorkBuddy | `www.workbuddy.cn` / `*.codebuddy.cn` | 浏览器 Cookie 请求积分汇总接口 |
| DeepSeek | `platform.deepseek.com` | 页面 `localStorage.userToken` 作为 Bearer，请求三个只读接口 |

OpenCode Go 使用个人 API Key 由 Pawland 直连，与本脚本无关。

## 工作原理

1. **服务端决定刷谁、何时刷。** 脚本每分钟向本机 Pawland 询问一次 `GET http://127.0.0.1:19820/v1/bridge/plan`，计划里列出当前已启用来源的 `refreshIntervalSeconds`、`lastSyncAt`、`nextRefreshAt` 与 `due`。刷新间隔跟着 Pawland 设置页里「模型用量」的刷新间隔走，脚本不自己定时。
2. **只刷到期的来源。** 仅当 `due === true` 时才向对应站点发起一次只读请求，把响应正文与状态码推回 `POST /v1/bridge/ingest`。额度怎么算完全由 Pawland 决定，脚本不解释数据。
3. **多标签页共享节奏。** 脚本用扩展私有存储记录上次计划检查时间与单任务租约（45 秒），因此全浏览器每分钟只查一次计划、同一任务不会被多个标签页重复抓取；标签页隐藏时跳过，重新可见时补一次检查。
4. **页面上下文顺手缓存。** 打开 Google 页面时缓存 `SAPISID`，打开 DeepSeek 用量页时缓存解包后的 `userToken`。这两项只在油猴扩展的私有存储里，`Antigravity` 与 `DeepSeek` 因此在非本站页面也能刷新。

## 权限与隐私

- **请求范围**：`@connect` 只列了 `127.0.0.1` 与四个站点及其额度接口域名，脚本无法把数据发往其他主机。
- **默认匹配范围**：`@match` 只含四个 AI 站点与本地配对页，不做全站注入。
- **不读取聊天内容、不修改页面、不写页面存储**：只在页面里读一次 Cookie 名称与 `localStorage.userToken`，不发送、不渲染、不落盘到页面。
- **凭据留在浏览器**：`SAPISID`、`localStorage.userToken`、Cookie 只用于向各自站点发请求，**绝不写入发往 `127.0.0.1` 的请求体**；发给 Pawland 的只有额度接口响应正文、状态码、来源名与（可选的）Gemini 登录邮箱提示。
- **配对令牌**：只在首次配对时由 Pawland 下发，存于油猴私有存储，作为 `X-Pawland-Token` 请求头发往 `127.0.0.1`。菜单「清除本地配对与缓存」会一并删除令牌、`SAPISID`、`userToken` 与全部同步状态。
- **不打印凭据**：脚本不向控制台输出任何 Cookie、令牌或响应正文。

## 安装

1. 安装脚本管理器：[Tampermonkey](https://www.tampermonkey.net/)、Violentmonkey 或 ScriptCat。
2. 安装本脚本：从 GreasyFork 页面点「安装」，或把 `pawland-quota-bridge.user.js` 拖进脚本管理器的管理面板。
3. 打开 Pawland 设置页，进入「模型用量」，点击「一键配对脚本」。
4. 浏览器会打开本机配对页 `http://127.0.0.1:19820/pair?code=...`，页面上的「配对码」显示为有效后，脚本会在 1.5 秒内自动完成配对，页面提示「配对成功」。
5. 打开任意一个已登录的 AI 站点页面，Pawland 会在一分钟内收到第一次同步结果。

> 配对失败时优先检查两件事：Pawland 是否正在运行；设置页里的「桥接端口」是否为 `19820`。若把端口改成了别的值，请在脚本菜单「设置本地端口」里填同一个端口，并按下一节的方法把 `http://127.0.0.1:<端口>/pair*` 加入用户匹配。

## 添加自定义常驻网页（例如抖音）

默认情况下，脚本只在你打开 AI 站点页面时才会工作。若希望「一天都不打开 AI 页面也能按时同步」，可以把自己常用的网页加入**用户匹配**——脚本的运行逻辑不绑定域名，在任意匹配到的页面上都能按要求刷新全部来源。

脚本管理器把「脚本自带的 `@match`」和「用户额外添加的匹配」分开保存，因此**脚本更新或重新安装不会覆盖这份列表**。

### Tampermonkey

1. 点浏览器工具栏的 Tampermonkey 图标 → 「管理面板」。
2. 在已安装脚本列表里点「Pawland 额度同步桥接」这一行（进入编辑器）。
3. 点编辑器上方的「**设置**」标签页。
4. 找到「**包括/排除**」区域，其中有一列「**用户匹配**」（User matches）。
5. 在该列的输入框里输入要常驻的网址，例如：
   ```
   https://www.douyin.com/*
   ```
   回车确认后点「保存」。
6. 打开（或刷新）抖音页面，点 Tampermonkey 图标应能看到本脚本的菜单项，说明匹配已生效。

### Violentmonkey

1. 点浏览器工具栏的 Violentmonkey 图标 → 「管理面板」→ 点开「Pawland 额度同步桥接」。
2. 切到「**设置**」标签页，找到「**自定义**」区域。
3. 在「**包括**」（Includes）文本框末尾另起一行，填入：
   ```
   https://www.douyin.com/*
   ```
4. 点「保存」，随后刷新抖音页面确认脚本已注入。

### 说明与注意事项

- 一个页面只加一条即可；需要多个常驻站点时逐行追加。
- 常驻页面只是「触发点」：脚本不会读取该页面的任何内容，也不改动页面，只借用这个标签页的后台请求能力。
- 浏览器完全关闭时不会同步，这是扩展的固有限制；重新打开任意匹配页面后会立即补一次检查。
- `Antigravity` 与 `DeepSeek` 依赖先前缓存：若从未在浏览器里打开过 `antigravity.google.com` 或 `platform.deepseek.com`，脚本会跳过这两个来源，并在菜单「查看同步状态与常驻站点指引」里提示先访问一次。Gemini 与 WorkBuddy 只要浏览器里有登录 Cookie 即可直接刷新。

## 菜单

脚本管理器图标下的菜单项：

| 菜单项 | 作用 |
| --- | --- |
| 立即同步到期/全部额度 | 立刻拉一次计划，并忽略 `due` 强制同步计划里全部已启用任务 |
| 查看同步状态与常驻站点指引 | 展示配对状态、端口、上次计划检查时间、各来源最近一次同步结果与常驻站点操作提示 |
| 设置本地端口 | 修改本机桥接端口（需与 Pawland 设置页一致） |
| 清除本地配对与缓存 | 删除配对令牌、`SAPISID`、DeepSeek 登录令牌缓存与全部同步状态 |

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
- **同步结果一直是「网页登录已失效」**：在浏览器里重新登录该站点后，从菜单「立即同步到期/全部额度」重试。
