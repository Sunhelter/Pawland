<div align="center">

<img src="assets/logo/pawland-logo-512.png" width="112" alt="岛仔" />

# Pawland · 爪爪岛

**一只会藏进屏幕边缘、变成灵动岛的小猫。**

**Pawland** 是一款基于 **C# + WPF + .NET 10** 构建的开源 Windows 桌面小工具。桌面上是一只跟着键鼠动作活动的小猫；把它拖到屏幕边缘，它变成一座灵动岛，显示天气与 AI 额度。空闲时停止渲染，CPU 占用接近 0%。


[官网](https://pawland.yysubs.com) · [反馈问题](https://github.com/Sunhelter/Pawland/issues)

</div>

## 核心特性（规划）

### 小猫本体

- **桌面常驻与拖拽**：启动后出现在桌面右下角，按住身体可自由拖动位置；松开鼠标后点击穿透，需要操作时按住 `Alt` 临时接管拖拽与右键菜单。
- **摸猫**：按住猫头摸猫，播放呼噜声。
- **键鼠联动**：后台捕获键鼠动作，小猫对应做出抬爪敲键盘、跟随光标、转滚轮等动作，闲置一段时间后打盹。
- **2D 矢量绘制**：用 XAML 矢量图形绘制小猫，关节动画由变换驱动，空闲时停帧；视图实现与状态机经接口隔离。
- **毛色与键盘布局**：按 7paws 的造型比例绘制，支持多毛色与 65% / 98 / 104 键盘布局切换。

### 藏进边缘的岛态

- **吸附与还原**：拖到屏幕顶边后变为灵动岛，向下拖离恢复为猫，形变由弹簧驱动。
- **贴边不抢焦点**：岛体置顶，不进任务栏、不抢前台焦点，轮廓之外的点击穿透给下层窗口。
- **悬停展开**：鼠标移入展开、移出收起；前台切换或全屏应用覆盖时自动避让。
- **AI 额度胶囊**：汇总展示 AI 编码工具与平台账号的当期额度与消耗进度，收起态显示剩余比例，展开态列出分项明细。
- **天气胶囊**：定时拉取当前城市天气，收起态显示图标与温度，展开态显示高低温、降水与风力，断网时显示带时间戳的缓存。

## 仓库结构

```
Pawland/
├── Pawland.sln
├── Directory.Build.props      # 全仓库共享编译设置
├── global.json                # .NET SDK 版本锚定
├── assets/logo/               # 项目 logo（透明底 PNG 母版 + 多尺寸 ico）
├── src/
│   ├── Pawland.Core/          # 纯逻辑层（弹簧物理、状态机、配置模型）
│   ├── Pawland.Native/        # Win32 / WinRT 封装
│   ├── Pawland.App/           # WPF 主程序（灵动岛、托盘、设置）
│   └── Pawland.Pet/           # 小猫视图（接口抽象 + 2D 矢量实现）
├── tests/
│   ├── Pawland.Tests/         # xUnit 单元测试（仅依赖 Core）
│   └── Pawland.Native.Tests/  # xUnit 单元测试（平台封装的纯逻辑部分）
└── docs/                      # 设计文档与架构决策记录（ADR）
```

Phase 2 已完成（v0.2.0）：`Pawland.App` 启用 `.NET 10` WPF 原生 Fluent 2 主题（跟随系统深浅色与强调色），设置窗口是原生 Mica 的左侧导航 + 右侧卡片布局，分**通用设置 / 陪伴外观 / 灵动岛 / 天气服务 / 模型用量**五组，改动即时落盘并驱动灵动岛与后台调度生效。灵动岛收起态支持悬浮胶囊与物理刘海附着两种形态、四边停靠与自由移动、可调距边留白，窗口由固定尺寸的原生 Acrylic 承载（`WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW`、置顶、不抢焦点），悬停弹出展开卡片，前台切换自动收起、全屏应用覆盖时自动避让。岛态承载天气与 AI 额度两个信息胶囊：天气支持 Open-Meteo（免 Key）与和风天气（专属 Host + DPAPI Key）。额度来源为 Gemini Web / OpenCode Go / Antigravity Web / WorkBuddy / DeepSeek Web / Google Stitch：Gemini、Antigravity 与 Stitch 共享同一套 Google 登录态，设置页把三者合并为一个「Google 账号」入口与一张聚合卡片（弹窗里勾选该账号已开通的子服务，卡片内按子服务分块展示额度与同步状态，可整体或单独暂停）；网页类来源由**篡改猴用户脚本**在浏览器内原位读取已登录站点后经本机 `127.0.0.1` 回环桥接推送（Cookie 与令牌不离开浏览器，不再连接远程调试端口），设置页提供安装脚本、一键配对、桥接端口与同步状态；「脚本设置」按钮与篡改猴菜单都能打开本机 `http://127.0.0.1:<端口>/settings` 的可视化控制台（脚本轮询间隔、端口、配对与缓存、按账号主动同步、最近同步日志），「更新间隔」统一放在模型用量页，账号卡片的「立即刷新」会按脚本上报的轮询间隔显示触发倒计时；OpenCode Go 仍用个人 API Key 直连接口。后台刷新只对 OpenCode Go 发请求，网页源完全由脚本的同步计划驱动，单源失败仅降级自身。个人 API Key 与配对令牌一律经 DPAPI 加密存放，不进入 `settings.json`、缓存或日志。日志按天写入 `%APPDATA%\Pawland\logs\yyyyMMdd.log`，超出容量上限或保留期限的历史文件自动清理，设置页也提供立即清理。桌面小猫仍是占位视图（自由拖拽 ↔ 顶边吸附成岛 ↔ 向下拖离还原可用，弹簧驱动吸附位移，`Esc` 取消，轮廓外点击穿透），正式 2D 矢量小猫将在 v1.0.0 灵动岛上架 Microsoft Store 后于 Phase 6 逐步接入。

文档：托盘实现见 [ADR-0004](./docs/adr/0004-tray-icon.md)，配置持久化见 [ADR-0005](./docs/adr/0005-settings-persistence.md)，形态模型见 [ADR-0002](./docs/adr/0002-pet-forms.md)，视觉规范见 [ADR-0006](./docs/adr/0006-fluent2-ui-design.md)，[代码、注释与文案规范](./docs/coding-and-copy-standards.md)，整体进度见 [ROADMAP.md](./ROADMAP.md)。

配置文件由 `Pawland.Core` 的 `JsonSettingsStore` 读写：文件缺失或损坏时回退默认值、不阻塞启动，写入走临时文件 + 原子替换，旧版本留作 `settings.json.bak`、损坏文件隔离为 `settings.json.corrupt`；模型里不放任何令牌与凭据字段。

## 技术栈

- **框架**：.NET 10 / WPF（`net10.0-windows10.0.19041.0`）
- **架构**：`Pawland.Core`（纯逻辑）+ `Pawland.Native`（Win32/WinRT）+ `Pawland.App`（WPF 岛体）+ `Pawland.Pet`（小猫视图，本期 2D 矢量）
- **系统能力**：WinRT API、Win32 `SetWindowsHookEx` / `WM_NCHITTEST` / `SetWinEventHook`、`System.Text.Json` 配置持久化与 DPAPI 凭据加密
- **测试**：xunit.v3（Microsoft.Testing.Platform，测试工程即控制台程序，进程内执行，不启动 vstest / testhost），用 `dotnet test` 驱动

## 开发环境要求

- Windows 10（1903 及以上）或 Windows 11 x64
- [.NET 10 SDK](https://dotnet.microsoft.com/download)

## 文档导航

- 文档索引与 ADR：[docs/README.md](./docs/README.md)
- 代码、注释与文案规范：[docs/coding-and-copy-standards.md](./docs/coding-and-copy-standards.md)
- 开发路线与里程碑：[ROADMAP.md](./ROADMAP.md)
- 架构约束与 AI 协作规范：[AGENTS.md](./AGENTS.md)

## 致谢与许可

Pawland 的设计灵感与部分交互方案参考了以下优秀开源项目（均采用 MIT 许可）：

- [Renly1994/xiaotang-daozai](https://github.com/Renly1994/xiaotang-daozai) — 灵动岛交互、弹簧形变与非激活窗口设计参考
- [7wdn/7paws](https://github.com/7wdn/7paws) — 小猫的造型比例、配色与关节动作参考，仓库不包含其源代码

本项目采用 [MIT License](./LICENSE) 开源。
