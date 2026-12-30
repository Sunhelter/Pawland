# 浏览器同步扩展商店提审材料（Chrome Web Store / Microsoft Edge Add-ons）

本文档汇总「Pawland 额度同步」浏览器同步扩展（Manifest V3）上架 **Chrome Web Store** 与 **Microsoft Edge Add-ons** 所需的安装包、图片素材、基础信息、权限理由、隐私问卷与审核测试说明。

> 提审前请确保本分支已合入 `main` 并完成官网 Cloudflare Workers 部署，使线上隐私政策页 `https://pawland.yysubs.com/privacy` 已包含浏览器同步扩展与全部受支持网页源说明。

---

## 1. 提审产物与素材清单

| 类别 | 文件路径 | 规格要求 | 适用商店 |
| --- | --- | --- | --- |
| 扩展安装包 | `packaging/extension/out/Pawland-Extension-<version>.zip`（本地运行 `.\packaging\extension\build-extension.ps1` 或从 `main` CI 产物 `pawland-extension-v<version>` 下载） | ZIP 根目录直接包含 `manifest.json`，全部条目使用 `/` 分隔符，不含 `README.md` | Chrome / Edge |
| 商店图标（Chrome） | `packaging/extension/store-assets/store-icon-128x128.png` | `128×128` 透明底 PNG（主体 `96×96`，四周留 `16 px` 透明边距） | Chrome Web Store |
| 商店图标（Edge） | `packaging/extension/store-assets/store-logo-300x300.png` | `300×300` 透明底 PNG | Microsoft Edge Add-ons |
| 小号宣传图 | `packaging/extension/store-assets/promo-small-440x280.png` | `440×280` PNG（无透明底） | Chrome / Edge |
| 实机截图（待采集） | 建议 `1280×800` PNG（至少 1 张，推荐 2–3 张） | 1. 扩展工具栏弹窗（Popup）状态栏与账号列表；2. 本机 `/settings` 浏览器账号配置页（**注意先对邮箱、真实余额和备注做脱敏或使用测试数据**）；3. Pawland 灵动岛与扩展联动展示图 | Chrome / Edge |

生成上述图标与宣传图：

```powershell
.\packaging\extension\generate-store-assets.ps1
```

---

## 2. 商店基础信息

### 2.1 中文信息（简体中文）

- **扩展名称**：`Pawland 额度同步`
- **简短描述（不超过 132 字符）**：
  > 在浏览器后台定时同步已登录站点的模型用量至本机 Pawland 灵动岛，支持多 Google 账号，凭据仅保留在浏览器中。
- **详细描述**：
  ```text
  「Pawland 额度同步」是开源 Windows 桌面灵动岛工具 Pawland（爪爪岛）的官方配套浏览器同步扩展。

  安装并配对后，无需保持任何站点标签页打开，即可在浏览器后台定时将已登录 AI 站点的只读模型用量数据推送至本机 Pawland 灵动岛（127.0.0.1），并支持在同一浏览器中管理多个账号。

  【支持网页来源】
  - Gemini（gemini.google.com）
  - Antigravity（antigravity.google.com）
  - Stitch（stitch.google.com）
  - Google Flow（flow.google.com）
  - Gemini API（aistudio.google.com）
  - WorkBuddy（www.workbuddy.cn / *.codebuddy.cn）
  - DeepSeek（platform.deepseek.com）

  【主要特性】
  - 0 标签页后台常驻同步：基于 Manifest V3 Service Worker 与 alarms 定时调度，默认每 30 秒轮询一次本机 Pawland 刷新计划（可调 30–600 秒）。
  - 同浏览器多 Google 账号路由：按需扫描当前已登录 Google 账号候选，采集时实时核对邮箱与登录顺序映射，避免切换默认主账号时串号。
  - 本机可视化配置页：自动接管 http://127.0.0.1:<端口>/settings 提供账号增删改、启停、立即同步、缓存清理与最近 30 条脱敏日志。
  - 轻量状态弹窗：点击工具栏图标可随时查看配对状态、桥接连接状态、各账号同步摘要与快捷操作入口。

  【隐私与安全边界】
  - 所有 Cookie、会话令牌、页面令牌与结算账号标识仅保存在浏览器及扩展私有存储中，绝不离开浏览器。
  - 扩展仅向本机回环地址 127.0.0.1 发送各站点额度接口的原始只读响应，不上传任何数据至外部第三方服务器。
  - 不读取聊天内容，不追踪浏览历史，不注入广告，不包含远程加载代码。
  - 全部源码基于 MIT 协议开源，可前往 GitHub 仓库公开审计。

  注意：本扩展需配合 Windows 桌面端 Pawland（Microsoft Store 或 GitHub Releases 便携版）使用。
  ```
- **类别**：生产力工具（`Productivity`）
- **语言**：简体中文（`zh_CN`）
- **官方网站（Homepage URL）**：`https://pawland.yysubs.com`
- **支持页面（Support URL）**：`https://pawland.yysubs.com/support`
- **隐私政策（Privacy Policy URL）**：`https://pawland.yysubs.com/privacy`
- **开源仓库（参考）**：`https://github.com/Sunhelter/Pawland`

### 2.2 英文信息（English，可选用于国际市场）

- **Name**：`Pawland Quota Sync`
- **Short description**：
  > Sync logged-in AI model usage quotas to the local Pawland desktop island in the background. Multi-Google supported; credentials stay local.
- **Category**：`Productivity`
- **Homepage / Support / Privacy**：同上

---

## 3. Chrome Web Store 隐私声明与权限说明（中英双语）

### 3.1 Single Purpose（单一用途声明）

- **English（直接填入表单）**：
  > Synchronizes read-only AI model usage quota data from supported web services (using the user's existing browser sessions) exclusively to the user's local Pawland desktop application at `http://127.0.0.1`.
- **中文对照**：
  > 仅在用户现有浏览器登录态下读取受支持 AI 站点的只读模型用量数据，并将其推送至本机 `http://127.0.0.1` 的 Pawland 桌面端应用。

### 3.2 `permissions` 逐项理由

| 权限 | English Justification（直接填入表单） | 中文说明 |
| --- | --- | --- |
| `alarms` | Schedules periodic background quota sync polling against the local Pawland app (`http://127.0.0.1`) at a user-configured interval (30–600 seconds) without keeping any tabs open. | 在无需打开标签页的情况下，按用户设置的间隔（30–600 秒）后台定时向本机 Pawland 请求刷新计划并执行同步。 |
| `storage` | Stores user-configured accounts, local bridge port/poll interval, pairing token for `127.0.0.1`, temporary site tokens (e.g. DeepSeek token, per-account Stitch/Flow tokens), and the latest 30 redacted sync logs locally inside the extension. | 仅在扩展私有存储中保存用户配置、本机配对令牌、站点短期令牌及最近 30 条脱敏日志。 |
| `cookies` | Reads the user's existing Google session cookie (`SAPISID` / equivalent auth cookie) purely in memory within the service worker to compute request authorization signatures required by Google's quota endpoints (`aicode.clients6.google.com`, `alkalimakersuite-pa.clients6.google.com`, `cloudconsole-pa.clients6.google.com`). Cookies are never sent to `127.0.0.1` or any third-party server. | 仅在后台内存中读取 Google 登录 Cookie 以计算官方用量接口所需的请求签名，Cookie 绝不离开浏览器或发往 `127.0.0.1`。 |
| `declarativeNetRequestWithHostAccess` | Registers session-scoped rules limited strictly to `tabIds: [-1]` (extension background requests only, never affecting user tabs) to set expected `Origin` / `Referer` headers when calling `aicode.clients6.google.com`, `alkalimakersuite-pa.clients6.google.com`, `cloudconsole-pa.clients6.google.com`, and `accounts.google.com/ListAccounts`. | 仅通过限定 `tabIds: [-1]` 的会话级规则修正扩展后台自身请求的 `Origin` / `Referer` 请求头，不影响任何用户浏览标签页。 |

### 3.3 `host_permissions` 分组理由

- **English（直接填入表单）**：
  - `http://127.0.0.1/*`: Connects exclusively to the local Pawland desktop bridge server running on the user's machine (`127.0.0.1`, default port `19820`, configurable `1024–65535`) for pairing, account config page (`/settings`), sync scheduling, and pushing read-only quota responses.
  - `https://accounts.google.com/*`: On-demand read-only call to `ListAccounts` when the user clicks "Scan logged-in Google accounts" or routes multi-account Google requests to prevent cross-account mismatches.
  - `https://gemini.google.com/*`, `https://antigravity.google.com/*`, `https://aicode.clients6.google.com/*`, `https://stitch.google.com/*`, `https://flow.google.com/*`, `https://aistudio.google.com/*`, `https://alkalimakersuite-pa.clients6.google.com/*`, `https://cloudconsole-pa.clients6.google.com/*`, `https://payments.google.com/*`: Fetches read-only usage/quota/billing credit data for user-enabled Google AI services (including prepaid credit balance on `payments.google.com` for Gemini API billing).
  - `https://www.workbuddy.cn/*`, `https://*.codebuddy.cn/*`: Fetches read-only credit summary and resource package quota data for WorkBuddy when enabled.
  - `https://platform.deepseek.com/*`: Reads `localStorage.userToken` via a lightweight content script into private extension storage and fetches read-only account balance and daily usage when enabled.

### 3.4 Remote Code（远程代码）

- 选择：**No, I am not using remote code.**
- 理由：所有 JavaScript、HTML 与 CSS 均完整打包在扩展 ZIP 包内，不动态加载远程脚本，不使用 `eval`、`new Function` 或 `innerHTML`。

### 3.5 Data Usage（数据使用声明勾选建议）

在 Chrome Web Store「Privacy practices → Data usage」中，本扩展不会向开发者或任何远程第三方服务器收集或传输用户数据（仅发送到用户本机 `127.0.0.1` 的桌面客户端）：

- **Does your extension handle personal or sensitive user data?** → 如平台要求按「是否读取/处理（含本地内存）」披露：
  - 勾选 `Authentication information`（仅本地读取会话 Cookie / 令牌以调用对应官方只读用量接口，不离开浏览器）；
  - 勾选 `Personal identifiable information`（仅按需读取邮箱与头像 URL 用于多账号防串号路由与本地界面展示，头像限 Google 官方域名）；
  - **其余项不勾选**（健康信息、财务支付信息、通信内容、位置、网页浏览历史、用户活动、网站正文）。
- **并勾选底部 3 项合规承诺**：
  1. 不向第三方出售或转让用户数据（获批场景除外）；
  2. 不将用户数据用于与单一用途无关的目的；
  3. 不将用户数据用于信用评估或贷款。

> 注：在 Edge Add-ons 提审问卷中填法一致，并在「Privacy policy URL」填入 `https://pawland.yysubs.com/privacy`。

---

## 4. 审核员测试说明（Notes for Certification / Reviewer Instructions）

直接复制以下英文至商店后台审核备注栏：

```text
This extension is a companion tool for the open-source Windows desktop application "Pawland" (MIT license).

1. Source code repository: https://github.com/Sunhelter/Pawland (extension directory: /extension).
2. Desktop app download (required to receive synced quota data):
   - Microsoft Store: https://apps.microsoft.com/detail/9p969mgmr6p0
   - GitHub Releases (portable x64 ZIP): https://github.com/Sunhelter/Pawland/releases
3. How to test pairing and UI:
   a. Install and launch Pawland on Windows 10/11 (x64).
   b. Open Pawland Settings -> "模型用量" (Model Usage), then click "一键配对" (Pair).
   c. The browser opens http://127.0.0.1:19820/pair?code=... and the extension automatically completes pairing.
   d. Click the extension toolbar icon to view the Popup status, or click "管理账号与设置" to open http://127.0.0.1:19820/settings.
   e. Add a supported account (e.g. Google / WorkBuddy / DeepSeek) using your own logged-in test account and click sync.
4. No external developer server or login account is required. All data stays strictly between the user's browser, the official AI service endpoints enabled by the user, and localhost (127.0.0.1).
5. All host_permissions and declarativeNetRequestWithHostAccess rules (strictly tabIds: [-1]) are used only for background read-only quota requests; no chat content, browsing history, or page DOM of unrelated sites is read or modified.
```

---

## 5. 过审后商店链接回填清单

**已过审商店链接**：

- **Microsoft Edge Add-ons**：`https://microsoftedge.microsoft.com/addons/detail/gopmjdmmiplgcohbdigcjapaigeghbhj`（Store ID：`0RDCKF9SF5C2`，CRX ID：`gopmjdmmiplgcohbdigcjapaigeghbhj`，已回填至官网与文档，客户端内直链待后续版本更新）

扩展在 Chrome Web Store 与 Edge Add-ons 过审后，需将正式商店直链回填至以下位置：

1. `src/Pawland.App/SettingsUi/QuotaDetailRows.cs`（更新 `ExtensionGuideUrl` 或新增商店直链入口）
2. `src/Pawland.Core/AiQuota/Bridge/QuotaBridgePages.cs`（配对与 `/settings` 引导页补上商店安装链接）
3. `website/src/site.ts`、`website/src/components/DownloadSection.vue`、`website/src/components/SiteFooter.vue` 与 `website/src/pages/SupportPage.vue`（Edge 加载项已回填）
4. `README.md`（Edge 加载项已回填）
5. `extension/README.md`（Edge 加载项已回填）
