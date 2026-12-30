# Pawland 额度同步（浏览器同步扩展）

配合 [Pawland](https://github.com/Sunhelter/Pawland) 使用的原生浏览器同步扩展（Manifest V3，兼容 Google Chrome 与 Microsoft Edge 120 及以上版本）：无需保持任何站点标签页打开，即可在浏览器后台定时同步已登录站点的模型用量至 Pawland 灵动岛，并通过接管本机配置页 `http://127.0.0.1:<port>/settings` 管理多个浏览器账号。

Cookie 与会话令牌仅保留在浏览器中，扩展仅向本机 Pawland 发送各站点额度接口的原始响应。

版本号与桌面端 [Directory.Build.props](../Directory.Build.props) 保持同步，以 `extension/manifest.json` 为扩展运行期唯一来源（修改桌面端版本后执行 `.\tools\sync-version.ps1` 自动同步）。

## 支持来源

| 来源 | 站点 | 说明 |
| --- | --- | --- |
| Gemini | `gemini.google.com` | 后台直接携带浏览器登录态请求用量接口，支持多 Google 账号 |
| Antigravity | `antigravity.google.com` | 后台读取最新 Google 登录 Cookie 生成请求签名并请求额度接口，支持多 Google 账号 |
| Stitch | `stitch.google.com` | 按账号自动提取设置页令牌并请求额度接口，支持多 Google 账号 |
| Google Flow | `flow.google.com` | 按账号自动提取页面令牌并请求点数与套餐等级接口，支持多 Google 账号 |
| Gemini API | `aistudio.google.com` | 后台动态提取前端密钥并结合请求签名查询结算账号赠金与本月费用，支持多 Google 账号 |
| WorkBuddy | `www.workbuddy.cn` / `*.codebuddy.cn` | 后台携带浏览器登录态请求积分汇总与资源包明细接口 |
| DeepSeek | `platform.deepseek.com` | 访问控制台页面后自动缓存登录令牌，随后可在后台定时同步余额与当日用量 |

OpenCode Go 使用个人 API Key 由 Pawland 直连，不依赖本扩展。

## 安装步骤

### 方式一：Microsoft Edge 加载项商店一键安装（推荐）

<p>
  <a href="https://microsoftedge.microsoft.com/addons/detail/gopmjdmmiplgcohbdigcjapaigeghbhj"><picture><source media="(prefers-color-scheme: dark)" srcset="../assets/badges/edge-addons-light.svg" /><img src="../assets/badges/edge-addons-dark.svg" alt="从 Microsoft Edge 加载项安装 Pawland 额度同步" height="44" /></picture></a>
</p>

前往 [Microsoft Edge 加载项](https://microsoftedge.microsoft.com/addons/detail/gopmjdmmiplgcohbdigcjapaigeghbhj) 点击「获取」一键安装，支持自动更新。安装后建议在扩展列表中将「Pawland 额度同步」设为在工具栏中显示，以便随时查看状态与打开配置页。

### 方式二：下载压缩包手动加载（Chrome 或开发者模式）

从 [GitHub Releases](https://github.com/Sunhelter/Pawland/releases) 下载 `Pawland-Extension-<version>.zip` 并解压至固定目录，然后在浏览器扩展页加载该目录。

#### Google Chrome

1. 打开 Chrome 地址栏，访问 `chrome://extensions/`。
2. 打开页面右上角的「开发者模式」开关。
3. 点击左上角「加载未打包的扩展程序」，选择解压后的目录或仓库中的 `extension` 目录。
4. 建议点击地址栏右侧的扩展拼图图标，将「Pawland 额度同步」固定到工具栏以便随时查看状态与快速跳转配置页。

#### Microsoft Edge

1. 打开 Edge 地址栏，访问 `edge://extensions/`。
2. 打开左侧边栏的「开发人员模式」开关。
3. 点击页面中的「加载解压缩的扩展」，选择解压后的目录或仓库中的 `extension` 目录。
4. 建议在扩展列表中将「Pawland 额度同步」设为在工具栏中显示。

## 一键配对

1. 启动 Pawland，进入设置页「模型用量」。
2. 点击「一键配对」，浏览器将自动打开本机配对页 `http://127.0.0.1:19820/pair?code=…`。
3. 保持页面打开数秒，扩展会自动读取配对码并与本机 Pawland 完成配对，页面提示「配对成功」后即可关闭该标签页。
4. 如修改过 Pawland 的「本地桥接端口」，请先在「浏览器账号配置页」的「基础设置」中保存一致的端口，再重新执行「一键配对」。

## 浏览器账号配置页（`http://127.0.0.1:<port>/settings`）

安装扩展后访问本机 `http://127.0.0.1:<port>/settings`（可通过弹窗的「管理账号与设置」或 Pawland 设置页中的「在网页中管理」打开），扩展将在页面加载初期优先接管 `#pawland-settings-root` 并渲染完整配置控制台：

1. **添加账号**：支持添加 `Google 账号`、`WorkBuddy` 与 `DeepSeek`（最多 20 个账号）。选择 `Google 账号` 时，可点击「扫描当前浏览器已登录账号」按需获取候选列表点选绑定，也支持手动输入邮箱与登录顺序（`1–20`），并显式勾选 `Gemini`、`Antigravity`、`Stitch`、`Google Flow`、`Gemini API`；勾选 `Gemini API` 时可按需扫描并选择结算账号（未选时默认使用首个结算账号）。
2. **已配置账号管理**：按账号查看各子服务的额度摘要、最近同步时间与错误提示；支持行内编辑备注/绑定与子服务、按账号或 Google 子服务启停、单条「立即同步」、失败后快捷「重新登录」以及带二次确认的删除操作。
3. **多 Google 账号实时路由**：扩展仅在主动点击扫描或采集 Google 服务时查询浏览器登录状态，优先按账号绑定的邮箱实时匹配当前登录顺序，未命中时回退至已保存的登录序号，避免切换默认主账号时串号；扫描结果仅作点选辅助，不自动加入账号清单。
4. **基础设置与同步日志**：调整扩展轮询间隔（`30–600 秒`，默认 `30 秒`）与本地桥接端口（`1024–65535`，默认 `19820`）、清理失效站点缓存，以及查看并清空最近 20 条脱敏同步日志。

## 工具栏弹窗（Popup）

点击浏览器工具栏的「Pawland 额度同步」图标可打开轻量状态弹窗：

- 查看当前配对状态、桥接连接状态与 Pawland 更新间隔；
- 点击主按钮「管理账号与设置」直接打开本机配置页；
- 查看已配置账号的简要同步状态列表（名称、状态点与摘要/错因）；若尚未配置任何账号，提供「前往添加账号」引导按钮；
- 底部提供「全部立即同步」与「刷新状态」快捷操作。

## 权限与隐私声明

- **最小权限原则**：仅申请 `alarms`（后台定时调度）、`storage`（扩展私有配置与脱敏日志）、`cookies`（后台读取 Google 登录态以生成请求签名）与 `declarativeNetRequestWithHostAccess`（仅通过 `tabIds: [-1]` 会话规则修正本扩展后台向 `aicode.clients6.google.com`、`alkalimakersuite-pa.clients6.google.com`、`cloudconsole-pa.clients6.google.com` 与 `accounts.google.com/ListAccounts` 发起请求时的 `Origin` / `Referer` 请求头）。
- **严格限定域名**：仅允许访问受支持站点、`accounts.google.com` 与本机回环地址 `127.0.0.1`，不会访问或修改其他任何网页。
- **极轻页面脚本**：仅在本机配对页 `http://127.0.0.1:*/pair*` 自动完成配对、在本机配置页 `http://127.0.0.1:*/settings*` 渲染账号配置界面，并在 `https://platform.deepseek.com/*` 静默读取登录令牌至扩展私有存储；不读取聊天正文，不注入广告或篡改无关页面。
- **凭据不离浏览器**：Cookie、登录令牌、按账号隔离的设置页令牌与结算账号标识仅保存在浏览器扩展私有存储中，绝不写入发往 `127.0.0.1` 的业务快照正文，也不写入同步日志或控制台输出；Google 头像地址仅限 Google 官方域名（`googleusercontent.com` / `ggpht.com`）用于本地界面展示，不写入日志。
- **安全解除配对**：如需解除与 Pawland 的连接，请在 Pawland 设置页「模型用量」点击「取消配对」；扩展收到鉴权失效响应后会自动清除本地配对令牌。
