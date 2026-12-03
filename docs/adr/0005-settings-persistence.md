# ADR-0005：本地配置持久化

- 状态：已接受
- 日期：2026-12-01

## 背景

Phase 0 收尾需要把「小猫是否显示」这类运行期状态活过进程重启。配置量不大，但一旦写坏会让应用每次启动都回到默认值甚至启动失败：用户直接编辑过文件、断电时写到一半、或新版本删改了字段，都必须能安全启动。同时 `settings.json` 会长期躺在用户 `%APPDATA%` 下，任何凭据都不应该出现在里面。

## 决策

- **模型与存储都在 `Pawland.Core`**：`PawlandSettings`（根模型，含 `Version` 与三个分组 `Startup` / `Pet` / `Island`）、`ISettingsStore` 接口与 `System.Text.Json` 实现 `JsonSettingsStore` 一并放在 `Pawland.Core.Settings`。它们不碰 WPF 与 Win32，`tests/Pawland.Tests` 可直接引用并按契约测试。
  - 用 `System.Text.Json` 的源生成序列化（`SettingsJsonContext`），不自建解析器、不引入第三方配置库。源生成比反射少一层启动期开销，也让后续启用裁剪或 AOT 发布时配置读写不会失效。
  - 选项固定为 `camelCase`、缩进写出、允许注释与尾随逗号、属性名大小写不敏感（用户手改后不至于直接判损坏或把写错大小写的字段当成未知字段丢掉）。
- **默认路径 `%APPDATA%\Pawland\settings.json`**：由 `PawlandPaths` 统一给出，调用方只在组合根取一次路径并注入 `JsonSettingsStore`；存储本身不读取环境变量以外的全局状态，测试可传任意临时路径。
- **写入用临时文件 + 原子替换**：序列化到同目录的 `<文件名>.<guid>.tmp`，`Flush(flushToDisk: true)` 后 `File.Replace` 覆盖目标并把旧文件留作 `settings.json.bak`；不做 `File.Exists` 前置判断，`File.Replace` 抛 `FileNotFoundException`（首次写入，或目标被另一个实例抢先删掉）时才回退 `File.Move(..., overwrite: true)`，避免判断与替换之间的竞态。失败时清理临时文件。这样读取方永远不会看到半截 JSON，上一份可用配置也一并留档。
- **读取失败只降级、不抛出**：文件缺失直接返回默认值；JSON 损坏或字段类型不匹配时，把原文件改名隔离为 `settings.json.corrupt`，再尝试读 `settings.json.bak`，仍不可用才返回默认值；从备份恢复成功时把备份回写成主文件，否则本次会话没触发保存的话，下次启动又会退回默认值。`IOException` / `UnauthorizedAccessException` 这类临时故障按「暂时读不到」处理，只回退默认值、不隔离也不覆盖文件，避免把好配置误判成损坏。启动路径上没有异常冒泡。
- **缺失与多余的字段都容忍**：JSON 里没有的字段保留模型初始化器给的默认值；多出来的字段由 `System.Text.Json` 默认忽略，因此降级回旧版本不会因为新字段报错。显式写成 `null` 的分组在反序列化后由 `Normalize()` 补成默认实例，避免下游空引用。
- **不存敏感数据**：模型里不设任何令牌、密码、Cookie 字段，`.editorconfig` 的命名约束之外再加一条单元测试，扫描公开属性名里是否出现 `token` / `secret` / `password` / `credential` 等字样，防止后续图省事塞进来。凭据仍按 ADR-0001 与 AGENTS.md 的要求走 Windows 凭据管理器或 DPAPI，Phase 2 接入 AI 额度时另行设计。
- **并发安全由存储自身保证**：`Save` / `Load` 在同一把锁内串行，临时文件名带 GUID，多实例或后台线程同时保存不会互相踩掉。
- **只在应用内改过配置才落盘**：`App` 用脏标记记录本次会话是否真的改过配置，托盘操作与 `OnExit` 共用同一条保存路径，标记为假时不写盘。Phase 0 没有设置界面，用户手改 `settings.json` 后重启是唯一途径；若退出时无条件保存启动期读入的副本，会直接冲掉手改内容，也会把 `settings.json.bak` 刷成与当前相同的冗余内容。

## 备选方案与取舍

- **把配置放在 `Pawland.App`**：调用方少一层，但序列化与容错逻辑随之无法脱离 WPF 测试，也会让 `Core` 的「纯逻辑层」定义出现缺口。
- **`appsettings.json` + `Microsoft.Extensions.Configuration`**：现成的分层与热更新，但要为十来个字段引入配置抽象、文件监视与 DI 容器，与 Phase 0「零第三方依赖」的口径不符。
- **直接 `File.WriteAllText`**：代码最短，但断电或异常退出会留下截断文件，正是本 ADR 要防的场景。

## 后果

- 优点：配置读写可完整单元测试（默认值、往返、缺失、损坏、未知字段、并发保存）；启动路径不因配置异常失败；损坏现场留档可排查。
- 代价：每次保存多一次 `File.Replace` 与备份文件开销（配置文件只有几百字节，可忽略）；`settings.json.bak` 与 `.corrupt` 会留在用户目录，需要在设置界面或文档里说明它们的作用。
- 配置模型刻意保持精简：`Startup.RunAtStartup` 目前只持久化，写注册表随 Phase 4 的装机体验一起做；`Island` 只保留两个胶囊开关，具体胶囊的字段等 Phase 2 落地时再补，避免现在猜字段。

## 变更记录

- 2026-12-01：初版，随 Phase 0「本地配置持久化」落地。
- 2026-12-01（PR #2 审查修订）：
  - 退出时不再无条件保存，改为脏标记驱动，避免覆盖用户手改的配置、避免文件被占用回退默认值后被旧副本冲掉、避免备份被刷成同一份内容。
  - `Save` 去掉 `File.Exists` 前置判断，直接 `File.Replace`，仅在其抛 `FileNotFoundException` 时回退 `File.Move(overwrite: true)`，消除跨实例判断与替换之间的竞态。
  - 从 `.bak` 恢复成功后回写主文件，使恢复结果活到下次启动，`Load()` 变为幂等。
  - 反序列化补充属性名大小写不敏感；敏感字段扫描测试不再误禁字符串属性，递归去重集合改为跨层共享。
- 2026-12-03：`Diagnostics` 分组补日志保留配置，字段只增不改，旧文件照常读取：
  - 新增 `maxSizeValue` / `maxSizeUnit`（默认 `20` / `MB`）与 `retentionValue` / `retentionUnit`（默认 `30` / `Days`），枚举沿用 `UseStringEnumConverter` 按名字落盘，手改时不必记序号。
  - 缺失字段保留属性初始化器的默认值，不需要提升 `Version`；显式写入的未定义枚举、非正数与极端大值由 `PawlandSettings.Normalize()` 调用 `DiagnosticsSettings.Normalize()` 收敛：枚举退回各自默认值，容量数值钳到 `1 … 1048576`，期限数值按单位分别钳到「天 3650 / 月 1200 / 年 100」。
  - 换算成字节与截止日期都做二次钳位（`CapacityBytes` 越界前取上限，`GetCutoffDate` 捕获超范围异常后退化为不设期限），配置文件里写什么都不会让清理逻辑删空日志目录。
