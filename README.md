<div align="center">

<img src="assets/logo/pawland-logo-512.png" width="108" alt="Pawland · 爪爪岛" />

# Pawland · 爪爪岛

**屏幕边缘的 Windows 原生灵动岛，抬眼查看实时天气与多平台模型用量。**

<p>
  <a href="https://apps.microsoft.com/detail/9p969mgmr6p0?hl=zh-CN&gl=HK"><picture><source media="(prefers-color-scheme: dark)" srcset="https://get.microsoft.com/images/zh-cn%20light.svg" /><img src="https://get.microsoft.com/images/zh-cn%20dark.svg" alt="从 Microsoft 获取 Pawland" height="44" /></picture></a>&nbsp;
  <a href="https://microsoftedge.microsoft.com/addons/detail/gopmjdmmiplgcohbdigcjapaigeghbhj"><picture><source media="(prefers-color-scheme: dark)" srcset="assets/badges/edge-addons-light.svg" /><img src="assets/badges/edge-addons-dark.svg" alt="从 Microsoft Edge 加载项安装 Pawland 额度同步" height="44" /></picture></a>&nbsp;
  <a href="https://github.com/Sunhelter/Pawland/releases"><picture><source media="(prefers-color-scheme: dark)" srcset="assets/badges/releases-light.svg" /><img src="assets/badges/releases-dark.svg" alt="GitHub Releases 便携版下载" height="44" /></picture></a>&nbsp;
  <a href="https://pawland.yysubs.com"><picture><source media="(prefers-color-scheme: dark)" srcset="assets/badges/website-light.svg" /><img src="assets/badges/website-dark.svg" alt="访问 Pawland 官方网站" height="44" /></picture></a>&nbsp;
  <a href="https://github.com/Sunhelter/Pawland/issues"><picture><source media="(prefers-color-scheme: dark)" srcset="assets/badges/issues-light.svg" /><img src="assets/badges/issues-dark.svg" alt="前往 GitHub Issues 反馈问题" height="44" /></picture></a>
</p>

<img src="assets/showcase/01-hero.jpg" alt="Pawland · 爪爪岛 — 屏幕边缘的原生灵动岛" width="100%" />

</div>

## 为什么选择 Pawland

Pawland 是一款为 Windows 10 / 11 打造的轻量桌面灵动岛工具。它安静地停靠在屏幕边缘，不打断你的专注，只在需要时轻巧展开，把常用的天气与模型用量收拢在一次抬眼之间。

- **融入系统体验**：采用 Windows 11 原生 Fluent 2 外观，支持「跟随系统 / 浅色 / 深色」三档主题，质感自然不突兀。
- **轻巧不打扰**：置顶不抢焦点，默认鼠标穿透不遮挡后方窗口，遇到全屏应用自动避让；静止时几乎零 CPU 占用。
- **开箱即用，可便携**：支持开机自启动与自定义数据保存目录，可随目录携带配置，贴合不同使用习惯。

## 核心功能一览

### 贴边成刘海，悬停即展开

支持顶部居中、底部居中与工作区自由移动：靠近屏幕边缘时自动吸附为贴边刘海，拖离边缘则切换为圆角悬浮岛。穿透模式下鼠标悬停片刻或按住 `Alt` 即可唤醒展开卡片，离开后自动收起。

<img src="assets/showcase/04-island-interaction.jpg" alt="贴边成刘海，悬停即展开" width="100%" />

### 多账号模型用量，一眼掌握

聚合监控 **Gemini、Antigravity、Stitch、Google Flow、Gemini API、WorkBuddy、DeepSeek、OpenCode Go** 等多平台来源，统一呈现额度占比、周期进度、积分与充值余额。收起态支持单源轮播或全部铺开，以双环（周期来源含时间刻度，积分 / 余额桶来源区分即将过期与剩余额度）与余额样式呈现；展开卡片复用精简模型用量列表，支持灵动岛显隐切换与拖动排序。

<img src="assets/showcase/02-ai-quota.jpg" alt="多账号模型用量，一眼掌握" width="100%" />

### 抬眼见天气，区县离线秒查

内置 2,849 条中国大陆区县坐标，支持中文、拼音与简拼快速搜索，也可开启自动定位。提供免 API Key 的 **Open-Meteo** 与 **和风天气** 双数据源，展开卡片即可查看当日温差、降水概率、风向风力与相对湿度；关闭天气模块时保持网络静默。

<img src="assets/showcase/03-weather.jpg" alt="抬眼见天气，区县离线秒查" width="100%" />

### 凭据留在本机，零遥测更安心

- **本地回环同步**：网页端模型用量由配套的「[Pawland 额度同步](./extension/README.md)」浏览器同步扩展（推荐从 [Microsoft Edge 加载项](https://microsoftedge.microsoft.com/addons/detail/gopmjdmmiplgcohbdigcjapaigeghbhj) 一键安装，0 标签页后台常驻）或「[Pawland 额度同步桥接](./script/README.md)」篡改猴脚本（备选）在浏览器内完成采集，仅向本机 `127.0.0.1` 推送只读用量数据，登录 Cookie 始终不离开浏览器。
- **Windows 本地加密**：OpenCode Go 与和风天气的 API Key 均经 Windows 本地加密保存，不写入明文配置文件。
- **开源透明**：无云端账号体系，无后台遥测上报。

<img src="assets/showcase/05-privacy-local.jpg" alt="凭据留在本机，零遥测更安心" width="100%" />

## 获取与使用

<p>
  <a href="https://apps.microsoft.com/detail/9p969mgmr6p0?hl=zh-CN&gl=HK"><picture><source media="(prefers-color-scheme: dark)" srcset="https://get.microsoft.com/images/zh-cn%20light.svg" /><img src="https://get.microsoft.com/images/zh-cn%20dark.svg" alt="从 Microsoft 获取 Pawland" height="44" /></picture></a>&nbsp;
  <a href="https://microsoftedge.microsoft.com/addons/detail/gopmjdmmiplgcohbdigcjapaigeghbhj"><picture><source media="(prefers-color-scheme: dark)" srcset="assets/badges/edge-addons-light.svg" /><img src="assets/badges/edge-addons-dark.svg" alt="从 Microsoft Edge 加载项安装 Pawland 额度同步" height="44" /></picture></a>
</p>

- **系统要求**：Windows 10（1903 及以上）或 Windows 11（64 位）
- **安装应用**：推荐通过 [Microsoft Store](https://apps.microsoft.com/detail/9p969mgmr6p0?hl=zh-CN&gl=HK) 一键安装，或前往 [官方网站](https://pawland.yysubs.com) / [GitHub Releases](https://github.com/Sunhelter/Pawland/releases) 下载免安装便携版
- **同步网页端模型用量**（可选）：推荐从 [Microsoft Edge 加载项](https://microsoftedge.microsoft.com/addons/detail/gopmjdmmiplgcohbdigcjapaigeghbhj) 一键安装「Pawland 额度同步」扩展（支持自动更新、0 标签页后台常驻与多 Google 账号管理），Chrome 或手动加载方式见 [扩展安装说明](./extension/README.md)，亦可选用「篡改猴」扩展与 [Pawland 额度同步桥接](./script/README.md)，随后在 Pawland 设置的「模型用量」页点击「一键配对」即可自动同步

> **关于桌面小猫**：桌面小猫功能即将推出，进展见 [开发路线图](./ROADMAP.md)。

## 文档与参与开发

Pawland 使用 C#、WPF 与 .NET 10 构建。如果你想了解项目架构、本地编译或参与贡献，可查阅以下文档：

- 架构与规范索引：[docs/README.md](./docs/README.md)
- 工程约定与构建命令：[AGENTS.md](./AGENTS.md)
- 代码与文案规范：[docs/coding-and-copy-standards.md](./docs/coding-and-copy-standards.md)
- 发展规划与里程碑：[ROADMAP.md](./ROADMAP.md)

## 致谢与许可

Pawland 的设计灵感与部分交互方案参考了以下开源项目（MIT 许可），具体出处见 [THIRD_PARTY_NOTICES.md](./THIRD_PARTY_NOTICES.md)：

- [Renly1994/xiaotang-daozai](https://github.com/Renly1994/xiaotang-daozai)
- [7wdn/7paws](https://github.com/7wdn/7paws)
- [xiangyuecn/AreaCity-JsSpider-StatsGov](https://github.com/xiangyuecn/AreaCity-JsSpider-StatsGov)

本项目采用 [MIT License](./LICENSE) 开源。
