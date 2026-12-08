<div align="center">

<img src="assets/logo/pawland-logo-512.png" width="112" alt="岛仔" />

# Pawland · 爪爪岛

**一只会藏进屏幕边缘、变成灵动岛的小猫。**

**Pawland** 是一款基于 **C# + WPF + .NET 10** 构建的开源 Windows 11 桌面灵动岛与桌面伴侣工具，采用原生 Fluent 2 设计（Mica / Acrylic），聚合展示时间、天气与 AI 模型用量；空闲时停止渲染，CPU 占用接近 0%。

[官网](https://pawland.yysubs.com) · [反馈问题](https://github.com/Sunhelter/Pawland/issues)

</div>

## 当前已实现能力

- **原生 Fluent 2 灵动岛**：支持悬浮胶囊态（原生 Acrylic）与物理刘海附着态（自绘抗锯齿反向圆角）、四边停靠与工作区自由移动、可调距边留白；`WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW` 置顶不抢焦点，悬停展开卡片，切窗自动收起、全屏应用覆盖自动避让。
- **模型用量监控**：支持 **Gemini / Antigravity / Stitch / WorkBuddy / DeepSeek / OpenCode Go** 6 个来源。OpenCode Go 通过个人 API Key（Windows DPAPI 加密）直连；其余 5 个网页源由[篡改猴桥接脚本](./script/README.md)在浏览器内原位采集并经本机 `127.0.0.1` 回环推送（Cookie 不离开浏览器），支持统一「Google 账号」聚合卡片与本机 `/settings` 可视化脚本控制台。
- **天气服务与双路径定位**：支持 **Open-Meteo**（免 Key）与 **和风天气**（专属 Host + DPAPI Key + 官方错误码熔断）；Core 层已内置 2,849 条中国大陆区县级 `WGS-84` 坐标与拼音对照表，其他地区接入免 Key 公共服务与独立自动定位服务。
- **设置窗口与工程基建**：Windows 11 原生 Mica 设置窗口，配置原子写入 `%APPDATA%\Pawland\settings.json`（不存任何明文凭据），支持按天诊断日志与自动容量/期限清理。
- **桌面小猫（规划于 v1.0.0 商店上架后的 Phase 6）**：底层形态状态机、弹簧物理与视图接口已就位，正式 2D 矢量小猫与键鼠联动动作将在 v1.0.0 灵动岛上架 Microsoft Store 后作为功能更新逐步上线。

## 仓库结构

```
Pawland/
├── Pawland.sln
├── Directory.Build.props      # 全仓库共享编译设置
├── global.json                # .NET SDK 版本锚定
├── assets/logo/               # 项目 logo（透明底 PNG 母版 + 多尺寸 ico）
├── src/
│   ├── Pawland.Core/          # 纯逻辑层（弹簧、状态机、配置、定位、天气、模型用量与桥接）
│   ├── Pawland.Native/        # Win32 / WinRT 封装（窗口材质、穿透、托盘、DPAPI）
│   ├── Pawland.App/           # WPF 主程序（灵动岛、托盘、设置窗口）
│   └── Pawland.Pet/           # 小猫视图（接口抽象 + 2D 矢量实现）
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
