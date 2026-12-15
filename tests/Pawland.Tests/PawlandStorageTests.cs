using System.Security.AccessControl;
using System.Security.Principal;
using Pawland.Core.Settings;

namespace Pawland.Tests;

[CollectionDefinition("PawlandPaths", DisableParallelization = true)]
public sealed class PawlandPathsTestGroup
{
}

/// <summary>
/// 全局路径配置切换与恢复默认测试
/// </summary>
[Collection("PawlandPaths")]
public sealed class PawlandPathsTests : IDisposable
{
    private readonly string _directory;

    public PawlandPathsTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "PawlandTests", Guid.NewGuid().ToString("N"));
        PawlandPaths.ResetSettingsDirectory();
        PawlandPaths.ResetDefaultSettingsDirectory();
    }

    public void Dispose()
    {
        PawlandPaths.ResetSettingsDirectory();
        PawlandPaths.ResetDefaultSettingsDirectory();

        try
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 临时目录清理失败不影响测试结论。
        }
    }

    [Fact]
    public void ConfigureAndReset_UpdatesAllChildPathsConsistently()
    {
        string defaultDir = PawlandPaths.DefaultSettingsDirectory;
        Assert.Equal(defaultDir, PawlandPaths.SettingsDirectory);
        Assert.False(PawlandPaths.IsCustomSettingsDirectory);

        string customDir = Path.Combine(_directory, "portable-data");
        PawlandPaths.ConfigureSettingsDirectory(customDir + Path.DirectorySeparatorChar);

        string normalizedCustom = Path.TrimEndingDirectorySeparator(Path.GetFullPath(customDir));
        Assert.True(PawlandPaths.IsCustomSettingsDirectory);
        Assert.Equal(normalizedCustom, PawlandPaths.SettingsDirectory);
        Assert.Equal(Path.Combine(normalizedCustom, "settings.json"), PawlandPaths.SettingsFile);
        Assert.Equal(Path.Combine(normalizedCustom, "credentials"), PawlandPaths.CredentialsDirectory);
        Assert.Equal(Path.Combine(normalizedCustom, "cache"), PawlandPaths.CacheDirectory);
        Assert.Equal(Path.Combine(normalizedCustom, "logs"), PawlandPaths.LogsDirectory);
        Assert.Equal(defaultDir, PawlandPaths.DefaultSettingsDirectory);

        PawlandPaths.ResetSettingsDirectory();

        Assert.False(PawlandPaths.IsCustomSettingsDirectory);
        Assert.Equal(defaultDir, PawlandPaths.SettingsDirectory);
        Assert.Equal(Path.Combine(defaultDir, "settings.json"), PawlandPaths.SettingsFile);
        Assert.Equal(Path.Combine(defaultDir, "credentials"), PawlandPaths.CredentialsDirectory);
        Assert.Equal(Path.Combine(defaultDir, "cache"), PawlandPaths.CacheDirectory);
        Assert.Equal(Path.Combine(defaultDir, "logs"), PawlandPaths.LogsDirectory);
    }

    [Fact]
    public void ConfigureSettingsDirectory_RejectsBlankInput()
    {
        Assert.Throws<ArgumentException>(() => PawlandPaths.ConfigureSettingsDirectory("  "));
        Assert.Throws<ArgumentNullException>(() => PawlandPaths.ConfigureSettingsDirectory(null!));
    }

    [Fact]
    public void ConfigureDefaultSettingsDirectory_OverridesDefaultAndPreservesCustomDetection()
    {
        string standardDefault = PawlandPaths.DefaultSettingsDirectory;
        string packagedDefault = Path.Combine(_directory, "LocalCache", "Roaming", "Pawland");
        string customDir = Path.Combine(_directory, "CustomStore");

        PawlandPaths.ConfigureDefaultSettingsDirectory(packagedDefault + Path.DirectorySeparatorChar);

        string normalizedPackaged = Path.TrimEndingDirectorySeparator(Path.GetFullPath(packagedDefault));
        Assert.Equal(normalizedPackaged, PawlandPaths.DefaultSettingsDirectory);
        Assert.Equal(normalizedPackaged, PawlandPaths.SettingsDirectory);
        Assert.False(PawlandPaths.IsCustomSettingsDirectory);
        Assert.Equal(Path.Combine(normalizedPackaged, "settings.json"), PawlandPaths.SettingsFile);

        PawlandPaths.ConfigureSettingsDirectory(customDir);
        Assert.True(PawlandPaths.IsCustomSettingsDirectory);
        Assert.Equal(Path.TrimEndingDirectorySeparator(Path.GetFullPath(customDir)), PawlandPaths.SettingsDirectory);

        PawlandPaths.ResetSettingsDirectory();
        Assert.False(PawlandPaths.IsCustomSettingsDirectory);
        Assert.Equal(normalizedPackaged, PawlandPaths.SettingsDirectory);

        PawlandPaths.ResetDefaultSettingsDirectory();
        Assert.Equal(standardDefault, PawlandPaths.DefaultSettingsDirectory);
        Assert.Equal(standardDefault, PawlandPaths.SettingsDirectory);
    }

    [Fact]
    public void ConfigureDefaultSettingsDirectory_RejectsBlankInput()
    {
        Assert.Throws<ArgumentException>(() => PawlandPaths.ConfigureDefaultSettingsDirectory("  "));
        Assert.Throws<ArgumentNullException>(() => PawlandPaths.ConfigureDefaultSettingsDirectory(null!));
    }
}

/// <summary>
/// 存储引导定位器与数据目录迁移测试
/// </summary>
public sealed class PawlandStorageTests : IDisposable
{
    private readonly string _root;
    private readonly string _defaultDir;
    private readonly string _appBaseDir;
    private readonly List<string> _aclProtectedDirs = [];

    public PawlandStorageTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "PawlandTests", Guid.NewGuid().ToString("N"));
        _defaultDir = Path.Combine(_root, "AppData", "Pawland");
        _appBaseDir = Path.Combine(_root, "AppBin");
        Directory.CreateDirectory(_defaultDir);
        Directory.CreateDirectory(_appBaseDir);
    }

    public void Dispose()
    {
        if (OperatingSystem.IsWindows())
        {
            foreach (string protectedDir in _aclProtectedDirs)
            {
                try
                {
                    if (Directory.Exists(protectedDir))
                    {
                        var info = new DirectoryInfo(protectedDir);
                        DirectorySecurity security = info.GetAccessControl();
                        security.SetAccessRuleProtection(isProtected: false, preserveInheritance: true);
                        SecurityIdentifier? identity = WindowsIdentity.GetCurrent().User;
                        if (identity is not null)
                        {
                            security.RemoveAccessRuleAll(new FileSystemAccessRule(
                                identity,
                                FileSystemRights.WriteData | FileSystemRights.CreateFiles,
                                AccessControlType.Deny));
                            info.SetAccessControl(security);
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // 权限还原失败时不阻塞后续清理尝试。
                }
            }
        }

        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 临时目录清理失败不影响测试结论。
        }
    }

    [Fact]
    public void Resolve_WithoutPointerFiles_FallsBackToDefaultDirectory()
    {
        var locator = new PawlandStorageLocator(_defaultDir, _appBaseDir, isPackaged: false);

        StorageLocationResolution resolution = locator.Resolve();

        Assert.Equal(_defaultDir, resolution.ActiveDirectory);
        Assert.Equal(_defaultDir, resolution.DefaultDirectory);
        Assert.Equal(StoragePointerSource.Default, resolution.Source);
        Assert.False(resolution.IsCustom);
    }

    [Fact]
    public void Resolve_Unpackaged_PrefersPortableRelativePointerOverDefaultPointer()
    {
        string portableData = Path.Combine(_appBaseDir, "data");
        string otherData = Path.Combine(_root, "CustomStore");

        File.WriteAllText(
            Path.Combine(_appBaseDir, PawlandStorageLocator.PortablePointerFileName),
            "{ \"dataDirectory\": \"data\" }");
        File.WriteAllText(
            Path.Combine(_defaultDir, PawlandStorageLocator.DefaultPointerFileName),
            $"{{ \"dataDirectory\": \"{otherData.Replace("\\", "\\\\", StringComparison.Ordinal)}\" }}");

        var locator = new PawlandStorageLocator(_defaultDir, _appBaseDir, isPackaged: false);
        StorageLocationResolution resolution = locator.Resolve();

        Assert.Equal(portableData, resolution.ActiveDirectory);
        Assert.Equal(StoragePointerSource.PortablePointer, resolution.Source);
        Assert.True(resolution.IsCustom);
    }

    [Fact]
    public void Resolve_Packaged_IgnoresPortablePointerAndReadsDefaultPointer()
    {
        string portableData = Path.Combine(_appBaseDir, "data");
        string packagedData = Path.Combine(_root, "StoreCustom");

        File.WriteAllText(
            Path.Combine(_appBaseDir, PawlandStorageLocator.PortablePointerFileName),
            $"{{ \"dataDirectory\": \"{portableData.Replace("\\", "\\\\", StringComparison.Ordinal)}\" }}");
        File.WriteAllText(
            Path.Combine(_defaultDir, PawlandStorageLocator.DefaultPointerFileName),
            $"{{ \"dataDirectory\": \"{packagedData.Replace("\\", "\\\\", StringComparison.Ordinal)}\" }}");

        var locator = new PawlandStorageLocator(_defaultDir, _appBaseDir, isPackaged: true);
        StorageLocationResolution resolution = locator.Resolve();

        Assert.Equal(packagedData, resolution.ActiveDirectory);
        Assert.Equal(StoragePointerSource.DefaultPointer, resolution.Source);
        Assert.True(resolution.IsCustom);
    }

    [Theory]
    [InlineData("not valid json")]
    [InlineData("{ }")]
    [InlineData("{ \"dataDirectory\": \"   \" }")]
    [InlineData("{ \"dataDirectory\": \"relative/in/default\" }")]
    public void Resolve_WhenDefaultPointerCorruptOrInvalid_FallsBackToDefaultSafely(string content)
    {
        File.WriteAllText(
            Path.Combine(_defaultDir, PawlandStorageLocator.DefaultPointerFileName),
            content);

        var locator = new PawlandStorageLocator(_defaultDir, _appBaseDir, isPackaged: false);
        StorageLocationResolution resolution = locator.Resolve();

        Assert.Equal(_defaultDir, resolution.ActiveDirectory);
        Assert.Equal(StoragePointerSource.Default, resolution.Source);
        Assert.False(resolution.IsCustom);
    }

    [Fact]
    public void Resolve_WhenPortablePointerPointsToExistingFile_FallsBackToDefaultSafely()
    {
        string existingFile = Path.Combine(_appBaseDir, "occupied.txt");
        File.WriteAllText(existingFile, "occupied");
        File.WriteAllText(
            Path.Combine(_appBaseDir, PawlandStorageLocator.PortablePointerFileName),
            "{ \"dataDirectory\": \"occupied.txt\" }");

        var locator = new PawlandStorageLocator(_defaultDir, _appBaseDir, isPackaged: false);
        StorageLocationResolution resolution = locator.Resolve();

        Assert.Equal(_defaultDir, resolution.ActiveDirectory);
        Assert.Equal(StoragePointerSource.Default, resolution.Source);
    }

    [Fact]
    public void SaveTargetDirectory_InsideWritableAppDir_WritesRelativePortablePointerAndCleansDefaultPointer()
    {
        string portableTarget = Path.Combine(_appBaseDir, "portable", "data");
        string defaultPointerPath = Path.Combine(_defaultDir, PawlandStorageLocator.DefaultPointerFileName);
        File.WriteAllText(defaultPointerPath, "{ \"dataDirectory\": \"C:\\\\Temp\" }");

        var locator = new PawlandStorageLocator(_defaultDir, _appBaseDir, isPackaged: false);
        StoragePointerWriteResult result = locator.SaveTargetDirectory(portableTarget);

        Assert.True(result.Succeeded);
        Assert.NotNull(result.Resolution);
        Assert.Equal(StoragePointerSource.PortablePointer, result.Resolution.Source);
        Assert.Equal(portableTarget, result.Resolution.ActiveDirectory);
        Assert.False(File.Exists(defaultPointerPath));

        string pointerJson = File.ReadAllText(locator.PortablePointerFilePath);
        Assert.Contains(Path.Combine("portable", "data").Replace("\\", "\\\\", StringComparison.Ordinal), pointerJson, StringComparison.Ordinal);
        Assert.Equal(portableTarget, locator.Resolve().ActiveDirectory);
    }

    [Fact]
    public void SaveTargetDirectory_OutsideAppDir_WritesAbsoluteDefaultPointerAndCleansPortablePointer()
    {
        string externalTarget = Path.Combine(_root, "ExternalData");
        var locator = new PawlandStorageLocator(_defaultDir, _appBaseDir, isPackaged: false);
        File.WriteAllText(locator.PortablePointerFilePath, "{ \"dataDirectory\": \"data\" }");

        StoragePointerWriteResult result = locator.SaveTargetDirectory(externalTarget);

        Assert.True(result.Succeeded);
        Assert.NotNull(result.Resolution);
        Assert.Equal(StoragePointerSource.DefaultPointer, result.Resolution.Source);
        Assert.Equal(externalTarget, result.Resolution.ActiveDirectory);
        Assert.False(File.Exists(locator.PortablePointerFilePath));
        Assert.True(File.Exists(locator.DefaultPointerFilePath));
        Assert.Equal(externalTarget, locator.Resolve().ActiveDirectory);
    }

    [Fact]
    public void ResetToDefault_DeletesBothPointers()
    {
        var locator = new PawlandStorageLocator(_defaultDir, _appBaseDir, isPackaged: false);
        File.WriteAllText(locator.PortablePointerFilePath, "{ \"dataDirectory\": \"data\" }");
        File.WriteAllText(locator.DefaultPointerFilePath, "{ \"dataDirectory\": \"C:\\\\Temp\" }");

        StoragePointerWriteResult result = locator.ResetToDefault();

        Assert.True(result.Succeeded);
        Assert.False(File.Exists(locator.PortablePointerFilePath));
        Assert.False(File.Exists(locator.DefaultPointerFilePath));
        Assert.Equal(_defaultDir, locator.Resolve().ActiveDirectory);
    }

    [Fact]
    public void ValidateAndMigrate_CopiesSettingsCredentialsAndCache_LeavingNoProbeLeftovers()
    {
        string source = Path.Combine(_root, "Source");
        string target = Path.Combine(_root, "Target");
        Directory.CreateDirectory(Path.Combine(source, "credentials"));
        Directory.CreateDirectory(Path.Combine(source, "cache", "nested"));
        Directory.CreateDirectory(Path.Combine(source, "logs"));

        File.WriteAllText(Path.Combine(source, "settings.json"), "{ \"version\": 1 }");
        File.WriteAllBytes(Path.Combine(source, "credentials", "slot.bin"), [1, 2, 3, 4]);
        File.WriteAllText(Path.Combine(source, "cache", "weather.json"), "{\"temp\":22}");
        File.WriteAllText(Path.Combine(source, "cache", "nested", "extra.json"), "{}");
        File.WriteAllText(Path.Combine(source, "logs", "2026-12-12.log"), "log");

        StorageMigrationValidation validation = StorageDirectoryMigrator.ValidateTarget(source, target);
        Assert.True(validation.IsValid);
        Assert.False(validation.TargetHasExistingSettings);

        StorageMigrationResult migrated = StorageDirectoryMigrator.Migrate(source, target);

        Assert.True(migrated.Succeeded);
        Assert.Equal(4, migrated.CopiedFilesCount);
        Assert.Equal("{ \"version\": 1 }", File.ReadAllText(Path.Combine(target, "settings.json")));
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, File.ReadAllBytes(Path.Combine(target, "credentials", "slot.bin")));
        Assert.Equal("{\"temp\":22}", File.ReadAllText(Path.Combine(target, "cache", "weather.json")));
        Assert.Equal("{}", File.ReadAllText(Path.Combine(target, "cache", "nested", "extra.json")));
        Assert.False(Directory.Exists(Path.Combine(target, "logs")));
        Assert.DoesNotContain(
            Directory.GetFiles(target),
            path => Path.GetFileName(path).StartsWith(".pawland-write-probe-", StringComparison.Ordinal));
    }

    [Fact]
    public void Migrate_WhenTargetHasExistingSettings_RespectsBothConflictPolicies()
    {
        string source = Path.Combine(_root, "SourceConflict");
        string keepTarget = Path.Combine(_root, "KeepTarget");
        string overwriteTarget = Path.Combine(_root, "OverwriteTarget");

        Directory.CreateDirectory(Path.Combine(source, "credentials"));
        Directory.CreateDirectory(Path.Combine(keepTarget, "credentials"));
        Directory.CreateDirectory(Path.Combine(overwriteTarget, "credentials"));

        File.WriteAllText(Path.Combine(source, "settings.json"), "current-config");
        File.WriteAllBytes(Path.Combine(source, "credentials", "a.bin"), [9, 9]);
        File.WriteAllBytes(Path.Combine(source, "credentials", "b.bin"), [7, 7]);

        File.WriteAllText(Path.Combine(keepTarget, "settings.json"), "existing-config");
        File.WriteAllBytes(Path.Combine(keepTarget, "credentials", "a.bin"), [1, 1]);

        File.WriteAllText(Path.Combine(overwriteTarget, "settings.json"), "existing-config");
        File.WriteAllBytes(Path.Combine(overwriteTarget, "credentials", "a.bin"), [1, 1]);

        StorageMigrationValidation validation = StorageDirectoryMigrator.ValidateTarget(source, keepTarget);
        Assert.True(validation.IsValid);
        Assert.True(validation.TargetHasExistingSettings);

        StorageMigrationResult kept = StorageDirectoryMigrator.Migrate(
            source,
            keepTarget,
            ExistingTargetConfigPolicy.UseExistingTarget);
        Assert.True(kept.Succeeded);
        Assert.Equal("existing-config", File.ReadAllText(Path.Combine(keepTarget, "settings.json")));
        Assert.Equal(new byte[] { 1, 1 }, File.ReadAllBytes(Path.Combine(keepTarget, "credentials", "a.bin")));
        Assert.Equal(new byte[] { 7, 7 }, File.ReadAllBytes(Path.Combine(keepTarget, "credentials", "b.bin")));

        StorageMigrationResult overwritten = StorageDirectoryMigrator.Migrate(
            source,
            overwriteTarget,
            ExistingTargetConfigPolicy.OverwriteWithCurrent);
        Assert.True(overwritten.Succeeded);
        Assert.Equal("current-config", File.ReadAllText(Path.Combine(overwriteTarget, "settings.json")));
        Assert.Equal(new byte[] { 9, 9 }, File.ReadAllBytes(Path.Combine(overwriteTarget, "credentials", "a.bin")));
        Assert.Equal(new byte[] { 7, 7 }, File.ReadAllBytes(Path.Combine(overwriteTarget, "credentials", "b.bin")));
    }

    [Fact]
    public void Migrate_WhenSourceFilesMissing_SucceedsWithoutError()
    {
        string source = Path.Combine(_root, "EmptySource");
        string target = Path.Combine(_root, "EmptyTarget");
        Directory.CreateDirectory(source);

        StorageMigrationResult result = StorageDirectoryMigrator.Migrate(source, target);

        Assert.True(result.Succeeded);
        Assert.Equal(0, result.CopiedFilesCount);
    }

    [Fact]
    public void ValidateTarget_RejectsSameNestedAndParentDirectories_WhileAllowingSiblingPrefix()
    {
        string source = Path.Combine(_root, "Pawland");
        string child = Path.Combine(source, "sub");
        string parent = _root;
        string siblingWithSamePrefix = Path.Combine(_root, "Pawland2");
        Directory.CreateDirectory(source);

        Assert.False(StorageDirectoryMigrator.ValidateTarget(source, source).IsValid);
        Assert.False(StorageDirectoryMigrator.ValidateTarget(source, child).IsValid);
        Assert.False(StorageDirectoryMigrator.ValidateTarget(source, parent).IsValid);
        Assert.False(StorageDirectoryMigrator.ValidateTarget(source, "   ").IsValid);
        Assert.False(StorageDirectoryMigrator.ValidateTarget(source, "relative-path").IsValid);

        StorageMigrationValidation siblingResult = StorageDirectoryMigrator.ValidateTarget(source, siblingWithSamePrefix);
        Assert.True(siblingResult.IsValid);
    }

    [Fact]
    public void ValidateTarget_WhenTargetNotWritable_ReturnsActionableError()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("目录写入 ACL 校验仅在 Windows 下执行。");
            return;
        }

        string source = Path.Combine(_root, "WritableSource");
        string readOnlyTarget = Path.Combine(_root, "ReadOnlyTarget");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(readOnlyTarget);

        var info = new DirectoryInfo(readOnlyTarget);
        DirectorySecurity security = info.GetAccessControl();
        SecurityIdentifier? currentUser = WindowsIdentity.GetCurrent().User;
        Assert.NotNull(currentUser);

        security.AddAccessRule(new FileSystemAccessRule(
            currentUser,
            FileSystemRights.WriteData | FileSystemRights.CreateFiles,
            AccessControlType.Deny));
        info.SetAccessControl(security);
        _aclProtectedDirs.Add(readOnlyTarget);

        StorageMigrationValidation validation = StorageDirectoryMigrator.ValidateTarget(source, readOnlyTarget);

        Assert.False(validation.IsValid);
        Assert.False(string.IsNullOrWhiteSpace(validation.ErrorMessage));
    }
}
