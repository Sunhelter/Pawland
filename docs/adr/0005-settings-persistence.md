# ADR-0005：本地配置持久化

- 状态：已接受
- 日期：2026-12-01

## 现状与约束

- **分层与序列化**：配置模型 `PawlandSettings`（含 `Version` 与 `Startup` / `Pet` / `Island` / `Diagnostics` 分组）、`ISettingsStore` 与 `JsonSettingsStore` 均位于 `Pawland.Core.Settings`，通过 `System.Text.Json` 源生成上下文 `SettingsJsonContext` 序列化（`camelCase`、缩进、跳过注释、允许尾随逗号、属性名大小写不敏感、枚举按名称序列化）。
- **路径与原子写入**：默认路径由 `PawlandPaths` 提供（`%APPDATA%\Pawland\settings.json`）。`Save` 在锁内串行执行：先写同目录 `<文件名>.<guid>.tmp` 并 `Flush(flushToDisk: true)`，直接调用 `File.Replace` 替换目标并将旧文件留为 `settings.json.bak`；仅在目标缺失抛 `FileNotFoundException` 时回退 `File.Move(..., overwrite: true)`。
- **读取容错与归一化**：
  - 缺失文件返回默认值；JSON 损坏时隔离为 `settings.json.corrupt`，尝试从 `settings.json.bak` 恢复并回写主文件，仍不可用才返回默认值；`IOException` / `UnauthorizedAccessException` 仅返回默认值、不隔离不覆盖。
  - 未知字段自动忽略，缺失字段保留默认值；反序列化后调用 `Normalize()` 补齐空分组并收敛非法枚举、越界数值与配置边界（包含 `Diagnostics` 的容量上限 `1–1048576` 与保留期限上限）。
- **按需落盘与凭据红线**：仅在应用内实际修改配置时保存；配置模型严禁包含任何令牌、密钥、密码或 Cookie 字段（由单元测试 `SettingsModel_ContainsNoCredentialFields` 持续校验），敏感凭据统一走 `ISecretStore`（ADR-0007）。
