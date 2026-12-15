# ADR-0005：本地配置持久化

- 状态：已接受
- 日期：2026-12-01

## 现状与约束

- **分层与序列化**：配置模型 `PawlandSettings`（含 `Version`、`ThemeMode` 与 `Startup` / `Island` / `Diagnostics` 分组）、`ISettingsStore` 与 `JsonSettingsStore` 均位于 `Pawland.Core.Settings`，通过 `System.Text.Json` 源生成上下文 `SettingsJsonContext` 序列化（`camelCase`、缩进、跳过注释、允许尾随逗号、属性名大小写不敏感、枚举按名称序列化）。
- **路径与原子写入**：默认根目录由 `PawlandPaths.DefaultSettingsDirectory` 提供（非打包环境为正式版 `%APPDATA%\Pawland`、开发版 `%APPDATA%\Pawland-Dev`；MSIX 打包环境在启动阶段通过 `PackageEnvironment.TryGetPackagedRoamingDirectory` 与 `PawlandPaths.ConfigureDefaultSettingsDirectory` 映射至 `%LOCALAPPDATA%\Packages\<PFN>\LocalCache\Roaming\<AppFolderName>`，与系统 VFS 重定向物理位置保持一致，确保「打开文件夹」经 `explorer.exe` 直接定位到真实目录）。`PawlandPaths` 支持启动阶段通过 `ConfigureSettingsDirectory` / `ResetSettingsDirectory` 切换生效根目录，联动 `SettingsFile`、`CredentialsDirectory`、`CacheDirectory` 与 `LogsDirectory`。`Save` 在锁内串行执行：先写同目录 `<文件名>.<guid>.tmp` 并 `Flush(flushToDisk: true)`，直接调用 `File.Replace` 替换目标并将旧文件留为 `settings.json.bak`；仅在目标缺失抛 `FileNotFoundException` 时回退 `File.Move(..., overwrite: true)`。
- **自定义存储目录与引导指针**：
  - `PawlandStorageLocator` 在启动获取单实例锁之后、装配配置与胶囊服务之前解析生效根目录，按以下优先级读取引导指针（经 `AtomicFile.WriteJson` 读写 `dataDirectory` 字段），遇到损坏或非法路径时安全回退：
    1. 非打包环境下程序目录（`AppContext.BaseDirectory`）旁的 `pawland-storage.json`（支持相对路径与绝对路径，适配便携版整体拷贝随行）；
    2. 默认根目录下的 `storage.json`（MSIX 打包与非打包环境通用，仅存规范化绝对路径）；
    3. 默认根目录 `PawlandPaths.DefaultSettingsDirectory`。
  - 写入指针时，若为非打包环境且目标目录位于可写的程序目录内部，则写 `pawland-storage.json`（存相对路径）并清理默认目录的 `storage.json`；否则写 `storage.json`（存规范化绝对路径）并清理程序目录旁旧引导文件。恢复默认时删除对应引导文件。
  - 目录切换前由 `StorageDirectoryMigrator` 拦截空白、非法、相同及互为包含关系的路径，探测目标可写后复制 `settings.json`、`credentials/` 与 `cache/`（目标已存在 `settings.json` 时由用户选择「使用目标目录已有配置」或「以当前配置覆盖」），完成后提示重启应用（立即重启前完整释放单实例守卫、托盘与桥接监听）。
- **读取容错与归一化**：
  - 缺失文件返回默认值；JSON 损坏时隔离为 `settings.json.corrupt`，尝试从 `settings.json.bak` 恢复并回写主文件，仍不可用才返回默认值；`IOException` / `UnauthorizedAccessException` 仅返回默认值、不隔离不覆盖。
  - 未知字段自动忽略，缺失字段保留默认值；反序列化后调用 `Normalize()` 补齐空分组并收敛非法枚举、越界数值与配置边界（包含 `Diagnostics` 的容量上限 `1–1048576` 与保留期限上限）。
- **按需落盘与凭据红线**：仅在应用内实际修改配置时保存；配置模型严禁包含任何令牌、密钥、密码或 Cookie 字段（由单元测试 `SettingsModel_ContainsNoCredentialFields` 持续校验），敏感凭据统一走 `ISecretStore`（ADR-0007）。
