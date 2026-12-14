<div align="center">

<img src="assets/logo/pawland-logo-512.png" width="112" alt="岛仔" />

# Pawland · 爪爪岛

**一只会藏进屏幕边缘、变成灵动岛的小猫。**

**Pawland** 是一款基于 **C# + WPF + .NET 10** 构建的开源 Windows 11 桌面灵动岛与桌面伴侣工具，采用原生 Fluent 2 设计（Mica / Acrylic），聚合展示天气与模型用量；空闲时停止渲染，CPU 占用接近 0%。

[官网](https://pawland.yysubs.com) · [反馈问题](https://github.com/Sunhelter/Pawland/issues)

</div>

## 当前已实现能力

- **原生 Fluent 2 灵动岛**：支持物理刘海附着态（自绘抗锯齿反向圆角）与悬浮岛形态（原生 Acrylic）按位置自动切换、顶 / 底边居中吸附与工作区自由移动、可调贴边吸附阈值（拖拽进阈值显示贴边虚影）；`WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW` 置顶不抢焦点，悬停展开卡片，切窗自动收起、全屏应用覆盖自动避让。
- **模型用量监控**：支持 **Gemini / Antigravity / Stitch / WorkBuddy / DeepSeek / OpenCode Go** 6 个来源。OpenCode Go 通过个人 API Key（经 Windows 本地加密保存）直连；其余 5 个网页源由[篡改猴桥接脚本](./script/README.md)在浏览器内原位采集并经本机 `127.0.0.1` 回环推送（Cookie 不离开浏览器），支持统一「Google 账号」聚合卡片与本机 `/settings` 可视化脚本控制台。
- **天气服务与双路径定位**：支持 **Open-Meteo**（免 Key）与 **和风天气**（专属 Host + 本地加密 API Key + 官方错误码熔断），设置页内置两款数据源的获取引导与控制台直达入口；Core 层已内置 2,849 条中国大陆区县级 `WGS-84` 坐标与拼音对照表，其他地区接入免 Key 公共服务与独立自动定位服务。
- **设置窗口与工程基建**：Windows 11 原生 Mica 设置窗口，分组为「通用设置 / 灵动岛 / 天气服务 / 模型用量」；配置与日志默认保存在 `%APPDATA%\Pawland\`，可在「通用设置」中更改存储目录（迁移既有配置后重启生效）；诊断日志按天记录，支持容量上限与留存期限自动清理；凭据经 Windows 本地加密保存，不写入配置文件。
- **系统集成**：外观主题支持「跟随系统 / 浅色 / 深色」三档切换并覆盖设置窗口与灵动岛；支持开机自启动（商店版由系统启动任务托管，便携版写入当前用户启动项）、单实例防多开（重复启动唤起已有实例并退出新进程）与开发版隔离（独立配置目录、单实例锁与回环桥接端口）。
- **桌面小猫**：已移除待后续重新设计。

## 仓库结构

```
Pawland/
├── Pawland.sln
├── Directory.Build.props      # 全仓库共享编译设置
├── global.json                # .NET SDK 版本锚定
├── assets/logo/               # 项目 logo（透明底 PNG 母版 + 多尺寸 ico）
├── src/
│   ├── Pawland.Core/          # 纯逻辑层（弹簧、布局、配置、定位、天气、模型用量与桥接）
│   ├── Pawland.Native/        # Win32 / WinRT 封装（窗口材质、穿透、托盘、DPAPI）
│   └── Pawland.App/           # WPF 主程序（灵动岛、托盘、设置窗口）
├── tests/
│   ├── Pawland.Tests/         # xunit.v3 单元测试（Pawland.Core，AnyCPU）
│   └── Pawland.Native.Tests/  # xunit.v3 单元测试（Pawland.Native，x64）
├── script/                    # 篡改猴用户脚本（独立于 .NET 解决方案）
├── tools/                     # 离线数据生成脚本（如内置区划坐标表）
├── website/                   # 官网（Vue 3 + Vite + TypeScript，独立前端工程）
└── docs/                      # 架构决策文档与开发规范
```

## 技术栈与环境要求

- **运行环境**：Windows 10（1903 及以上）或 Windows 11 x64，[.NET 10 SDK](https://dotnet.microsoft.com/download)
- **框架与测试**：`.NET 10` / WPF 原生 Fluent 2 + xunit.v3（Microsoft.Testing.Platform，通过 `dotnet test` 进程内直接执行）

## 文档导航

- 架构与文档索引：[docs/README.md](./docs/README.md)
- 代码、注释与文案规范：[docs/coding-and-copy-standards.md](./docs/coding-and-copy-standards.md)
- 开发路线与里程碑：[ROADMAP.md](./ROADMAP.md)
- 架构约束与协作规范：[AGENTS.md](./AGENTS.md)

## 致谢与许可

Pawland 的设计灵感与部分交互方案参考了以下开源项目（MIT 许可），具体出处见 [THIRD_PARTY_NOTICES.md](./THIRD_PARTY_NOTICES.md)：

- [Renly1994/xiaotang-daozai](https://github.com/Renly1994/xiaotang-daozai)
- [7wdn/7paws](https://github.com/7wdn/7paws)
- [xiangyuecn/AreaCity-JsSpider-StatsGov](https://github.com/xiangyuecn/AreaCity-JsSpider-StatsGov)

本项目采用 [MIT License](./LICENSE) 开源。
