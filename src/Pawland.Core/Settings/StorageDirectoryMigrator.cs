using System.Security;

namespace Pawland.Core.Settings;

/// <summary>
/// 目标已有配置时的处理策略
/// </summary>
public enum ExistingTargetConfigPolicy
{
    OverwriteWithCurrent = 0,
    UseExistingTarget = 1,
}

/// <summary>
/// 存储目录迁移前校验结果
/// </summary>
public sealed record StorageMigrationValidation(
    bool IsValid,
    string? NormalizedTargetDirectory,
    bool TargetHasExistingSettings,
    string? ErrorMessage);

/// <summary>
/// 存储目录数据迁移结果
/// </summary>
public sealed record StorageMigrationResult(
    bool Succeeded,
    int CopiedFilesCount,
    string? ErrorMessage);

/// <summary>
/// 存储目录数据迁移器
/// </summary>
public static class StorageDirectoryMigrator
{
    /// <summary>
    /// 校验目标存储目录是否可用于迁移
    /// </summary>
    public static StorageMigrationValidation ValidateTarget(string sourceDirectory, string? targetDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceDirectory);

        if (!StoragePathRules.TryNormalizeTargetDirectory(sourceDirectory, out string? normalizedSource, out string? sourceError))
        {
            return new StorageMigrationValidation(false, null, false, sourceError);
        }

        if (!StoragePathRules.TryNormalizeTargetDirectory(targetDirectory, out string? normalizedTarget, out string? targetError))
        {
            return new StorageMigrationValidation(false, null, false, targetError);
        }

        if (StoragePathRules.AreSameDirectory(normalizedSource!, normalizedTarget!))
        {
            return new StorageMigrationValidation(false, null, false, "目标目录与当前存储目录相同，无需切换。");
        }

        if (StoragePathRules.IsSubdirectory(normalizedSource!, normalizedTarget!))
        {
            return new StorageMigrationValidation(false, null, false, "目标目录不能位于当前存储目录内部，请改选其他文件夹。");
        }

        if (StoragePathRules.IsSubdirectory(normalizedTarget!, normalizedSource!))
        {
            return new StorageMigrationValidation(false, null, false, "目标目录不能包含当前存储目录，请改选其他文件夹。");
        }

        if (!StoragePathRules.IsDirectoryWritable(normalizedTarget!))
        {
            return new StorageMigrationValidation(false, null, false, "无法写入目标目录，请检查文件夹权限或更换其他位置。");
        }

        bool hasExistingSettings = File.Exists(Path.Combine(normalizedTarget!, PawlandPaths.SettingsFileName));
        return new StorageMigrationValidation(true, normalizedTarget, hasExistingSettings, null);
    }

    /// <summary>
    /// 将配置、凭据与缓存迁移到目标存储目录
    /// </summary>
    public static StorageMigrationResult Migrate(
        string sourceDirectory,
        string? targetDirectory,
        ExistingTargetConfigPolicy conflictPolicy = ExistingTargetConfigPolicy.OverwriteWithCurrent)
    {
        StorageMigrationValidation validation = ValidateTarget(sourceDirectory, targetDirectory);
        if (!validation.IsValid || string.IsNullOrEmpty(validation.NormalizedTargetDirectory))
        {
            return new StorageMigrationResult(false, 0, validation.ErrorMessage);
        }

        string normalizedSource = StoragePathRules.NormalizeDirectoryPath(sourceDirectory);
        string normalizedTarget = validation.NormalizedTargetDirectory;
        int copiedFiles = 0;

        try
        {
            string sourceSettings = Path.Combine(normalizedSource, PawlandPaths.SettingsFileName);
            string targetSettings = Path.Combine(normalizedTarget, PawlandPaths.SettingsFileName);
            if (File.Exists(sourceSettings)
                && (conflictPolicy == ExistingTargetConfigPolicy.OverwriteWithCurrent || !File.Exists(targetSettings)))
            {
                File.Copy(sourceSettings, targetSettings, overwrite: true);
                copiedFiles++;
            }

            bool overwriteSubItems = conflictPolicy == ExistingTargetConfigPolicy.OverwriteWithCurrent;
            copiedFiles += CopyDirectoryContents(
                Path.Combine(normalizedSource, PawlandPaths.CredentialsFolderName),
                Path.Combine(normalizedTarget, PawlandPaths.CredentialsFolderName),
                overwriteSubItems);

            copiedFiles += CopyDirectoryContents(
                Path.Combine(normalizedSource, PawlandPaths.CacheFolderName),
                Path.Combine(normalizedTarget, PawlandPaths.CacheFolderName),
                overwriteSubItems);

            return new StorageMigrationResult(true, copiedFiles, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return new StorageMigrationResult(false, copiedFiles, $"迁移数据时无法完成复制：{ex.Message}");
        }
    }

    private static int CopyDirectoryContents(string sourceRoot, string targetRoot, bool overwrite)
    {
        if (!Directory.Exists(sourceRoot))
        {
            return 0;
        }

        int copiedFiles = 0;
        var pending = new Stack<(string Source, string Target)>();
        pending.Push((sourceRoot, targetRoot));

        while (pending.Count > 0)
        {
            (string currentSource, string currentTarget) = pending.Pop();
            if (!Directory.Exists(currentSource))
            {
                continue;
            }

            // 跳过符号链接或目录联接，防止循环引用。
            if ((File.GetAttributes(currentSource) & FileAttributes.ReparsePoint) != 0)
            {
                continue;
            }

            Directory.CreateDirectory(currentTarget);

            foreach (string filePath in Directory.EnumerateFiles(currentSource))
            {
                string fileName = Path.GetFileName(filePath);
                string destinationPath = Path.Combine(currentTarget, fileName);

                if (!overwrite && File.Exists(destinationPath))
                {
                    continue;
                }

                try
                {
                    File.Copy(filePath, destinationPath, overwrite);
                    copiedFiles++;
                }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                {
                    // 单文件在复制间隙被移除时跳过，不中断其余数据迁移。
                }
            }

            foreach (string subDirectory in Directory.EnumerateDirectories(currentSource))
            {
                string folderName = Path.GetFileName(subDirectory);
                pending.Push((subDirectory, Path.Combine(currentTarget, folderName)));
            }
        }

        return copiedFiles;
    }
}
