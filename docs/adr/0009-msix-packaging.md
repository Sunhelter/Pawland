# ADR-0009：MSIX 打包与 Microsoft Store 分发架构

- 状态：已接受
- 日期：2026-12-16

## 现状与约束

- **目录布局与解决方案隔离**：
  - MSIX 打包清单、Visual Assets、资产生成脚本、构建脚本与独立 `.wapproj` 统一收口于 `packaging/msix/`，与 `.NET` 源码树解耦。
  - `packaging/msix/Pawland.Package.wapproj` 不加入 `Pawland.sln`，以保证 `dotnet build Pawland.sln` 与 `dotnet test Pawland.sln` 在无完整 Windows SDK 的环境中始终保持全绿零警告；目录内放置空的 `packaging/msix/Directory.Build.props` 阻止 `.wapproj` 继承仓库根目录的 C# 分析器属性。
- **双路径共用单一真源**：
  - `packaging/msix/build-msix.ps1` 负责本机与 CI 的确定性 MSIX 打包：先执行 `dotnet publish src/Pawland.App -c Release -r win-x64 --self-contained true` 生成独立部署产物，再将 `Package.appxmanifest` 与 `Assets/` 暂存并替换清单令牌与版本号，调用 `makepri.exe` 编译 `resources.pri`，最后用 `makeappx.exe pack` 输出 `.msix`。
  - 工具链解析优先定位系统 Windows Kits 10（`x64`），缺失时自动回退本地 NuGet 缓存中的 `Microsoft.Windows.SDK.BuildTools`（`makeappx.exe`、`makepri.exe`、`signtool.exe`）。
  - `packaging/msix/Pawland.Package.wapproj` 共享同一份 `Package.appxmanifest` 与 `Assets/`，仅留作 Visual Studio 商店关联向导与本地图形化打包入口。
- **应用身份与能力清单**：
  - 正式身份对齐 Partner Center 保留值：`Identity Name="5525Sunhelter.Pawland"`、`Publisher="CN=2AF83353-CAAD-4D91-B5E7-099C900E0064"`、`PublisherDisplayName="Sunhelter"`、`DisplayName="Pawland"`，`ProcessorArchitecture="x64"`。
  - `TargetDeviceFamily` 设为 `Windows.Desktop`（`MinVersion="10.0.19041.0"`、`MaxVersionTested="10.0.26100.0"`），与 `net10.0-windows10.0.19041.0` 对齐。
  - 能力仅声明 `<rescap:Capability Name="runFullTrust" />`；开机自启动通过 `<desktop:Extension Category="windows.startupTask">` 注册，固定 `TaskId="Pawland"` 且默认 `Enabled="false"`，与 `AppBuildProfile.ReleaseStartupId` 及 `StartupRegistration` 保持一致。
- **独立运行时与自包含部署**：
  - 面向 Microsoft Store 的 MSIX 包必须使用 `--self-contained true` 发布 `win-x64` 产物，使应用自带 .NET 10 运行时，用户无需额外安装桌面运行时。
- **Visual Assets 生成**：
  - 由母版 `assets/logo/pawland-logo.png` 经 `packaging/msix/generate-assets.ps1`（ImageMagick `magick`）确定性生成 `StoreLogo`、`Square44x44Logo`（含 `scale-*`、`targetsize-*`、`altform-unplated`、`altform-lightunplated`）、`Square150x150Logo`、`Wide310x150Logo`、`SmallTile`、`LargeTile` 与 `SplashScreen`，经 `makepri.exe` 编译为 `resources.pri`。
- **签名与侧载策略**：
  - 商店提审包默认输出未签名 `.msix`（由 Microsoft Store 在上架流程中自动签名）。
  - 本地真机侧载验证通过打包脚本的签名参数使用本机临时自签名开发证书签名；证书文件（`*.pfx` / `*.cer`）与构建输出（`packaging/msix/out/`、`packaging/portable/out/`、`*.msix`、`*.msixupload`）一律不纳入版本控制。
- **双渠道自动发布流程**：
  - 便携版打包脚本统一收口于 `packaging/portable/build-portable.ps1`，以 `win-x64` 自包含模式发布 `Pawland.App`、移除 `.pdb` 并附带 `LICENSE` 与 `THIRD_PARTY_NOTICES.md`，输出 `Pawland-<version>-win-x64-portable.zip`。
  - `.github/workflows/release.yml` 响应 `v*.*.*` 标签推送与手动 `workflow_dispatch`：标签发布强制校验 `Directory.Build.props` `<Version>` 与标签主版本号一致；全量通过 `dotnet build` / `dotnet test` 后同步产出 `.msixupload`（含 `.msix` 与 `.appxsym`）与便携版 `.zip` 及各自 `SHA256SUMS.txt`；两类产物均上传至 Actions Artifacts（留存 90 天），面向用户的便携版与校验文件同时发布至 GitHub Release，微软商店上传包仅保留在 Actions Artifacts 供 Partner Center 提交。
