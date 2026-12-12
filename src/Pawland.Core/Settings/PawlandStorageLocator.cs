using System.Buffers;
using System.Security;
using System.Text.Json;
using Pawland.Core.Storage;

namespace Pawland.Core.Settings;

/// <summary>
/// 引导指针配置文件模型
/// </summary>
internal sealed class StoragePointerConfig
{
    public string? DataDirectory { get; set; }
}

/// <summary>
/// 存储目录引导来源
/// </summary>
public enum StoragePointerSource
{
    Default = 0,
    PortablePointer = 1,
    DefaultPointer = 2,
}

/// <summary>
/// 存储目录解析结果
/// </summary>
public sealed record StorageLocationResolution(
    string ActiveDirectory,
    string DefaultDirectory,
    StoragePointerSource Source)
{
    public bool IsCustom => !StoragePathRules.AreSameDirectory(ActiveDirectory, DefaultDirectory);
}

/// <summary>
/// 引导指针写入结果
/// </summary>
public sealed record StoragePointerWriteResult(
    bool Succeeded,
    StorageLocationResolution? Resolution,
    string? ErrorMessage);

/// <summary>
/// 存储根目录引导定位器
/// </summary>
public sealed class PawlandStorageLocator
{
    public const string PortablePointerFileName = "pawland-storage.json";
    public const string DefaultPointerFileName = "storage.json";

    public PawlandStorageLocator(
        string defaultDirectory,
        string applicationBaseDirectory,
        bool isPackaged)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(defaultDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationBaseDirectory);

        DefaultDirectory = StoragePathRules.NormalizeDirectoryPath(defaultDirectory);
        ApplicationBaseDirectory = StoragePathRules.NormalizeDirectoryPath(applicationBaseDirectory);
        IsPackaged = isPackaged;
    }

    public string DefaultDirectory { get; }

    public string ApplicationBaseDirectory { get; }

    public bool IsPackaged { get; }

    public string PortablePointerFilePath => Path.Combine(ApplicationBaseDirectory, PortablePointerFileName);

    public string DefaultPointerFilePath => Path.Combine(DefaultDirectory, DefaultPointerFileName);

    /// <summary>
    /// 按优先级解析当前生效的数据根目录
    /// </summary>
    public StorageLocationResolution Resolve()
    {
        if (!IsPackaged
            && TryReadPointer(PortablePointerFilePath, ApplicationBaseDirectory, allowRelative: true, out string? portableDir))
        {
            return new StorageLocationResolution(portableDir!, DefaultDirectory, StoragePointerSource.PortablePointer);
        }

        if (TryReadPointer(DefaultPointerFilePath, DefaultDirectory, allowRelative: false, out string? defaultPointerDir))
        {
            return new StorageLocationResolution(defaultPointerDir!, DefaultDirectory, StoragePointerSource.DefaultPointer);
        }

        return new StorageLocationResolution(DefaultDirectory, DefaultDirectory, StoragePointerSource.Default);
    }

    /// <summary>
    /// 写入目标存储目录引导指针并清理旧指针
    /// </summary>
    public StoragePointerWriteResult SaveTargetDirectory(string? targetDirectory)
    {
        if (!StoragePathRules.TryNormalizeTargetDirectory(targetDirectory, out string? normalized, out string? error))
        {
            return new StoragePointerWriteResult(false, null, error);
        }

        if (StoragePathRules.AreSameDirectory(normalized!, DefaultDirectory))
        {
            return ResetToDefault();
        }

        if (!StoragePathRules.IsDirectoryWritable(normalized!))
        {
            return new StoragePointerWriteResult(false, null, "无法写入目标目录，请检查文件夹权限或更换其他位置。");
        }

        bool usePortablePointer = !IsPackaged
            && StoragePathRules.IsSameOrSubdirectory(ApplicationBaseDirectory, normalized!)
            && StoragePathRules.IsDirectoryWritable(ApplicationBaseDirectory);

        if (usePortablePointer)
        {
            string relativePath = Path.GetRelativePath(ApplicationBaseDirectory, normalized!);
            if (!TryWritePointerFile(PortablePointerFilePath, relativePath, out string? writeError))
            {
                return new StoragePointerWriteResult(false, null, writeError);
            }

            if (!TryDeletePointerFile(DefaultPointerFilePath, out string? deleteError))
            {
                return new StoragePointerWriteResult(false, null, deleteError);
            }

            return new StoragePointerWriteResult(
                true,
                new StorageLocationResolution(normalized!, DefaultDirectory, StoragePointerSource.PortablePointer),
                null);
        }

        if (!TryWritePointerFile(DefaultPointerFilePath, normalized!, out string? defaultWriteError))
        {
            return new StoragePointerWriteResult(false, null, defaultWriteError);
        }

        if (!IsPackaged && !TryDeletePointerFile(PortablePointerFilePath, out string? portableDeleteError))
        {
            return new StoragePointerWriteResult(false, null, portableDeleteError);
        }

        return new StoragePointerWriteResult(
            true,
            new StorageLocationResolution(normalized!, DefaultDirectory, StoragePointerSource.DefaultPointer),
            null);
    }

    /// <summary>
    /// 清理所有引导指针并恢复默认目录
    /// </summary>
    public StoragePointerWriteResult ResetToDefault()
    {
        if (!IsPackaged && !TryDeletePointerFile(PortablePointerFilePath, out string? portableError))
        {
            return new StoragePointerWriteResult(false, null, portableError);
        }

        if (!TryDeletePointerFile(DefaultPointerFilePath, out string? defaultError))
        {
            return new StoragePointerWriteResult(false, null, defaultError);
        }

        return new StoragePointerWriteResult(
            true,
            new StorageLocationResolution(DefaultDirectory, DefaultDirectory, StoragePointerSource.Default),
            null);
    }

    private static bool TryReadPointer(
        string pointerPath,
        string baseDirectory,
        bool allowRelative,
        out string? resolvedDirectory)
    {
        resolvedDirectory = null;

        try
        {
            if (!File.Exists(pointerPath))
            {
                return false;
            }

            using var stream = new FileStream(pointerPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            StoragePointerConfig? config = JsonSerializer.Deserialize(stream, SettingsJsonContext.Default.StoragePointerConfig);
            if (config is null || string.IsNullOrWhiteSpace(config.DataDirectory))
            {
                return false;
            }

            string raw = config.DataDirectory.Trim();
            string candidate;
            if (Path.IsPathFullyQualified(raw))
            {
                candidate = raw;
            }
            else if (allowRelative && !Path.IsPathRooted(raw))
            {
                candidate = Path.Combine(baseDirectory, raw);
            }
            else
            {
                return false;
            }

            if (!StoragePathRules.TryNormalizeTargetDirectory(candidate, out string? normalized, out _))
            {
                return false;
            }

            resolvedDirectory = normalized;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException
            or JsonException or NotSupportedException or ArgumentException)
        {
            return false;
        }
    }

    private static bool TryWritePointerFile(string pointerPath, string dataDirectory, out string? errorMessage)
    {
        try
        {
            AtomicFile.WriteJson(
                pointerPath,
                new StoragePointerConfig { DataDirectory = dataDirectory },
                SettingsJsonContext.Default.StoragePointerConfig);
            errorMessage = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            errorMessage = $"无法写入存储位置配置：{ex.Message}";
            return false;
        }
    }

    private static bool TryDeletePointerFile(string pointerPath, out string? errorMessage)
    {
        try
        {
            if (File.Exists(pointerPath))
            {
                File.Delete(pointerPath);
            }

            errorMessage = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            errorMessage = $"无法移除旧的存储位置配置：{ex.Message}";
            return false;
        }
    }
}

/// <summary>
/// 存储目录路径规范化与关系判定规则
/// </summary>
internal static class StoragePathRules
{
    private static readonly SearchValues<char> WindowsInvalidSegmentChars =
        SearchValues.Create(['<', '>', ':', '"', '|', '?', '*']);

    private static StringComparison PathComparison
        => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    internal static string NormalizeDirectoryPath(string path)
        => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim()));

    internal static bool AreSameDirectory(string first, string second)
        => string.Equals(NormalizeDirectoryPath(first), NormalizeDirectoryPath(second), PathComparison);

    internal static bool IsSubdirectory(string parentDirectory, string candidateDirectory)
    {
        string normalizedParent = NormalizeDirectoryPath(parentDirectory);
        string normalizedCandidate = NormalizeDirectoryPath(candidateDirectory);

        if (string.Equals(normalizedParent, normalizedCandidate, PathComparison))
        {
            return false;
        }

        string parentPrefix = normalizedParent.EndsWith(Path.DirectorySeparatorChar)
            ? normalizedParent
            : normalizedParent + Path.DirectorySeparatorChar;

        return normalizedCandidate.StartsWith(parentPrefix, PathComparison);
    }

    internal static bool IsSameOrSubdirectory(string parentDirectory, string candidateDirectory)
        => AreSameDirectory(parentDirectory, candidateDirectory) || IsSubdirectory(parentDirectory, candidateDirectory);

    internal static bool TryNormalizeTargetDirectory(
        string? rawPath,
        out string? normalizedDirectory,
        out string? errorMessage)
    {
        normalizedDirectory = null;

        if (string.IsNullOrWhiteSpace(rawPath))
        {
            errorMessage = "请选择有效的数据存储目录。";
            return false;
        }

        string trimmed = rawPath.Trim();
        if (trimmed.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || !Path.IsPathFullyQualified(trimmed))
        {
            errorMessage = "所选目录路径无效，请选择本机可访问的文件夹。";
            return false;
        }

        string fullPath;
        try
        {
            fullPath = NormalizeDirectoryPath(trimmed);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or SecurityException)
        {
            errorMessage = "所选目录路径无效，请选择本机可访问的文件夹。";
            return false;
        }

        string? root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrWhiteSpace(root))
        {
            errorMessage = "所选目录路径无效，请选择本机可访问的文件夹。";
            return false;
        }

        if (OperatingSystem.IsWindows())
        {
            string remainder = fullPath[root.Length..];
            string[] segments = remainder.Split(
                [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                StringSplitOptions.RemoveEmptyEntries);

            foreach (string segment in segments)
            {
                if (segment.AsSpan().ContainsAny(WindowsInvalidSegmentChars)
                    || segment.EndsWith(' ')
                    || segment.EndsWith('.'))
                {
                    errorMessage = "所选目录名称包含非法字符，请改选其他文件夹。";
                    return false;
                }
            }

            if (!Directory.Exists(root))
            {
                errorMessage = "所选目录所在驱动器或位置不可用，请改选其他文件夹。";
                return false;
            }
        }

        if (File.Exists(fullPath))
        {
            errorMessage = "目标路径是现有文件而非文件夹，请选择有效的文件夹。";
            return false;
        }

        errorMessage = null;
        normalizedDirectory = fullPath;
        return true;
    }

    internal static bool IsDirectoryWritable(string directory)
    {
        string probePath = Path.Combine(directory, $".pawland-write-probe-{Guid.NewGuid():N}.tmp");

        try
        {
            Directory.CreateDirectory(directory);
            using (var stream = new FileStream(probePath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.WriteByte(0);
                stream.Flush(flushToDisk: true);
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or NotSupportedException)
        {
            return false;
        }
        finally
        {
            try
            {
                if (File.Exists(probePath))
                {
                    File.Delete(probePath);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                // 探测文件清理失败不影响外层权限判断结果。
            }
        }
    }
}
