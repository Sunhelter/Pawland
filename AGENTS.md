# AGENTS.md — Pawland 开发与协作规范

优先级：用户当次裁定 / 最新 ADR > 本文件 > 全局规则 > OpenViking 通用规范。

本文件面向人类开发者与 AI 编程助手，定义 **Pawland（爪爪岛）** 的架构约束、代码风格、Win32/WPF 工程红线与协作流程。

## 1. 项目定位

产品介绍与特性清单见 [README.md](./README.md)。此处只保留对开发有约束意义的约定：小猫是唯一主体，桌面本体态与贴边岛态是同一个小猫状态机下的两种形态，进入岛态后停止本体渲染（ADR-0002、ADR-0003）；岛态承载日期和时间、天气、模型用量三个内容模块，顺序与开关由用户配置。

## 2. 技术栈与目标环境

- **Runtime / SDK**：`.NET 10`（Target Framework：`net10.0-windows10.0.19041.0`）
- **平台**：仅 x64。`Pawland.App` / `Pawland.Native` / `Pawland.Pet` 声明 `<Platforms>x64</Platforms>` 与 `<PlatformTarget>x64</PlatformTarget>`；`Pawland.Core` 与 `Pawland.Tests` 保持 `AnyCPU`，`Pawland.Native.Tests` 随 `Pawland.Native` 为 x64，解决方案只保留 x64 配置。
- **UI 框架**：WPF（MVVM，推荐使用 `CommunityToolkit.Mvvm`）；UI 统一遵循 Windows 11 Fluent 2 设计规范（标准窗口启用 .NET 10 WPF 原生 Fluent 主题 + Mica，灵动岛使用原生 Acrylic + Flyout，小猫本体使用透明分层窗口，不引入重型第三方 UI 库，见 ADR-0006）
- **桌宠渲染**：XAML 矢量 2D（`Path` / `Ellipse` + `TransformGroup` 关节动画），渲染按脏帧启停；视图实现只经接口暴露，不直接暴露给 `App` 与 `Native`（ADR-0003）
- **系统集成**：WinRT API（网络状态、蓝牙等）+ Win32 P/Invoke（优先 `LibraryImport` 源生成，避免老旧 `DllImport` 反射开销）；托盘常驻用 `Shell_NotifyIcon`（v4 通知），图标壳封装在 `Pawland.Native`，菜单文案与动作留在 `Pawland.App`（ADR-0004）
- **测试框架**：xunit.v3（Microsoft.Testing.Platform）。测试工程本身即可执行程序，测试在当前进程内直接跑完，不依赖 vstest 与 testhost；统一用 `dotnet test` 驱动（SDK 依据 `global.json` 的 `test.runner` 直接调用 Microsoft.Testing.Platform，无需 `Microsoft.NET.Test.Sdk`）。

## 3. 规划目录结构

```
Pawland/
├── AGENTS.md
├── README.md
├── ROADMAP.md
├── Pawland.sln
├── assets/logo/               # 项目 logo（透明底 PNG 母版 + 多尺寸 ico）
├── src/
│   ├── Pawland.Core/          # 纯逻辑层（弹簧物理、状态机、配置模型、接口定义，不依赖 WPF）
│   ├── Pawland.Native/        # Win32 / WinRT 封装（窗口样式、命中穿透、全局键鼠钩子、托盘图标、DPAPI 凭据保护）
│   ├── Pawland.App/           # WPF 主程序（灵动岛窗口、托盘图标、设置窗口、页面视图与 ViewModel）
│   └── Pawland.Pet/           # 小猫视图（接口抽象 + 2D 矢量实现）
├── tests/
│   ├── Pawland.Tests/         # xunit.v3 单元测试（Pawland.Core：弹簧积分、配置序列化、状态切换），AnyCPU
│   └── Pawland.Native.Tests/  # xunit.v3 单元测试（Pawland.Native：托盘回调编码、菜单命令分配），x64
├── extension/                 # 浏览器同步扩展（Manifest V3，0 标签页后台常驻，见 ADR-0008）
├── script/                    # 篡改猴用户脚本（AI 额度本地桥接备选，面向 GreasyFork 发布，见 ADR-0008）
├── tools/                     # 离线数据生成脚本（如内置区划对照表，仅供维护者本机运行）
├── website/                   # 官网（Vue 3 + Vite + TypeScript，独立前端工程）
└── docs/                      # 设计文档与架构决策记录（ADR）
```

`website/`、`extension/`、`script/` 与 `tools/` 均独立于 .NET 解决方案：不加入 `Pawland.sln`，不受 `Directory.Build.props` 影响，CI 的 `dotnet build` 也不会碰到它们。改动官网时用 `pnpm`（不混用 npm/yarn），提交前至少跑通 `pnpm build`；部署由 Cloudflare Workers 的 Git 集成完成，配置见 `website/wrangler.jsonc`。浏览器扩展与篡改猴脚本规范见 `docs/adr/0008-userscript-quota-bridge.md`。`tools/` 中的脚本只在需要更新内置数据时运行，产物（如 `src/Pawland.Core/Location/Data/mainland-regions.tsv.gz`）随源码提交，运行缓存写在 `tools/.cache/` 且不入库。

## 4. 工程红线与性能规范

### 4.1 窗口与渲染

- **禁止每帧修改系统窗口尺寸**：灵动岛收起态与展开态各自采用固定规整尺寸的原生 Acrylic 窗口（淡入/位移过渡，见 ADR-0006），严禁每帧调用 `SetWindowPos` 修改窗口尺寸，避免引发闪烁与 DWM 卡顿。
- **禁止覆盖 Fluent 2 隐式样式**：`.NET 10` WPF Fluent 2 控件外观来自应用级隐式样式（`{x:Type TextBox}` 等）；严禁给 `TextBox`、`PasswordBox`、`ComboBox`、`Button`、`Slider`、`CheckBox` 等标准控件指定会覆盖隐式样式的自定义 `Style`（即便在合并资源字典里写 `BasedOn="{StaticResource {x:Type TextBox}}"` 也会静默解析为 `null` 并回落到 Aero2 外观）。局部尺寸/字体/对齐直接写在控件属性上，仅允许引用 Fluent 内置命名样式（如 `AccentButtonStyle`）或样式化外层容器 `Border` / `TextBlock`。
- **不抢焦点与精准穿透**：灵动岛窗口与小猫本体窗口均必须启用 `WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW`；小猫本体等异形透明窗口在 `HwndSource` 钩子中处理 `WM_NCHITTEST`，鼠标落在可视轮廓包围盒之外时返回 `HTTRANSPARENT`。
- **静止零功耗**：动画挂载在 `CompositionTarget.Rendering` 上时，位置与速度误差收敛到阈值后**必须立即取消订阅**，保证桌面空闲时 CPU 占用接近 0%。
- **小猫渲染回收**：用户关闭小猫时，必须停止渲染循环并释放视图与几何缓存，不能仅做 `Visibility.Collapsed` 隐藏；吸附成岛只是切换形态，不算关闭。

### 4.2 全局钩子与隐私安全

- **钩子回调极简原则**：`WH_KEYBOARD_LL` 和 `WH_MOUSE_LL` 回调内部禁止执行耗时逻辑、文件 I/O 或同步跨线程调用，只做轻量数据封装并写入 `Channel<T>` 异步消费，防止拖慢系统输入响应。
- **不读取聊天正文**：任务栏未读提醒仅通过任务栏闪动（`HSHELL_FLASH`）与进程/窗口匹配实现，严禁读取聊天内容或注入目标进程。
- **剪贴板隐私保护**：启用剪贴板历史时，必须检查 Windows 剪贴板敏感格式（`ExcludeClipboardContentFromMonitorProcessing` / `CanIncludeInClipboardHistory`），自动跳过密码管理器复制的内容。
- **凭据存储**：任何敏感令牌或密码不得明文写入 `%APPDATA%\Pawland\settings.json`，必须使用 Windows 凭据管理器或 DPAPI 加密。
- **禁止隐私与实测信息入库**：严禁将开发者或用户的真实公网 IP、实测住址/区县、个人邮箱、真实账号/令牌或本机绝对路径写入代码注释、文档与测试样例；示例 IP 统一使用 RFC 5737 文档保留段（`192.0.2.0/24`、`198.51.100.0/24`、`203.0.113.0/24`），示例地名使用通用占位城市。

### 4.3 开源合规

- 参考 `7paws`（MIT）或 `xiaotang-daozai`（MIT）的造型、参数与交互方案时，必须在 `THIRD_PARTY_NOTICES.md` 中注明出处；直接移植其代码片段时，同时保留原作者版权声明。

### 4.4 编码原则与数据安全

- **复用优先**：新增功能前先检索仓库内同类实现与公共模块，能复用或轻量扩展时不平行复制，避免过度抽象。
- **先审根因**：修复缺陷时先沿调用关系与数据流排查根因与职责边界，避免在同一区域反复叠加局部特判。
- **克制与反过度防御**：仅在真实调用边界与明确接口定义处做必要校验，不写脱离运行前提的冗余空判断、吞错捕获或未要求的双轨兼容代码。
- **导入与迁移严禁静默丢弃**：导入、解析与迁移遇关键字段缺失、结构非法或有效条目为 0 时必须显式报错并阻断写入，不得归零覆盖现有数据或捏造占位记录返回伪成功。

## 5. 编码与 Git 规范

- **C# 风格**：启用 `<Nullable>enable</Nullable>` 与 `<ImplicitUsings>enable</ImplicitUsings>`，统一使用 file-scoped namespace；公开 API 与非显而易见的 Win32 常量须附简要注释。
- **代码、注释与文案详细标准（编写前先读）**：编写代码、注释、文档、界面文案或执行 PR 合入前检查前，先阅读 [docs/coding-and-copy-standards.md](./docs/coding-and-copy-standards.md)（涵盖工程红线细则、并发与数据安全、禁用口语与底层术语表、统一术语表及 `「」` 引号与句末句号规则）；项目特有约束优先于 OpenViking `resources/standards/` 通用规范。
- **核心与平台解耦**：动画物理（如 `Spring`）、状态流转和设置模型尽量放在 `Pawland.Core`，确保不启动 GUI 也能直接跑单元测试。
- **分支与提交**：
  - `main` 保持随时可编译、可运行并与正式发布版本对应；日常迭代先推进至 `dev`（或由 `dev` 切出 `feat/<topic>`、`fix/<topic>`、`docs/<topic>`），待正式发版时再合入 `main`。
  - Git 提交信息及 Squash Merge 合并提交均遵循 Conventional Commits，使用简体中文单行标题且不写 body（如 `feat(island): 新增亚克力展开卡片`、`fix(native): 修复悬停时误抢焦点`）；PR 标题格式相同；PR 正文只写业务目标与关联、已裁定范围边界（本 PR 明确不做）、用户 / 调用方可感知的变更与验收场景及必要的实机验证项，不罗列逐文件改法清单、CI 例行通过日志或多轮评审修改流水账；同一 PR 连续经历 2 轮以上审查返工或补丁反复推翻时，先停下核对设计前提与职责划分。
  - 合并 PR 分场景执行：
    - 功能/修复分支合入 `dev`（及官网独立上线例外直接合入 `main` 的临时分支）统一使用 **Squash Merge**，合并提交遵循 Conventional Commits 简体中文单行且不写 body，合并后立即删除远程与本地对应临时分支。
    - 正式发版将长期分支 `dev` 合入 `main` 时采用 **Merge Commit**（`gh pr merge --merge`），保留 `dev` 上已 Squash 的各 PR 提交记录并**保留 `dev` 分支不删除**；合并后同步拉取最新 `main` 与 `dev`，若后续产生直接合入 `main` 的独立改动需及时合回 `dev`。
  - 每次提交前至少通过 `dotnet build` 与 `dotnet test`；CI 同样会跑这两步（`.github/workflows/build.yml`）。
  - **UI 改动直接打包**：过单测后直接运行 `packaging/msix/build-msix.ps1` 打签名包并给出路径，不用询问；连续本地测试递增第 4 段修订号。
  - **版本号同步**：以 `Directory.Build.props` `<Version>` 为单一来源，修改后运行 `.\tools\sync-version.ps1` 自动同步至 `extension/manifest.json` 与 `script/pawland-quota-bridge.user.js`；官网构建期自动读取该值，CI 通过 `.\tools\sync-version.ps1 -Check` 强制校验一致。

## 6. 常用命令

```
# 构建解决方案（Release）
dotnet build Pawland.sln -c Release

# 运行全部单元测试（xunit.v3 + Microsoft.Testing.Platform，进程内跑完，无 vstest / testhost）
dotnet test Pawland.sln -c Release

# 只跑单个测试工程
dotnet test --project tests/Pawland.Native.Tests -c Release

# 运行主程序
dotnet run --project src/Pawland.App

# 打包本地自签名 MSIX 测试包（连续测试时递增第 4 段修订号）
.\packaging\msix\build-msix.ps1 -Configuration Release -Version 1.0.1.0 -Sign

# 发布单文件（win-x64）
dotnet publish src/Pawland.App -c Release -r win-x64 --self-contained false
```

